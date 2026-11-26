using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Licensing;
using Ambysto.Tune.Core.Presets;
using Ambysto.Tune.Core.Privacy;
using Ambysto.Tune.Core.Relaunch;
using Ambysto.Tune.Core.Search;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tweaks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Ambysto.Tune.App;

public sealed partial class MainWindow : Window
{
    private readonly TuneRuntime _runtime;
    private TweakGroup? _selectedGroupFilter;
    private string? _pendingDriftedEntryId;
    private bool _pendingRestoreAllDrift;
    private Uri? _latestUpdateDownloadUri;
    private string? _presetsGateDefaultText;

    internal MainWindow(TuneRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
        InitializeComponent();
        Title = "Ambysto Tune";

        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AmbystoTune.ico");
        if (File.Exists(icon))
        {
            try
            {
                AppWindow.SetIcon(icon);
                AboutLogoImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(icon));
            }
            catch (Exception)
            {
            }
        }

        RectInt32 area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int width = Math.Min(1160, Math.Max(940, area.Width - 60));
        int height = Math.Min(780, Math.Max(640, area.Height - 60));
        AppWindow.MoveAndResize(new RectInt32(
            area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2,
            width,
            height));

        // Recover any interrupted Capturing entries on launch.
        IReadOnlyList<JournalEntry> interrupted = _runtime.Engine.DetectInterruptedEntries();
        if (interrupted.Count > 0)
        {
            foreach (JournalEntry entry in interrupted)
            {
                _ = _runtime.Engine.RecoverInterruptedEntry(entry.Id);
            }
            SetOperationStatus($"Recovered {interrupted.Count} interrupted change(s) from previous session.");
        }

