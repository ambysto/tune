using System;
using System.Collections.Generic;
using System.Linq;

namespace Ambysto.Tune.Core.Tweaks;

public static class TweakCatalog
{
    public const string ExplorerAdvancedDomain = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    public const string TaskbarDevSettingsDomain = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings";
    public const string ExplorerCabinetStateDomain = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CabinetState";
    public const string PersonalizeDomain = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    public const string VisualEffectsDomain = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    public const string ControlPanelKeyboardDomain = @"Control Panel\Keyboard";
    public const string InputSettingsDomain = @"Software\Microsoft\Input\Settings";
    public const string UserShellFoldersDomain = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    public const string AdvertisingInfoDomain = @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    public const string ContentDeliveryDomain = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    public const string UserProfileEngagementDomain = @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement";
    public const string SearchSettingsDomain = @"Software\Microsoft\Windows\CurrentVersion\SearchSettings";
    public const string ScreenshotsValueName = "{B7BEDE81-DF94-4682-A7D8-57A52620B86F}";

    private static readonly IReadOnlyList<string> s_neverTouchSecurityDomainPrefixes = new[]
    {
        @"Software\Microsoft\Windows Defender",
        @"Software\Policies\Microsoft\Windows Defender",
        @"System\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy",
        @"Software\Policies\Microsoft\WindowsFirewall",
        @"Software\Policies\Microsoft\FVE",
        @"Software\Policies\Microsoft\Windows\WindowsUpdate",
        @"Software\Microsoft\Windows\CurrentVersion\WindowsUpdate",
        @"Software\Microsoft\Windows\CurrentVersion\Policies\System",
        @"Software\Microsoft\Security Center"
    };

    private static readonly IReadOnlyList<(string Domain, string Key)> s_neverTouchSecurityDomainKeys = new[]
    {
        (@"Software\Microsoft\Windows Defender", "DisableAntiSpyware"),
        (@"Software\Policies\Microsoft\Windows Defender", "DisableAntiSpyware"),
        (@"System\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall"),
        (@"Software\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled"),
        (@"Software\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation"),
        (@"Software\Policies\Microsoft\FVE", "UseAdvancedStartup"),
        (@"Software\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate"),
        (@"Software\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA"),
        (@"Software\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin")
    };

    private static readonly IReadOnlyList<TweakDefinition> s_all = BuildCatalog();
    private static readonly IReadOnlyDictionary<string, TweakDefinition> s_byId =
        s_all.ToDictionary(t => t.Id, StringComparer.Ordinal);

