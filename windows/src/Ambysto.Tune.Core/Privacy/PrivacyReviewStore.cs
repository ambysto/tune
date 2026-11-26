using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Ambysto.Tune.Core.Journal;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.Core.Privacy;

public sealed record PrivacyCardDefinition(
    string Id,
    string Title,
    string SettingsUri,
    string Meaning,
    string WhoNeedsIt,
    string WhatToLookFor,
    string? AssociatedTweakId = null);

public sealed record PrivacyCardView(
    PrivacyCardDefinition Definition,
    string? LastReviewedDateIso,
    string ReviewedLabel,
    TweakStateSnapshot? AssociatedTweak);

public static class PrivacyCatalog
{
    public static IReadOnlyList<PrivacyCardDefinition> All { get; } = new[]
    {
        new PrivacyCardDefinition(
            Id: "privacy.general",
            Title: "General & Advertising ID",
            SettingsUri: "ms-settings:privacy-general",
            Meaning: "Controls your per-user Windows Advertising ID, locally relevant content based on language list, and suggested content in the Settings app.",
            WhoNeedsIt: "Anyone who wants to stop apps from profiling their usage across Windows or showing promotional banners inside Settings.",
            WhatToLookFor: "Review 'Let apps show me personalized ads by using my advertising ID' and 'Show me suggested content in the Settings app'.",
            AssociatedTweakId: "priv.no_advertising_id"),

        new PrivacyCardDefinition(
            Id: "privacy.speech",
            Title: "Speech Recognition",
            SettingsUri: "ms-settings:privacy-speech",
            Meaning: "Controls whether Windows sends voice clips to Microsoft cloud speech recognition services.",
            WhoNeedsIt: "Users who do not use cloud voice typing or dictation and prefer keeping voice audio local.",
            WhatToLookFor: "Check 'Online speech recognition' and turn it off if you do not dictate text using cloud speech services.",
            AssociatedTweakId: null),

        new PrivacyCardDefinition(
            Id: "privacy.inkingtyping",
            Title: "Inking & Typing Personalization",
            SettingsUri: "ms-settings:privacy-inkingtyping",
            Meaning: "Controls your custom typing and handwriting dictionary used to personalize suggestions.",
            WhoNeedsIt: "Users who want to inspect or clear their personal typing dictionary or disable hardware keyboard text suggestions.",
            WhatToLookFor: "Check 'Custom inking and typing dictionary' and verify whether you want personalized word predictions.",
            AssociatedTweakId: "text.no_hwkb_prediction"),

        new PrivacyCardDefinition(
            Id: "privacy.feedback",
            Title: "Diagnostics & Feedback",
            SettingsUri: "ms-settings:privacy-feedback",
            Meaning: "Controls optional diagnostic data, tailored experiences, and Windows tips and feedback frequency.",
            WhoNeedsIt: "Anyone who wants to minimize telemetry to required diagnostics only and silence Windows tips.",
            WhatToLookFor: "Review 'Send optional diagnostic data', 'Tailored experiences', and 'Feedback frequency'.",
            AssociatedTweakId: "priv.no_windows_tips"),

        new PrivacyCardDefinition(
            Id: "privacy.activityhistory",
            Title: "Activity History & Recent Items",
            SettingsUri: "ms-settings:privacy-activityhistory",
            Meaning: "Controls whether Windows tracks recent app, file, and browsing activity on this PC.",
            WhoNeedsIt: "Users on shared screens or anyone who does not want recent activity stored locally.",
            WhatToLookFor: "Check 'Store my activity history on this device' and use 'Clear activity history' if desired.",
            AssociatedTweakId: "start.no_recent_docs"),

        new PrivacyCardDefinition(
            Id: "privacy.location",
            Title: "Location Services",
            SettingsUri: "ms-settings:privacy-location",
            Meaning: "Controls whether Windows and desktop or Store apps can read your device's physical or network location.",
            WhoNeedsIt: "Desktop PC users or laptop users who only want specific apps (or none) to know their location.",
            WhatToLookFor: "Review the master 'Location services' toggle and per-app location permissions below it.",
            AssociatedTweakId: null),

        new PrivacyCardDefinition(
            Id: "privacy.webcam",
            Title: "Camera Access",
            SettingsUri: "ms-settings:privacy-webcam",
            Meaning: "Controls which Microsoft Store apps and desktop programs are permitted to capture video from your webcam.",
            WhoNeedsIt: "Anyone with a built-in or USB webcam who wants to verify only trusted video calling apps have access.",
            WhatToLookFor: "Check 'Let apps access your camera' and the list of desktop apps that recently accessed the camera.",
            AssociatedTweakId: null),

        new PrivacyCardDefinition(
            Id: "privacy.microphone",
            Title: "Microphone Access",
            SettingsUri: "ms-settings:privacy-microphone",
            Meaning: "Controls which Microsoft Store apps and desktop programs can record audio from your microphone.",
            WhoNeedsIt: "Anyone with a headset or microphone who wants to audit which apps can listen in.",
            WhatToLookFor: "Check 'Let apps access your microphone' and review recent microphone access timestamps.",
            AssociatedTweakId: null)
    };
}

public sealed class PrivacyReviewStore
{
    private readonly string _filePath;
    private readonly Dictionary<string, string> _reviewedByCardId = new(StringComparer.Ordinal);

    public PrivacyReviewStore(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        Directory.CreateDirectory(storageDirectory);
        _filePath = Path.Combine(storageDirectory, "privacy-reviews.json");
        LoadFromDisk();
    }

    public string? GetReviewedDate(string cardId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cardId);
        return _reviewedByCardId.TryGetValue(cardId, out string? iso) ? iso : null;
    }

    public void MarkReviewed(string cardId, DateOnly date)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cardId);
        string iso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _reviewedByCardId[cardId] = iso;
        SaveToDisk();
    }

    public IReadOnlyList<PrivacyCardView> BuildViews(TweakEngine? engine = null)
    {
        var views = new List<PrivacyCardView>(PrivacyCatalog.All.Count);
        foreach (PrivacyCardDefinition card in PrivacyCatalog.All)
        {
            string? reviewedIso = GetReviewedDate(card.Id);
            string label = reviewedIso is null ? "Not reviewed yet" : $"Reviewed on {reviewedIso}";
            TweakStateSnapshot? assoc = null;
            if (engine is not null && !string.IsNullOrWhiteSpace(card.AssociatedTweakId) && TweakCatalog.ById.ContainsKey(card.AssociatedTweakId))
            {
                assoc = engine.EvaluateState(card.AssociatedTweakId);
            }

            views.Add(new PrivacyCardView(card, reviewedIso, label, assoc));
        }

        return views;
    }

    private void LoadFromDisk()
    {
        _reviewedByCardId.Clear();
        if (!File.Exists(_filePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("reviews", out JsonElement reviewsEl) &&
                reviewsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in reviewsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is string dateStr)
                    {
                        _reviewedByCardId[prop.Name] = dateStr;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore malformed or unreadable review state; start fresh in memory.
        }
    }

    private void SaveToDisk()
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", 1);
            writer.WritePropertyName("reviews");
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> kvp in _reviewedByCardId)
            {
                writer.WriteString(kvp.Key, kvp.Value);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        _ = AtomicFileWriter.TryWriteAtomically(_filePath, ms.ToArray(), out _);
    }
}
