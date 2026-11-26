using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ambysto.Tune.Core.Startup;
using Ambysto.Tune.Core.Tweaks;

namespace Ambysto.Tune.Core.Journal;

public static class RestoreScriptGenerator
{
    public static string QuotePowerShellSingle(string value)
    {
        string safe = (value ?? string.Empty).Replace("'", "''", StringComparison.Ordinal);
        return $"'{safe}'";
    }

    public static string GeneratePowerShellScript(IReadOnlyList<JournalEntry> entries, DateTimeOffset generatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var sb = new StringBuilder();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"# Ambysto Tune restore script, written {generatedAtUtc.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}."));
        sb.AppendLine("# Run it in PowerShell (pwsh -ExecutionPolicy Bypass -File restore.ps1) to put back every setting Tune changed, newest change first.");
        sb.AppendLine("# A preference is restored only if it still holds the value Tune wrote; arrays, startup items, and values Tune removed are restored unconditionally.");
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine();

        List<JournalEntry> activeNewestFirst = entries
            .Select((entry, index) => (entry, index))
            .Where(x => x.entry.Status is JournalEntryStatus.Applied or JournalEntryStatus.Capturing)
            .OrderByDescending(x => x.entry.AppliedAt)
            .ThenByDescending(x => x.index)
            .Select(x => x.entry)
            .ToList();

        if (activeNewestFirst.Count == 0)
        {
            sb.AppendLine("Write-Output 'Nothing to restore: Tune has no active change on record.'");
            return sb.ToString();
        }

        foreach (JournalEntry entry in activeNewestFirst)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"# {entry.TweakId} (applied {entry.AppliedAt.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ})"));

            if (entry.Kind == JournalEntryKind.StartupItem && entry.Startup is not null)
            {
                JournalStartupRecord s = entry.Startup;
                string subKey = s.Scope.Contains("Folder", StringComparison.OrdinalIgnoreCase)
                    ? @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"
                    : @"HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                string quotedPath = QuotePowerShellSingle(subKey);
                string quotedName = QuotePowerShellSingle(s.Name);

                if (s.OriginalOverride == StartupOverrideState.Absent && (s.OriginalApprovedBytes is null || s.OriginalApprovedBytes.Length == 0))
                {
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Remove-ItemProperty -LiteralPath {quotedPath} -Name {quotedName} -ErrorAction SilentlyContinue"));
                }
                else
                {
                    byte[] bytes = s.OriginalApprovedBytes is { Length: > 0 }
                        ? s.OriginalApprovedBytes
                        : new byte[] { s.OriginalOverride == StartupOverrideState.Disabled ? (byte)0x03 : (byte)0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
                    string byteArrayLiteral = "@(" + string.Join(",", bytes.Select(b => string.Create(CultureInfo.InvariantCulture, $"[byte]0x{b:X2}"))) + ")";
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"if (-not (Test-Path -LiteralPath {quotedPath})) {{ New-Item -Path {quotedPath} -Force | Out-Null }}"));
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Set-ItemProperty -LiteralPath {quotedPath} -Name {quotedName} -Value ([byte[]]{byteArrayLiteral}) -Type Binary"));
                }

                continue;
            }

            foreach (JournalWriteRecord write in entry.Writes)
            {
                string regPath = @"HKCU:\" + TweakCatalog.NormalizeDomain(write.Domain);
                string quotedPath = QuotePowerShellSingle(regPath);
                string quotedKey = QuotePowerShellSingle(write.Key);
                string restoreCmd = BuildRestoreCommand(quotedPath, quotedKey, write.Original);

                if (write.Written.Absent || write.Written.Value is null || write.Written.Value.Type == TweakValueType.StringArray)
                {
                    sb.AppendLine(restoreCmd);
                }
                else
                {
                    string expectedLiteral = FormatPowerShellLiteral(write.Written.Value);
                    sb.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"$cur = (Get-ItemProperty -LiteralPath {quotedPath} -Name {quotedKey} -ErrorAction SilentlyContinue).{quotedKey}; if ($cur -eq {expectedLiteral}) {{ {restoreCmd} }} else {{ Write-Output ('skip ' + {quotedPath} + ' ' + {quotedKey}) }}"));
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine("Write-Output 'Done. Restart File Explorer, or sign out and back in, for every change to take effect.'");
        return sb.ToString();
    }

    private static string BuildRestoreCommand(string quotedPath, string quotedKey, JournalValueRecord original)
    {
        if (original.Absent || original.Value is null)
        {
            return $"Remove-ItemProperty -LiteralPath {quotedPath} -Name {quotedKey} -ErrorAction SilentlyContinue";
        }

        string valueLiteral = FormatPowerShellLiteral(original.Value);
        string propType = original.Value.Type switch
        {
            TweakValueType.Bool or TweakValueType.Int => "DWord",
            TweakValueType.StringArray => "MultiString",
            _ => "String"
        };

        return $"if (-not (Test-Path -LiteralPath {quotedPath})) {{ New-Item -Path {quotedPath} -Force | Out-Null }}; Set-ItemProperty -LiteralPath {quotedPath} -Name {quotedKey} -Value {valueLiteral} -Type {propType}";
    }

    private static string FormatPowerShellLiteral(TypedTweakValue val)
    {
        return val.Type switch
        {
            TweakValueType.Bool => val.BoolValue == true ? "1" : "0",
            TweakValueType.Int => (val.IntValue ?? 0).ToString(CultureInfo.InvariantCulture),
            TweakValueType.Double => QuotePowerShellSingle((val.DoubleValue ?? 0.0).ToString("0.0############", CultureInfo.InvariantCulture)),
            TweakValueType.String => QuotePowerShellSingle(val.StringValue ?? string.Empty),
            TweakValueType.StringArray => "@(" + string.Join(", ", (val.StringArrayValue ?? Array.Empty<string>()).Select(QuotePowerShellSingle)) + ")",
            _ => "''"
        };
    }
}