        RefreshAllViews();
        if (TweakCatalog.All.Count > 0)
        {
            ShowExplanation(TweakCatalog.All[0]);
        }
    }

    public void NavigateTo(string section)
    {
        string target = (section ?? "tweaks").Trim().ToLowerInvariant();
        TweaksView.Visibility = target == "tweaks" ? Visibility.Visible : Visibility.Collapsed;
        StartupView.Visibility = target == "startup" ? Visibility.Visible : Visibility.Collapsed;
        PrivacyView.Visibility = target == "privacy" ? Visibility.Visible : Visibility.Collapsed;
        JournalView.Visibility = target == "journal" ? Visibility.Visible : Visibility.Collapsed;
        PresetsView.Visibility = target == "presets" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = target == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = target == "about" ? Visibility.Visible : Visibility.Collapsed;

        RefreshAllViews();
    }

    private void OnTweaksNavClick(object sender, RoutedEventArgs e) => NavigateTo("tweaks");
    private void OnStartupNavClick(object sender, RoutedEventArgs e) => NavigateTo("startup");
    private void OnPrivacyNavClick(object sender, RoutedEventArgs e) => NavigateTo("privacy");
    private void OnJournalNavClick(object sender, RoutedEventArgs e) => NavigateTo("journal");
    private void OnPresetsNavClick(object sender, RoutedEventArgs e) => NavigateTo("presets");
    private void OnSettingsNavClick(object sender, RoutedEventArgs e) => NavigateTo("settings");
    private void OnAboutNavClick(object sender, RoutedEventArgs e) => NavigateTo("about");

    private async void OnStarOnGitHubClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://github.com/ambysto/tune")).ConfigureAwait(true);
    }

    private async void OnOpenWebsiteClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://tune.ambysto.com/")).ConfigureAwait(true);
    }

    private async void OnBuyCoffeeClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenWebPageAsync(new Uri("https://buymeacoffee.com/ambysto")).ConfigureAwait(true);
    }

    private void OnFilterAllClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = null; RefreshTweaksView(); }
    private void OnFilterExplorerClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Explorer; RefreshTweaksView(); }
    private void OnFilterTaskbarClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Taskbar; RefreshTweaksView(); }
    private void OnFilterAnimationsClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Animations; RefreshTweaksView(); }
    private void OnFilterKeyboardClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Keyboard; RefreshTweaksView(); }
    private void OnFilterScreenshotsClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Screenshots; RefreshTweaksView(); }
    private void OnFilterPrivacyClick(object sender, RoutedEventArgs e) { _selectedGroupFilter = TweakGroup.Privacy; RefreshTweaksView(); }

    private void RefreshAllViews()
    {
        UpdateEntitlementUi();
        RefreshTweaksView();
        RefreshStartupView();
        RefreshPrivacyAndSearchView();
        RefreshJournalView();
        RefreshPresetsView();
    }

    private void UpdateEntitlementUi()
    {
        EntitlementSnapshot ent = _runtime.Entitlements.Current;
        string editionLabel = ent.IsPro ? "Pro Edition" : "Free Edition";
        SetTextAndName(SidebarEditionText, editionLabel);
        SetTextAndName(
            LicenseEditionText,
            ent.IsPro
                ? $"Edition: Pro ({ent.RegisteredTo ?? "Licensed"})"
                : "Edition: Free");
        SetTextAndName(
            LicenseStatusText,
            ent.StatusMessage ?? (ent.IsPro
                ? "Pro features unlocked (Presets, Report, Unlimited History)."
                : "No license key active. Safety, journal, and Restore All are always free."));

        int activeCount = _runtime.Journal.GetActiveEntriesNewestFirst().Count;
        SetTextAndName(SidebarActiveCountText, string.Create(CultureInfo.InvariantCulture, $"Active changes: {activeCount}"));
        SetTextAndName(ActiveJournalCountText, string.Create(CultureInfo.InvariantCulture, $"Active changes on record: {activeCount}"));

        // Presets and the report need the private module too; a key alone does not unlock them in a build without it.
        bool presetsUnlocked = ent.IsPro && _runtime.ProFeatures.Available;
        _presetsGateDefaultText ??= PresetsProGateText.Text;
        SetTextAndName(
            PresetsProGateText,
            ent.IsPro && !presetsUnlocked
                ? "Presets and the 'What changed on this PC' report are not part of this build. Restore All and your journal are always free."
                : _presetsGateDefaultText);
        PresetsProGateBanner.Visibility = presetsUnlocked ? Visibility.Collapsed : Visibility.Visible;
        PresetsProContentPanel.Visibility = presetsUnlocked ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshTweaksView()
    {
        TweakRowsPanel.Children.Clear();
        IReadOnlyList<TweakStateSnapshot> states = _runtime.Engine.EvaluateAllStates();

        foreach (TweakStateSnapshot snap in states)
        {
            if (_selectedGroupFilter.HasValue && snap.Definition.Group != _selectedGroupFilter.Value)
            {
                continue;
            }

            TweakRowsPanel.Children.Add(BuildTweakRow(snap));
        }
    }

    private Border BuildTweakRow(TweakStateSnapshot snap)
    {
        TweakDefinition def = snap.Definition;
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 24)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 42)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10)
        };
        AutomationProperties.SetAutomationId(card, $"TweakRow_{def.Id}");
        AutomationProperties.SetName(card, $"{def.Title} ({snap.State})");

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftStack = new StackPanel { Spacing = 4 };
        var titleBlock = new TextBlock
        {
            Text = def.Title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 232, 230)),
            TextWrapping = TextWrapping.Wrap
        };
        leftStack.Children.Add(titleBlock);

        string badgeText = snap.StatusBadgeText ?? snap.State.ToString();
        var stateBlock = new TextBlock
        {
            Text = $"{def.Group} · {def.Risk} risk · {badgeText}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 223, 174, 91))
        };
        AutomationProperties.SetAutomationId(stateBlock, $"TweakState_{def.Id}");
        AutomationProperties.SetName(stateBlock, badgeText);
        leftStack.Children.Add(stateBlock);

        Grid.SetColumn(leftStack, 0);
        grid.Children.Add(leftStack);

        var explainBtn = new Button
        {
            Content = "Explain",
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(explainBtn, $"TweakExplain_{def.Id}");
        AutomationProperties.SetName(explainBtn, $"Explain {def.Title}");
        explainBtn.Click += (_, _) => ShowExplanation(def);
        Grid.SetColumn(explainBtn, 1);
        grid.Children.Add(explainBtn);

        string actionLabel = snap.IsSwitchOn ? "Turn Off" : "Turn On";
        var toggleBtn = new Button
        {
            Content = actionLabel,
            IsEnabled = snap.IsInteractive,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetAutomationId(toggleBtn, $"TweakToggle_{def.Id}");
        AutomationProperties.SetName(toggleBtn, $"{actionLabel} {def.Title}");
        toggleBtn.Click += (_, _) => OnTweakToggleButtonClicked(snap);
        Grid.SetColumn(toggleBtn, 2);
        grid.Children.Add(toggleBtn);

        card.Child = grid;
        return card;
    }

    private void OnTweakToggleButtonClicked(TweakStateSnapshot snap)
    {
        TweakDefinition def = snap.Definition;
        ShowExplanation(def);

        TweakOperationResult result;
        if (def.IsFolderPicker)
        {
            if (snap.IsSwitchOn)
            {
                result = _runtime.Engine.ApplyFolder(def.Id, folderPath: null);
            }
            else
            {
                string defaultShots = Path.Combine(
                    _runtime.Journal.StorageDirectory,
                    "Screenshots");
                Directory.CreateDirectory(defaultShots);
                result = _runtime.Engine.ApplyFolder(def.Id, defaultShots);
            }
        }
        else if (def.IsChoice && def.Choices is { Count: > 0 })
        {
            result = snap.IsSwitchOn
                ? _runtime.Engine.ApplyChoice(def.Id, choiceId: null)
                : _runtime.Engine.ApplyChoice(def.Id, def.Choices[0].ChoiceId);
        }
        else
        {
            result = snap.IsSwitchOn
                ? _runtime.Engine.ApplyToggleOff(def.Id, allowOverwriteDrift: false)
                : _runtime.Engine.ApplyToggleOn(def.Id);
        }

        HandleOperationResult(result);
    }

    private void HandleOperationResult(TweakOperationResult result)
    {
        SetOperationStatus($"{result.Status}: {result.Message}");

        if (result.Status == TweakOperationStatus.DriftConfirmationRequired)
        {
            _pendingDriftedEntryId = result.JournalEntryId;
            _pendingRestoreAllDrift = false;
            SetTextAndName(DriftConfirmText, result.Message);
            DriftConfirmBanner.Visibility = Visibility.Visible;
        }
        else if (result.Status is TweakOperationStatus.Applied or TweakOperationStatus.Restored)
        {
            if (result.PendingRelaunchEffect == TweakEffectClass.ExplorerRelaunch)
            {
                SetTextAndName(RelaunchBannerText, "Restart File Explorer now for this change to take effect.");
                RelaunchBanner.Visibility = Visibility.Visible;
            }
        }

        RefreshAllViews();
    }

    private void ShowExplanation(TweakDefinition def)
    {
        SetTextAndName(ExplanationTitleText, $"{def.Title} ({def.Id})");
        SetTextAndName(ExplanationWhatText, def.Explanation.What);
        SetTextAndName(ExplanationWritesText, def.Explanation.Writes);
        SetTextAndName(ExplanationValueText, def.Explanation.Value);
        SetTextAndName(ExplanationTakesEffectText, def.Explanation.TakesEffect);
        SetTextAndName(ExplanationRiskText, def.Explanation.Risk);
        SetTextAndName(ExplanationUndoText, def.Explanation.Undo);
    }

    private void RefreshStartupView()
    {
        StartupRowsPanel.Children.Clear();
        IReadOnlyList<StartupItemRow> items = _runtime.Startup.ListItems();

        foreach (StartupItemRow row in items)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };
            AutomationProperties.SetAutomationId(card, $"StartupRow_{row.Name}");
            AutomationProperties.SetName(card, $"{row.Name} ({row.Badge})");

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{row.Name} ({row.OwnerSummary})",
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 232, 230))
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{row.WhatItDoes} · {row.ConsequenceLine}",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 168, 168, 170)),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            string btnLabel = row.CanToggle
                ? (row.IsEnabled ? "Disable at Sign-In" : "Enable at Sign-In")
                : "Read-Only (Admin)";
            var btn = new Button
            {
                Content = btnLabel,
                IsEnabled = row.CanToggle,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(btn, $"StartupToggle_{row.Name}");
            AutomationProperties.SetName(btn, $"{btnLabel} {row.Name}");
            btn.Click += (_, _) =>
            {
                StartupToggleResult toggleRes = _runtime.Startup.ToggleItem(row.ItemId, targetEnabled: !row.IsEnabled);
                SetOperationStatus($"{toggleRes.Outcome}: {toggleRes.Message}");
                RefreshAllViews();
            };
            Grid.SetColumn(btn, 1);
            grid.Children.Add(btn);

            card.Child = grid;
            StartupRowsPanel.Children.Add(card);
        }
    }

    private void OnRefreshStartupClick(object sender, RoutedEventArgs e) => RefreshStartupView();

    private void RefreshPrivacyAndSearchView()
    {
        SearchStatusReport searchReport = _runtime.SearchService.ReadStatus();
        SetTextAndName(SearchServiceSummaryText, $"{searchReport.ServiceState}: {searchReport.ServiceSummary}");

        SearchVolumesListPanel.Children.Clear();
        foreach (VolumeIndexingStatus vol in searchReport.Volumes)
        {
            SearchVolumesListPanel.Children.Add(new TextBlock
            {
                Text = $"Volume {vol.RootPath} ({vol.VolumeLabel}, {vol.DriveFormat}): {vol.StatusText}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 190, 190, 192))
            });
        }

        PrivacyCardsPanel.Children.Clear();
        IReadOnlyList<PrivacyCardView> views = _runtime.PrivacyReviews.BuildViews(_runtime.Engine);
        foreach (PrivacyCardView view in views)
        {
            PrivacyCardDefinition cardDef = view.Definition;
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };
            AutomationProperties.SetAutomationId(border, $"PrivacyCard_{cardDef.Id}");
            AutomationProperties.SetName(border, cardDef.Title);

            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock
            {
                Text = cardDef.Title,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 232, 230))
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{cardDef.Meaning} Who needs it: {cardDef.WhoNeedsIt}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 180, 180, 182)),
                TextWrapping = TextWrapping.Wrap
            });

            var statusBlock = new TextBlock
            {
                Text = view.ReviewedLabel,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 223, 174, 91))
            };
            AutomationProperties.SetAutomationId(statusBlock, $"PrivacyReviewedStatus_{cardDef.Id}");
            AutomationProperties.SetName(statusBlock, view.ReviewedLabel);
            stack.Children.Add(statusBlock);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var openBtn = new Button { Content = $"Open in Settings ({cardDef.SettingsUri})" };
            AutomationProperties.SetAutomationId(openBtn, $"PrivacyOpenSettings_{cardDef.Id}");
            openBtn.Click += async (_, _) =>
            {
                await SystemLauncher.OpenSettingsUriAsync(cardDef.SettingsUri).ConfigureAwait(true);
                SetOperationStatus($"Opened {cardDef.SettingsUri}");
            };
            actions.Children.Add(openBtn);

            var markBtn = new Button { Content = "Mark Reviewed Today" };
            AutomationProperties.SetAutomationId(markBtn, $"PrivacyMarkReviewed_{cardDef.Id}");
            markBtn.Click += (_, _) =>
            {
                _runtime.PrivacyReviews.MarkReviewed(cardDef.Id, DateOnly.FromDateTime(DateTime.UtcNow));
                SetOperationStatus($"Marked '{cardDef.Title}' reviewed.");
                RefreshPrivacyAndSearchView();
            };
            actions.Children.Add(markBtn);

            stack.Children.Add(actions);
            border.Child = stack;
            PrivacyCardsPanel.Children.Add(border);
        }
    }

    private async void OnOpenSearchPermissionsClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenSettingsUriAsync(WindowsSearchService.SearchPermissionsUri).ConfigureAwait(true);
        SetOperationStatus($"Opened {WindowsSearchService.SearchPermissionsUri}");
    }

    private async void OnOpenSearchMoreDetailsClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenSettingsUriAsync(WindowsSearchService.SearchMoreDetailsUri).ConfigureAwait(true);
        SetOperationStatus($"Opened {WindowsSearchService.SearchMoreDetailsUri}");
    }

    private void RefreshJournalView()
    {
        ActiveJournalListPanel.Children.Clear();
        IReadOnlyList<JournalEntry> active = _runtime.Journal.GetActiveEntriesNewestFirst();

        foreach (JournalEntry entry in active)
        {
            var row = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8)
            };
            AutomationProperties.SetAutomationId(row, $"JournalEntry_{entry.Id}");

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"{entry.TweakId} · {entry.Kind} · applied {entry.AppliedAt:yyyy-MM-dd HH:mm:ss 'UTC'}"),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 232, 230))
            };
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);

            var restoreBtn = new Button { Content = "Restore" };
            AutomationProperties.SetAutomationId(restoreBtn, $"RestoreEntryButton_{entry.TweakId}");
            AutomationProperties.SetName(restoreBtn, $"Restore {entry.TweakId}");
            restoreBtn.Click += (_, _) =>
            {
                TweakOperationResult res = _runtime.Engine.RestoreEntry(entry.Id, allowOverwriteDrift: false);
                HandleOperationResult(res);
            };
            Grid.SetColumn(restoreBtn, 1);
            grid.Children.Add(restoreBtn);

            row.Child = grid;
            ActiveJournalListPanel.Children.Add(row);
        }

        bool isPro = _runtime.Entitlements.Current.IsPro;
        SetTextAndName(
            HistoryScopeLabel,
            isPro
                ? "Change History (Unlimited Window — Pro Edition)"
                : "Change History (Last 7 Days — Free Edition)");

        HistoryListPanel.Children.Clear();
        IReadOnlyList<HistoryEventRecord> history = _runtime.Journal.ReadHistory(isPro, DateTimeOffset.UtcNow);
        foreach (HistoryEventRecord ev in history.Take(50))
        {
            HistoryListPanel.Children.Add(new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"{ev.At:yyyy-MM-dd HH:mm:ss 'UTC'} · {ev.Event} · {ev.Entry.TweakId}"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 170, 170, 172))
            });
        }
    }

    private void OnRestoreAllClick(object sender, RoutedEventArgs e)
    {
        RestoreAllReport report = _runtime.Engine.RestoreAll(confirmedDriftedEntryIds: null, skipDriftedEntries: false);
        if (report.RequiresDriftConfirmation)
        {
            _pendingRestoreAllDrift = true;
            _pendingDriftedEntryId = null;
            SetTextAndName(
                DriftConfirmText,
                string.Create(CultureInfo.InvariantCulture, $"{report.DriftedEntries.Count} setting(s) were changed outside Tune. Overwrite with original captured values?"));
            DriftConfirmBanner.Visibility = Visibility.Visible;
            SetOperationStatus("Drift confirmation required before Restore All.");
            return;
        }

        FinishRestoreAll(report);
    }

    private void OnConfirmOverwriteDriftClick(object sender, RoutedEventArgs e)
    {
        DriftConfirmBanner.Visibility = Visibility.Collapsed;
        if (_pendingRestoreAllDrift)
        {
            var allDriftedIds = new HashSet<string>(
                _runtime.Engine.CheckDrift().Select(d => d.Entry.Id),
                StringComparer.Ordinal);
            RestoreAllReport report = _runtime.Engine.RestoreAll(confirmedDriftedEntryIds: allDriftedIds, skipDriftedEntries: false);
            FinishRestoreAll(report);
        }
        else if (!string.IsNullOrWhiteSpace(_pendingDriftedEntryId))
        {
            TweakOperationResult res = _runtime.Engine.RestoreEntry(_pendingDriftedEntryId, allowOverwriteDrift: true);
            HandleOperationResult(res);
        }
    }

    private void OnSkipDriftedClick(object sender, RoutedEventArgs e)
    {
        DriftConfirmBanner.Visibility = Visibility.Collapsed;
        if (_pendingRestoreAllDrift)
        {
            RestoreAllReport report = _runtime.Engine.RestoreAll(confirmedDriftedEntryIds: null, skipDriftedEntries: true);
            FinishRestoreAll(report);
        }
        else
        {
            SetOperationStatus("Kept external value; setting was not overwritten.");
        }
    }

    private void FinishRestoreAll(RestoreAllReport report)
    {
        int restoredCount = report.Results.Count(r => r.Status == TweakOperationStatus.Restored);
        SetOperationStatus(string.Create(CultureInfo.InvariantCulture, $"Restore All completed: restored {restoredCount} change(s) in reverse order."));
        if (report.PendingRelaunchEffects.Contains(TweakEffectClass.ExplorerRelaunch))
        {
            SetTextAndName(RelaunchBannerText, "Restart File Explorer for restored Explorer/Taskbar changes to take effect.");
            RelaunchBanner.Visibility = Visibility.Visible;
        }
        RefreshAllViews();
    }

    private async void OnOpenJournalFolderClick(object sender, RoutedEventArgs e)
    {
        await SystemLauncher.OpenFolderAsync(_runtime.Journal.StorageDirectory).ConfigureAwait(true);
        SetOperationStatus($"Opened journal folder: {_runtime.Journal.StorageDirectory}");
    }

    private void OnRestartExplorerNowClick(object sender, RoutedEventArgs e)
    {
        ExplorerRestartResult res = _runtime.Restarter.RestartPolite();
        RelaunchBanner.Visibility = Visibility.Collapsed;
        SetOperationStatus($"{res.Status}: {res.Message}");
    }

    private void OnDismissRelaunchClick(object sender, RoutedEventArgs e)
    {
        RelaunchBanner.Visibility = Visibility.Collapsed;
    }

    private void RefreshPresetsView()
    {
        ShippedPresetsPanel.Children.Clear();
        foreach (PresetDefinition preset in _runtime.ProFeatures.ShippedPresets)
        {
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 22, 22, 24)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 42)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(new TextBlock
            {
                Text = preset.Name,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 232, 230))
            });
            stack.Children.Add(new TextBlock
            {
                Text = preset.Description,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 175, 175, 178)),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);

            var applyBtn = new Button
            {
                Content = $"Apply {preset.Name}",
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(applyBtn, $"ApplyPreset_{preset.Id}");
            AutomationProperties.SetName(applyBtn, $"Apply {preset.Name}");
            applyBtn.Click += (_, _) =>
            {
                PresetApplyResult? res = _runtime.Presets?.ApplyPreset(preset);
                if (res is null)
                {
                    return;
                }

                int applied = res.Outcomes.Count(o => o.Status == PresetItemStatus.Applied);
                int skipped = res.Outcomes.Count(o => o.Status != PresetItemStatus.Applied);
                string summary = string.Create(CultureInfo.InvariantCulture, $"Preset '{res.PresetName}': Applied {applied}, Skipped/Refused {skipped}.");
                SetTextAndName(PresetApplyStatusText, summary);
                SetOperationStatus(summary);
                RefreshAllViews();
            };
            Grid.SetColumn(applyBtn, 1);
            grid.Children.Add(applyBtn);

            border.Child = grid;
            ShippedPresetsPanel.Children.Add(border);
        }
    }

    private void OnGenerateReportClick(object sender, RoutedEventArgs e)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? report = _runtime.ProFeatures.BuildMarkdownReport(
            now,
            $"Windows 11 ({Environment.OSVersion.Version})",
            _runtime.Journal.GetAllEntries(),
            _runtime.Engine.CheckDrift(),
            _runtime.Journal.ReadHistory(proUnlimitedWindow: true, now));

        if (report is null)
        {
            SetOperationStatus("The report is not part of this build.");
            return;
        }

        GeneratedReportTextBox.Text = report;
        AutomationProperties.SetName(GeneratedReportTextBox, report);
        SetOperationStatus("Generated 'What changed on this PC' Markdown report.");
    }

    private void OnActivateLicenseClick(object sender, RoutedEventArgs e)
    {
        EntitlementSnapshot snap = _runtime.Entitlements.ActivateKey(LicenseKeyInputBox.Text ?? string.Empty);
        SetOperationStatus(snap.StatusMessage ?? "License check completed.");
        RefreshAllViews();
    }

    private void OnDeactivateLicenseClick(object sender, RoutedEventArgs e)
    {
        _runtime.Entitlements.DeactivateKey();
        LicenseKeyInputBox.Text = string.Empty;
        SetOperationStatus("License key deactivated.");
        RefreshAllViews();
    }

    private async void OnCheckForUpdatesClick(object sender, RoutedEventArgs e)
    {
        SetTextAndName(UpdateStatusText, "Checking for updates...");
        UpdateResult res = await _runtime.Updates.CheckAsync(TuneRuntime.InstalledAppVersion, CancellationToken.None).ConfigureAwait(true);
        if (res.State == UpdateState.Available && res.Version is not null && res.DownloadPage is not null)
        {
            _latestUpdateDownloadUri = res.DownloadPage;
            OpenUpdateDownloadButton.Visibility = Visibility.Visible;
            SetTextAndName(UpdateStatusText, $"Update available: v{res.Version} ({res.DownloadPage})");
        }
        else if (res.State == UpdateState.Current)
        {
            OpenUpdateDownloadButton.Visibility = Visibility.Collapsed;
            SetTextAndName(UpdateStatusText, $"Ambysto Tune is up to date (v{TuneRuntime.InstalledAppVersion.ToString(3)}).");
        }
        else
        {
            OpenUpdateDownloadButton.Visibility = Visibility.Collapsed;
            SetTextAndName(UpdateStatusText, "Could not check for updates right now.");
        }
    }

    private async void OnOpenUpdateDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateDownloadUri is not null)
        {
            await SystemLauncher.OpenWebPageAsync(_latestUpdateDownloadUri).ConfigureAwait(true);
            SetOperationStatus($"Opened {_latestUpdateDownloadUri}");
        }
    }

    private void SetOperationStatus(string message)
    {
        SetTextAndName(OperationStatusText, message);
    }

    private static void SetTextAndName(TextBlock element, string text)
    {
        element.Text = text;
        AutomationProperties.SetName(element, text);
    }
}
