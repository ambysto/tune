using System;
using System.Threading.Tasks;
using Windows.System;

namespace Ambysto.Tune.App;

/// <summary>The ONLY file in <c>windows/src</c> allowed to call <c>Windows.System.Launcher</c>.</summary>
internal static class SystemLauncher
{
    internal static bool SuppressExternalLaunch { get; set; }
    internal static string? LastLaunchTarget { get; private set; }

    internal static Task<bool> OpenSettingsUriAsync(string uriText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uriText);
        if (!uriText.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        LastLaunchTarget = uriText;
        if (SuppressExternalLaunch)
        {
            return Task.FromResult(true);
        }

        return Launcher.LaunchUriAsync(new Uri(uriText)).AsTask();
    }

    internal static Task<bool> OpenWebPageAsync(Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!string.Equals(page.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        LastLaunchTarget = page.ToString();
        if (SuppressExternalLaunch)
        {
            return Task.FromResult(true);
        }

        return Launcher.LaunchUriAsync(page).AsTask();
    }

    internal static Task<bool> OpenFolderAsync(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        LastLaunchTarget = folderPath;
        if (SuppressExternalLaunch)
        {
            return Task.FromResult(true);
        }

        return Launcher.LaunchFolderPathAsync(folderPath).AsTask();
    }
}