    private static readonly IReadOnlySet<string> s_allowedDomains =
        new HashSet<string>(s_all.SelectMany(t => t.Writes.Select(w => NormalizeDomain(w.Domain))), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<(string Domain, string Key)> s_allowedDomainKeys =
        s_all.SelectMany(t => t.Writes.Select(w => (NormalizeDomain(w.Domain), w.Key)))
            .ToHashSet(DomainKeyComparer.Instance);

    public static IReadOnlyList<TweakDefinition> All => s_all;
    public static IReadOnlyDictionary<string, TweakDefinition> ById => s_byId;
    public static IReadOnlySet<string> AllowedDomains => s_allowedDomains;
    public static IReadOnlySet<(string Domain, string Key)> AllowedDomainKeys => s_allowedDomainKeys;
    public static IReadOnlyList<string> NeverTouchSecurityDomainPrefixes => s_neverTouchSecurityDomainPrefixes;
    public static IReadOnlyList<(string Domain, string Key)> NeverTouchSecurityDomainKeys => s_neverTouchSecurityDomainKeys;

    public static bool IsAllowedDomainKey(string domain, string key)
    {
        if (string.IsNullOrWhiteSpace(domain) || string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (IsNeverTouchSecurityKey(domain, key))
        {
            return false;
        }

        return s_allowedDomainKeys.Contains((NormalizeDomain(domain), key.Trim()));
    }

    public static bool IsNeverTouchSecurityKey(string domain, string key)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        string normDomain = NormalizeDomain(domain);
        string normKey = (key ?? string.Empty).Trim();

        foreach (string prefix in s_neverTouchSecurityDomainPrefixes)
        {
            if (normDomain.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                normDomain.StartsWith(prefix + @"\", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach ((string secDomain, string secKey) in s_neverTouchSecurityDomainKeys)
        {
            if (normDomain.Equals(secDomain, StringComparison.OrdinalIgnoreCase) &&
                normKey.Equals(secKey, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string NormalizeDomain(string domain)
    {
        string trimmed = domain.Trim();
        if (trimmed.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Substring(5);
        }
        else if (trimmed.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Substring(18);
        }

        return trimmed.Trim('\\');
    }

    private static List<TweakDefinition> BuildCatalog()
    {
        var list = new List<TweakDefinition>
        {
            // Group 1: Explorer (10 tweaks)
            CreateToggle(
                id: "explorer.show_hidden",
                title: "Show hidden files and folders",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Medium,
                riskConsequence: "system and hidden files become visible in File Explorer",
                domain: ExplorerAdvancedDomain,
                key: "Hidden",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(2),
                what: "Shows hidden files, folders, and drives in File Explorer."),

            CreateToggle(
                id: "explorer.show_extensions",
                title: "Show all file name extensions",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "HideFileExt",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Displays the file extension on every file in File Explorer instead of hiding known types."),

            CreateToggle(
                id: "explorer.show_super_hidden",
                title: "Show protected operating-system files",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Medium,
                riskConsequence: "protected operating-system files become visible and could be moved or deleted by mistake",
                domain: ExplorerAdvancedDomain,
                key: "ShowSuperHidden",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Reveals system-protected files such as desktop.ini in File Explorer."),

            CreateToggle(
                id: "explorer.full_path_title",
                title: "Show full folder path in title bar",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerCabinetStateDomain,
                key: "FullPath",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Displays the full directory path in the File Explorer window title."),

            CreateChoice(
                id: "explorer.launch_to",
                title: "Open File Explorer to",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                domain: ExplorerAdvancedDomain,
                key: "LaunchTo",
                systemDefault: TypedTweakValue.FromInt(2),
                choices: new[]
                {
                    new TweakChoiceOption("this_pc", "This PC", new[] { TypedTweakValue.FromInt(1) }),
                    new TweakChoiceOption("home", "Home (Quick access)", new[] { TypedTweakValue.FromInt(2) })
                },
                what: "Chooses whether new File Explorer windows open to This PC or Home."),

            CreateToggle(
                id: "explorer.nav_expand_current",
                title: "Expand navigation pane to current folder",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "NavPaneExpandToCurrentFolder",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Automatically expands the left sidebar tree in File Explorer to follow the open folder."),

            CreateToggle(
                id: "explorer.nav_show_all_folders",
                title: "Show all folders in navigation pane",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "NavPaneShowAllFolders",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Shows all user profile and system folders in the File Explorer navigation pane."),

            CreateToggle(
                id: "explorer.separate_process",
                title: "Launch folder windows in a separate process",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "SeparateProcess",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Runs File Explorer folder windows in their own process so a hung window does not freeze the taskbar."),

            CreateToggle(
                id: "explorer.status_bar",
                title: "Show status bar in File Explorer",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "ShowStatusBar",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Shows item count and view buttons at the bottom of every File Explorer window."),

            CreateToggle(
                id: "explorer.check_boxes",
                title: "Use item check boxes to select files",
                group: TweakGroup.Explorer,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "AutoCheckSelect",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Shows selection check boxes beside files and folders in File Explorer."),

            // Group 2: Taskbar & Start (8 tweaks)
            CreateChoice(
                id: "taskbar.alignment",
                title: "Taskbar icon alignment",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                domain: ExplorerAdvancedDomain,
                key: "TaskbarAl",
                systemDefault: TypedTweakValue.FromInt(1),
                choices: new[]
                {
                    new TweakChoiceOption("left", "Left", new[] { TypedTweakValue.FromInt(0) }),
                    new TweakChoiceOption("center", "Center", new[] { TypedTweakValue.FromInt(1) })
                },
                what: "Aligns taskbar app icons and the Start button to the left edge or center of the screen."),

            CreateToggle(
                id: "taskbar.hide_task_view",
                title: "Hide Task View button on taskbar",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "ShowTaskViewButton",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Hides the Task View virtual-desktop button on the taskbar (Win+Tab still works)."),

            CreateToggle(
                id: "taskbar.hide_widgets",
                title: "Hide Widgets button on taskbar",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "TaskbarDa",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Removes the Widgets board button from the taskbar."),

            CreateToggle(
                id: "taskbar.show_seconds",
                title: "Show seconds in system tray clock",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "ShowSecondsInSystemClock",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Displays seconds in the taskbar notification area clock."),

            CreateToggle(
                id: "taskbar.end_task_button",
                title: "Show End task in taskbar right-click menu",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Medium,
                riskConsequence: "right-clicking a taskbar app offers End task, which closes it without saving",
                domain: TaskbarDevSettingsDomain,
                key: "TaskbarEndTask",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Adds the developer End task option to taskbar jump lists."),

            CreateToggle(
                id: "start.no_recommendations",
                title: "Hide Start menu tips and app recommendations",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "Start_IrisRecommendations",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Turns off promotional tips and suggested apps inside the Start menu."),

            CreateToggle(
                id: "start.no_recent_docs",
                title: "Hide recently opened files in Start and Jump Lists",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "Start_TrackDocs",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Stops showing recently opened files in the Start menu Recommended section and taskbar Jump Lists."),

            CreateToggle(
                id: "start.no_account_notifications",
                title: "Hide account notifications on the Start menu",
                group: TweakGroup.Taskbar,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "Start_AccountNotifications",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Hides Microsoft account badge notifications on the Start menu user profile icon."),

            // Group 3: Animations & Appearance (5 tweaks)
            CreateToggle(
                id: "theme.dark_apps",
                title: "Use dark mode for applications",
                group: TweakGroup.Animations,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: PersonalizeDomain,
                key: "AppsUseLightTheme",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Sets the default Windows app theme to dark mode."),

            CreateToggle(
                id: "theme.dark_system",
                title: "Use dark mode for taskbar and system shell",
                group: TweakGroup.Animations,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: PersonalizeDomain,
                key: "SystemUsesLightTheme",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Sets the taskbar, Start menu, and action center to dark mode."),

            CreateToggle(
                id: "theme.no_transparency",
                title: "Turn off window and taskbar transparency effects",
                group: TweakGroup.Animations,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: PersonalizeDomain,
                key: "EnableTransparency",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Disables Mica and Acrylic translucent background effects on windows and the taskbar."),

            CreateToggle(
                id: "anim.no_taskbar_animations",
                title: "Turn off taskbar animations",
                group: TweakGroup.Animations,
                effect: TweakEffectClass.ExplorerRelaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ExplorerAdvancedDomain,
                key: "TaskbarAnimations",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Disables sliding and badge animations on the taskbar."),

            CreateChoice(
                id: "visual.effects_mode",
                title: "Visual effects preset",
                group: TweakGroup.Animations,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                domain: VisualEffectsDomain,
                key: "VisualFXSetting",
                systemDefault: TypedTweakValue.FromInt(0),
                choices: new[]
                {
                    new TweakChoiceOption("let_windows_choose", "Let Windows choose", new[] { TypedTweakValue.FromInt(0) }),
                    new TweakChoiceOption("best_appearance", "Best appearance", new[] { TypedTweakValue.FromInt(1) }),
                    new TweakChoiceOption("best_performance", "Best performance", new[] { TypedTweakValue.FromInt(2) })
                },
                what: "Selects the Windows visual-effects profile for window shadows and animations."),

            // Group 4: Keyboard & Text (3 tweaks)
            CreateToggle(
                id: "kb.prtscn_snipping",
                title: "Use Print Screen key to open Screen Snipping",
                group: TweakGroup.Keyboard,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ControlPanelKeyboardDomain,
                key: "PrintScreenKeyForSnippingEnabled",
                target: TypedTweakValue.FromInt(1),
                systemDefault: TypedTweakValue.FromInt(0),
                what: "Opens the Windows Snipping Tool overlay when pressing the Print Screen key."),

            CreateToggle(
                id: "text.no_hwkb_prediction",
                title: "Turn off hardware keyboard text suggestions",
                group: TweakGroup.Keyboard,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: InputSettingsDomain,
                key: "EnableHwkbTextPrediction",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Disables floating word prediction popups while typing on a physical keyboard."),

            CreateToggle(
                id: "text.no_hwkb_autocorrect",
                title: "Turn off hardware keyboard autocorrect",
                group: TweakGroup.Keyboard,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: InputSettingsDomain,
                key: "EnableHwkbAutocorrect",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Stops Windows from automatically replacing misspelled words typed on a physical keyboard."),

            // Group 5: Screenshots (1 folder picker tweak)
            CreateFolderTweak(
                id: "shot.folder",
                title: "Screenshots save folder",
                group: TweakGroup.Screenshots,
                effect: TweakEffectClass.Immediate,
                domain: UserShellFoldersDomain,
                key: ScreenshotsValueName,
                systemDefault: TypedTweakValue.FromString(@"%USERPROFILE%\Pictures\Screenshots"),
                what: "Changes the folder where Win+PrtScn and Snipping Tool save screenshots."),

            // Group 6: Privacy & Search (5 tweaks)
            CreateToggle(
                id: "priv.no_advertising_id",
                title: "Turn off Windows advertising ID",
                group: TweakGroup.Privacy,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: AdvertisingInfoDomain,
                key: "Enabled",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Prevents apps from using your Windows advertising ID for cross-app personalized ads.",
                policyGuards: new[]
                {
                    new PolicyGuardSpec(true, @"Software\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy"),
                    new PolicyGuardSpec(false, @"Software\Policies\Microsoft\Windows\AdvertisingInfo", "DisabledByGroupPolicy")
                }),

            CreateToggle(
                id: "priv.no_welcome_experience",
                title: "Turn off Windows welcome experience after updates",
                group: TweakGroup.Privacy,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ContentDeliveryDomain,
                key: "SubscribedContent-310093Enabled",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Stops Windows from showing full-screen welcome highlights after feature updates.",
                policyGuards: new[]
                {
                    new PolicyGuardSpec(true, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures"),
                    new PolicyGuardSpec(false, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures")
                }),

            CreateToggle(
                id: "priv.no_windows_tips",
                title: "Turn off tips and suggestions while using Windows",
                group: TweakGroup.Privacy,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: ContentDeliveryDomain,
                key: "SubscribedContent-338389Enabled",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Stops Windows from showing pop-up tips and feature suggestions during normal use.",
                policyGuards: new[]
                {
                    new PolicyGuardSpec(true, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding"),
                    new PolicyGuardSpec(false, @"Software\Policies\Microsoft\Windows\CloudContent", "DisableSoftLanding")
                }),

            CreateToggle(
                id: "priv.no_finish_setup_nags",
                title: "Turn off 'Finish setting up your device' prompts",
                group: TweakGroup.Privacy,
                effect: TweakEffectClass.NextAppLaunch,
                risk: TweakRiskLevel.Low,
                riskConsequence: null,
                domain: UserProfileEngagementDomain,
                key: "ScoobeSystemSettingEnabled",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Disables full-screen reminders asking you to link services and finish setting up Windows."),

            CreateToggle(
                id: "search.no_web_highlights",
                title: "Turn off search box web highlights and dynamic content",
                group: TweakGroup.Privacy,
                effect: TweakEffectClass.Immediate,
                risk: TweakRiskLevel.Experimental,
                riskConsequence: null,
                domain: SearchSettingsDomain,
                key: "IsDynamicSearchBoxEnabled",
                target: TypedTweakValue.FromInt(0),
                systemDefault: TypedTweakValue.FromInt(1),
                what: "Disables dynamic web highlights and trending illustrations inside the taskbar search box.",
                policyGuards: new[]
                {
                    new PolicyGuardSpec(true, @"Software\Policies\Microsoft\Windows\Windows Search", "EnableDynamicContentInWSB"),
                    new PolicyGuardSpec(false, @"Software\Policies\Microsoft\Windows\Windows Search", "EnableDynamicContentInWSB")
                })
        };

        return list;
    }

    private static TweakDefinition CreateToggle(
        string id,
        string title,
        TweakGroup group,
        TweakEffectClass effect,
        TweakRiskLevel risk,
        string? riskConsequence,
        string domain,
        string key,
        TypedTweakValue target,
        TypedTweakValue systemDefault,
        string what,
        IReadOnlyList<PolicyGuardSpec>? policyGuards = null)
    {
        var writes = new[]
        {
            new TweakWriteSpec(domain, key, target.Type, target, systemDefault)
        };

        string writesRendered = RenderWrites(writes);
        string takesEffectText = DescribeEffect(effect);
        string riskText = DescribeRisk(risk, riskConsequence);
        string undoText = DescribeUndo(effect);

        var explanation = new TweakExplanation(
            What: what,
            Writes: writesRendered,
            Value: target.FormatDisplay(),
            TakesEffect: takesEffectText,
            Risk: riskText,
            Undo: undoText);

        return new TweakDefinition(
            Id: id,
            Title: title,
            Group: group,
            Effect: effect,
            Risk: risk,
            RiskConsequence: riskConsequence,
            Writes: writes,
            Explanation: explanation,
            Choices: null,
            IsFolderPicker: false,
            PolicyGuards: policyGuards);
    }

    private static TweakDefinition CreateChoice(
        string id,
        string title,
        TweakGroup group,
        TweakEffectClass effect,
        TweakRiskLevel risk,
        string domain,
        string key,
        TypedTweakValue systemDefault,
        TweakChoiceOption[] choices,
        string what)
    {
        var writes = new[]
        {
            new TweakWriteSpec(domain, key, choices[0].TargetValues[0].Type, choices[0].TargetValues[0], systemDefault)
        };

        string writesRendered = RenderWrites(writes);
        string valuesSummary = string.Join(" / ", choices.Select(c => $"{c.Label}: {c.TargetValues[0].FormatDisplay()}")) +
                               " (Windows default: the value is removed)";

        var explanation = new TweakExplanation(
            What: what,
            Writes: writesRendered,
            Value: valuesSummary,
            TakesEffect: DescribeEffect(effect),
            Risk: DescribeRisk(risk, null),
            Undo: DescribeUndo(effect));

        return new TweakDefinition(
            Id: id,
            Title: title,
            Group: group,
            Effect: effect,
            Risk: risk,
            RiskConsequence: null,
            Writes: writes,
            Explanation: explanation,
            Choices: choices,
            IsFolderPicker: false);
    }

    private static TweakDefinition CreateFolderTweak(
        string id,
        string title,
        TweakGroup group,
        TweakEffectClass effect,
        string domain,
        string key,
        TypedTweakValue systemDefault,
        string what)
    {
        var writes = new[]
        {
            new TweakWriteSpec(domain, key, TweakValueType.String, systemDefault, systemDefault)
        };

        var explanation = new TweakExplanation(
            What: what,
            Writes: RenderWrites(writes),
            Value: "<chosen folder> (Windows default: the value is removed)",
            TakesEffect: DescribeEffect(effect),
            Risk: DescribeRisk(TweakRiskLevel.Low, null),
            Undo: DescribeUndo(effect));

        return new TweakDefinition(
            Id: id,
            Title: title,
            Group: group,
            Effect: effect,
            Risk: TweakRiskLevel.Low,
            RiskConsequence: null,
            Writes: writes,
            Explanation: explanation,
            Choices: null,
            IsFolderPicker: true);
    }

    private static string RenderWrites(IReadOnlyList<TweakWriteSpec> writes) =>
        string.Join(", ", writes.Select(w => $"`HKCU\\{w.Domain}` `{w.Key}` ({TweakDefinition.FormatValueTypeName(w.Type)})"));

    private static string DescribeEffect(TweakEffectClass effect) => effect switch
    {
        TweakEffectClass.Immediate => "Immediately.",
        TweakEffectClass.NextAppLaunch => "The next time each app or window opens.",
        TweakEffectClass.ExplorerRelaunch => "After File Explorer is restarted (Tune asks first).",
        _ => "Immediately."
    };

    private static string DescribeRisk(TweakRiskLevel risk, string? consequence) => risk switch
    {
        TweakRiskLevel.Low => "low",
        TweakRiskLevel.Medium => string.IsNullOrWhiteSpace(consequence) ? "medium" : $"medium ({consequence})",
        TweakRiskLevel.Experimental => "experimental (behavior can vary across Windows 11 builds)",
        _ => "low"
    };

    private static string DescribeUndo(TweakEffectClass effect)
    {
        const string baseUndo = "Turn it off (the switch, the \"Windows default\" choice, or \"Restore previous location\"): Tune writes the original value it saved back, or removes the value when there was none.";
        return effect == TweakEffectClass.ExplorerRelaunch
            ? baseUndo + " Tune offers to restart File Explorer again so the change disappears."
            : baseUndo;
    }

    private sealed class DomainKeyComparer : IEqualityComparer<(string Domain, string Key)>
    {
        public static readonly DomainKeyComparer Instance = new();

        public bool Equals((string Domain, string Key) x, (string Domain, string Key) y) =>
            string.Equals(x.Domain, y.Domain, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Domain, string Key) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Domain),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Key));
    }
}