public sealed class JournalStore
{
    public const int CurrentFormat = 1;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private static readonly JsonSerializerOptions s_prettyJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly Func<DateTimeOffset> _clock;
    private readonly List<JournalEntry> _entries = new();

    public JournalStore(string storageDirectory, Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        StorageDirectory = storageDirectory;
        JournalJsonlPath = Path.Combine(storageDirectory, "journal.jsonl");
        JournalJsonPath = Path.Combine(storageDirectory, "journal.json");
        RestoreScriptPath = Path.Combine(storageDirectory, "restore.ps1");
        HistoryDirectory = Path.Combine(storageDirectory, "history");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        LoadFromDisk();
    }

    public string StorageDirectory { get; }
    public string JournalJsonlPath { get; }
    public string JournalJsonPath { get; }
    public string RestoreScriptPath { get; }
    public string HistoryDirectory { get; }
    public bool IsRefusedNewerFormat { get; private set; }
    public string? RefusalMessage { get; private set; }

    public IReadOnlyList<JournalEntry> GetAllEntries() => _entries.ToList();

    public IReadOnlyList<JournalEntry> GetInterruptedEntries() =>
        _entries.Where(e => e.Status == JournalEntryStatus.Capturing).ToList();

    public JournalEntry? FindEntryById(string entryId) =>
        _entries.LastOrDefault(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));

    public IReadOnlyList<JournalEntry> GetActiveEntriesNewestFirst()
    {
        return _entries
            .Select((entry, index) => (entry, index))
            .Where(x => x.entry.Status == JournalEntryStatus.Applied)
            .OrderByDescending(x => x.entry.AppliedAt)
            .ThenByDescending(x => x.index)
            .Select(x => x.entry)
            .ToList();
    }

    public JournalEntry? FindActiveEntryForTweak(string tweakId)
    {
        return _entries
            .LastOrDefault(e =>
                string.Equals(e.TweakId, tweakId, StringComparison.Ordinal) &&
                e.Status == JournalEntryStatus.Applied);
    }

    public bool TryWriteCapturing(JournalEntry capturingEntry, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(capturingEntry);

        if (IsRefusedNewerFormat)
        {
            errorMessage = RefusalMessage ?? "Journal was written by a newer Tune; update Tune before changing anything.";
            return false;
        }

        JournalEntry normalized = capturingEntry with { Status = JournalEntryStatus.Capturing };
        int existingIndex = _entries.FindIndex(e => string.Equals(e.Id, normalized.Id, StringComparison.Ordinal));
        if (existingIndex >= 0)
        {
            _entries[existingIndex] = normalized;
        }
        else
        {
            _entries.Add(normalized);
        }

        if (!PersistJournalFiles(out errorMessage))
        {
            return false;
        }

        AppendHistoryBestEffort(normalized.AppliedAt, JournalEntryStatus.Capturing, normalized);
        return true;
    }

    public bool TryUpdateEntryStatus(
        string entryId,
        JournalEntryStatus newStatus,
        DateTimeOffset timestampUtc,
        string? failureReason = null,
        IReadOnlyList<JournalWriteRecord>? updatedWrites = null)
    {
        if (IsRefusedNewerFormat)
        {
            return false;
        }

        int idx = _entries.FindIndex(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        JournalEntry current = _entries[idx];
        JournalEntry updated = current with
        {
            Status = newStatus,
            Failure = failureReason ?? current.Failure,
            RestoredAt = newStatus == JournalEntryStatus.Restored ? timestampUtc : current.RestoredAt,
            Writes = updatedWrites ?? current.Writes
        };

        _entries[idx] = updated;
        if (!PersistJournalFiles(out _))
        {
            return false;
        }

        AppendHistoryBestEffort(timestampUtc, newStatus, updated);
        return true;
    }

    public IReadOnlyList<HistoryEventRecord> ReadHistory(bool proUnlimitedWindow, DateTimeOffset nowUtc)
    {
        if (!Directory.Exists(HistoryDirectory))
        {
            return Array.Empty<HistoryEventRecord>();
        }

        DateTimeOffset cutoff = nowUtc.AddDays(-7);
        var events = new List<HistoryEventRecord>();

        foreach (string filePath in Directory.EnumerateFiles(HistoryDirectory, "*.jsonl").OrderBy(p => p, StringComparer.Ordinal))
        {
            try
            {
                foreach (string line in File.ReadLines(filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    HistoryEventRecord? record = JsonSerializer.Deserialize<HistoryEventRecord>(line, s_jsonOptions);
                    if (record is null)
                    {
                        continue;
                    }

                    if (!proUnlimitedWindow && record.At < cutoff)
                    {
                        continue;
                    }

                    events.Add(record);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // Best-effort history reader ignores malformed lines.
            }
        }

        return events
            .OrderByDescending(e => e.At)
            .ToList();
    }

    private void LoadFromDisk()
    {
        _entries.Clear();
        IsRefusedNewerFormat = false;
        RefusalMessage = null;

        if (File.Exists(JournalJsonPath))
        {
            if (TryLoadJsonFile(JournalJsonPath, out List<JournalEntry>? loadedFromJson, out bool newerFormat))
            {
                if (newerFormat)
                {
                    IsRefusedNewerFormat = true;
                    RefusalMessage = "Journal was written by a newer Tune; update Tune before changing anything.";
                    return;
                }

                if (loadedFromJson is not null)
                {
                    _entries.AddRange(loadedFromJson);
                    return;
                }
            }
        }

        if (File.Exists(JournalJsonlPath))
        {
            if (TryLoadJsonlFile(JournalJsonlPath, out List<JournalEntry>? loadedFromJsonl, out bool newerFormat))
            {
                if (newerFormat)
                {
                    IsRefusedNewerFormat = true;
                    RefusalMessage = "Journal was written by a newer Tune; update Tune before changing anything.";
                    return;
                }

                if (loadedFromJsonl is not null)
                {
                    _entries.AddRange(loadedFromJsonl);
                }
            }
        }
    }

    private static bool TryLoadJsonFile(string path, out List<JournalEntry>? entries, out bool newerFormat)
    {
        entries = null;
        newerFormat = false;
        try
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                entries = new List<JournalEntry>();
                return true;
            }

            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("format", out JsonElement fmtEl) &&
                fmtEl.TryGetInt32(out int fmt))
            {
                if (fmt > CurrentFormat)
                {
                    newerFormat = true;
                    return true;
                }
            }

            JournalDocument? parsed = JsonSerializer.Deserialize<JournalDocument>(text, s_jsonOptions);
            if (parsed is not null)
            {
                if (parsed.Format > CurrentFormat)
                {
                    newerFormat = true;
                    return true;
                }

                entries = parsed.Entries?.ToList() ?? new List<JournalEntry>();
                return true;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false;
        }
    }

    private static bool TryLoadJsonlFile(string path, out List<JournalEntry>? entries, out bool newerFormat)
    {
        entries = new List<JournalEntry>();
        newerFormat = false;
        try
        {
            foreach (string rawLine in File.ReadLines(path, Encoding.UTF8))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                using JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("format", out JsonElement fmtEl) &&
                        fmtEl.TryGetInt32(out int fmt) &&
                        fmt > CurrentFormat)
                    {
                        newerFormat = true;
                        entries = null;
                        return true;
                    }

                    if (doc.RootElement.TryGetProperty("entries", out _))
                    {
                        JournalDocument? fullDoc = JsonSerializer.Deserialize<JournalDocument>(line, s_jsonOptions);
                        if (fullDoc?.Entries is not null)
                        {
                            entries.AddRange(fullDoc.Entries);
                        }

                        continue;
                    }

                    if (doc.RootElement.TryGetProperty("id", out _))
                    {
                        JournalEntry? entry = JsonSerializer.Deserialize<JournalEntry>(line, s_jsonOptions);
                        if (entry is not null)
                        {
                            entries.Add(entry);
                        }
                    }
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return false;
        }
    }

    private bool PersistJournalFiles(out string? errorMessage)
    {
        var jsonlBuilder = new StringBuilder();
        jsonlBuilder.AppendLine("{\"format\":1}");
        foreach (JournalEntry entry in _entries)
        {
            jsonlBuilder.AppendLine(JsonSerializer.Serialize(entry, s_jsonOptions));
        }

        byte[] jsonlBytes = Encoding.UTF8.GetBytes(jsonlBuilder.ToString());
        if (!AtomicFileWriter.TryWriteAtomically(JournalJsonlPath, jsonlBytes, out errorMessage))
        {
            return false;
        }

        var doc = new JournalDocument(CurrentFormat, _entries);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(doc, s_prettyJsonOptions));
        if (!AtomicFileWriter.TryWriteAtomically(JournalJsonPath, jsonBytes, out errorMessage))
        {
            return false;
        }

        string scriptText = RestoreScriptGenerator.GeneratePowerShellScript(_entries, _clock());
        byte[] scriptBytes = Encoding.UTF8.GetBytes(scriptText);
        return AtomicFileWriter.TryWriteAtomically(RestoreScriptPath, scriptBytes, out errorMessage);
    }

    private void AppendHistoryBestEffort(DateTimeOffset timestampUtc, JournalEntryStatus statusEvent, JournalEntry entry)
    {
        try
        {
            Directory.CreateDirectory(HistoryDirectory);
            string dayFile = Path.Combine(
                HistoryDirectory,
                $"{timestampUtc.ToUniversalTime():yyyy-MM-dd}.jsonl");

            var record = new HistoryEventRecord(timestampUtc.ToUniversalTime(), statusEvent, entry);
            string line = JsonSerializer.Serialize(record, s_jsonOptions) + "\n";
            byte[] lineBytes = Encoding.UTF8.GetBytes(line);

            using var fs = new FileStream(dayFile, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(lineBytes, 0, lineBytes.Length);
            fs.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // History append is best-effort per 02-journal.md; journal.jsonl / journal.json is the truth.
        }
    }
}
