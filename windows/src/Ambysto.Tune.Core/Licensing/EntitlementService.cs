using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.Kit.Licensing;
using Ambysto.Tune.Core.Journal;

namespace Ambysto.Tune.Core.Licensing;

public sealed record LicenseFacts(string Licensee, IReadOnlySet<string> ProductIds);

public sealed record LicenseCheckResult(LicenseFacts? License, string? RefusalReason);

public interface ILicenseCheck
{
    LicenseCheckResult Verify(string keyText);
}

public sealed class TuneLicenseConfig : ILicenseCheck
{
    public const string ProductId = "tune";

    private static readonly LicenseVerifier Verifier = new();

    public static TuneLicenseConfig Instance { get; } = new();

    public LicenseCheckResult Verify(string keyText)
    {
        ArgumentNullException.ThrowIfNull(keyText);
        var result = Verifier.Verify(keyText);
        if (result.License is { } license)
        {
            var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var product in license.Products)
            {
                products.Add(ProductInfo.Id(product));
            }

            return new LicenseCheckResult(new LicenseFacts(license.Licensee, products), null);
        }

        string reasonText = result.Reason is { } reason
            ? LicenseReasonInfo.Message(reason)
            : "License key could not be verified.";
        return new LicenseCheckResult(null, reasonText);
    }
}

public sealed record EntitlementSnapshot(
    bool IsPro,
    string? RegisteredTo,
    string? StatusMessage,
    Uri? PurchaseUrl,
    bool ShowPurchaseUi);

public sealed class EntitlementService
{
    public const string ProductId = "tune";

    private readonly string _keyFilePath;
    private readonly ILicenseCheck _licenseCheck;
    private readonly bool _devProOverride;
    private readonly Uri? _purchaseUrl;

    public EntitlementService(
        string storageDirectory,
        ILicenseCheck? licenseCheck = null,
        bool devProOverride = false,
        Uri? purchaseUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        Directory.CreateDirectory(storageDirectory);
        _keyFilePath = Path.Combine(storageDirectory, "license.key");
        _licenseCheck = licenseCheck ?? TuneLicenseConfig.Instance;
        _devProOverride = devProOverride;
        _purchaseUrl = purchaseUrl;
        Current = LoadInitialSnapshot();
    }

    public EntitlementSnapshot Current { get; private set; }

    public EntitlementSnapshot ActivateKey(string rawKeyText)
    {
        if (string.IsNullOrWhiteSpace(rawKeyText))
        {
            Current = BuildFreeSnapshot("Please paste a valid Ambysto license key.");
            return Current;
        }

        string trimmed = rawKeyText.Trim();
        LicenseCheckResult check = _licenseCheck.Verify(trimmed);
        if (check.License is null)
        {
            Current = BuildFreeSnapshot(check.RefusalReason ?? "Invalid license key.");
            return Current;
        }

        if (!check.License.ProductIds.Contains(ProductId))
        {
            Current = BuildFreeSnapshot("This license key does not cover Ambysto Tune.");
            return Current;
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(trimmed);
        if (!AtomicFileWriter.TryWriteAtomically(_keyFilePath, utf8, out string? writeErr))
        {
            Current = BuildFreeSnapshot(writeErr ?? "Could not save license key to disk.");
            return Current;
        }

        Current = new EntitlementSnapshot(
            IsPro: true,
            RegisteredTo: check.License.Licensee,
            StatusMessage: $"Pro unlocked — registered to {check.License.Licensee}.",
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: _purchaseUrl is not null);
        return Current;
    }

    public void DeactivateKey()
    {
        // Truncate license.key atomically rather than deleting files.
        _ = AtomicFileWriter.TryWriteAtomically(_keyFilePath, Array.Empty<byte>(), out _);
        Current = _devProOverride
            ? new EntitlementSnapshot(true, "Development Override", "Pro unlocked via development override.", _purchaseUrl, _purchaseUrl is not null)
            : BuildFreeSnapshot("License key removed from this PC.");
    }

    private EntitlementSnapshot LoadInitialSnapshot()
    {
        if (_devProOverride)
        {
            return new EntitlementSnapshot(
                IsPro: true,
                RegisteredTo: "Development Override",
                StatusMessage: "Pro unlocked via development override.",
                PurchaseUrl: _purchaseUrl,
                ShowPurchaseUi: _purchaseUrl is not null);
        }

        if (!File.Exists(_keyFilePath))
        {
            return BuildFreeSnapshot(null);
        }

        try
        {
            string storedKey = File.ReadAllText(_keyFilePath, Encoding.UTF8).Trim();
            if (string.IsNullOrWhiteSpace(storedKey))
            {
                return BuildFreeSnapshot(null);
            }

            LicenseCheckResult check = _licenseCheck.Verify(storedKey);
            if (check.License is not null && check.License.ProductIds.Contains(ProductId))
            {
                return new EntitlementSnapshot(
                    IsPro: true,
                    RegisteredTo: check.License.Licensee,
                    StatusMessage: $"Pro unlocked — registered to {check.License.Licensee}.",
                    PurchaseUrl: _purchaseUrl,
                    ShowPurchaseUi: _purchaseUrl is not null);
            }

            return BuildFreeSnapshot(check.RefusalReason ?? "Stored license key is not valid for Ambysto Tune.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BuildFreeSnapshot(null);
        }
    }

    private EntitlementSnapshot BuildFreeSnapshot(string? message) =>
        new(
            IsPro: false,
            RegisteredTo: null,
            StatusMessage: message,
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: _purchaseUrl is not null);
}

public enum UpdateState
{
    Current,
    Available,
    Failed
}

public sealed record UpdateResult(
    UpdateState State,
    Version? Version,
    Uri? DownloadPage);

public sealed class UpdateChecker : IDisposable
{
    public static Uri FeedUri { get; } = new("https://tune.ambysto.com/windows/latest.json");
    public const int MaxManifestBytes = 16384;
    public static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;

    public UpdateChecker()
        : this(new SocketsHttpHandler())
    {
    }

    public UpdateChecker(HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _httpClient = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaxManifestBytes
        };
    }

    public async Task<UpdateResult> CheckAsync(Version installedVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);

        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(
                FeedUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaxManifestBytes)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[MaxManifestBytes + 1];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                totalRead += read;
            }

            if (totalRead == 0 || totalRead > MaxManifestBytes)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            using JsonDocument doc = JsonDocument.Parse(buffer.AsMemory(0, totalRead));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            if (!root.TryGetProperty("version", out JsonElement verEl) ||
                verEl.ValueKind != JsonValueKind.String ||
                !Version.TryParse(verEl.GetString(), out Version? remoteVersion))
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            if (!root.TryGetProperty("url", out JsonElement urlEl) ||
                urlEl.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(urlEl.GetString(), UriKind.Absolute, out Uri? downloadUri) ||
                !string.Equals(downloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return new UpdateResult(UpdateState.Failed, null, null);
            }

            if (remoteVersion > installedVersion)
            {
                return new UpdateResult(UpdateState.Available, remoteVersion, downloadUri);
            }

            return new UpdateResult(UpdateState.Current, remoteVersion, downloadUri);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            return new UpdateResult(UpdateState.Failed, null, null);
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
