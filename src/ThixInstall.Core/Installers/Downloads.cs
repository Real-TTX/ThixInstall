using System.Net.Sockets;
using ThixInstall.Core.Infrastructure;
using ThixInstall.Shared;

namespace ThixInstall.Core.Installers;

/// <summary>Downloads the installer of a plan from the cloud's cache into the agent's download folder.</summary>
internal static class Downloads
{
    /// <summary>Returns the local file; the caller deletes it with <see cref="Remove"/> after the installation.</summary>
    public static async Task<string> FetchAsync(InstallPlan plan, JobContext context)
    {
        if (plan.DownloadUrl is null)
        {
            throw new InvalidOperationException("The plan has no download.");
        }

        if (context.CloudUrl is null && !Uri.IsWellFormedUriString(plan.DownloadUrl, UriKind.Absolute))
        {
            throw new Models.BusinessException(T("Keine Cloud verbunden – der Installer kann nicht geladen werden.", "No Cloud connected – the installer cannot be downloaded."));
        }

        var name = SafeFileName(plan.FileName ?? Path.GetFileName(plan.DownloadUrl.Split('?')[0]), plan.InstallerKind);
        var folder = Path.Combine(AppPaths.DownloadDirectory, Guid.NewGuid().ToString("N")[..12]);
        var target = Path.Combine(folder, name);
        context.Report(T("Lade herunter …", "Downloading …"), 0);
        context.Step(plan.Size is { } size
            ? F("Lade {0} aus der Cloud ({1:0.0} MB)", "Downloading {0} from the Cloud ({1:0.0} MB)", name, size / 1024.0 / 1024.0)
            : F("Lade {0} aus der Cloud", "Downloading {0} from the Cloud", name));
        using var client = CloudClient.Create(context.CloudUrl ?? plan.DownloadUrl, context.Token);
        try
        {
            await client.DownloadAsync(plan.DownloadUrl, target, plan.Sha256, new DownloadProgress(context), context.Cancellation, mayBeNewer: context.CloudUrl is not null && plan.Method == InstallMethod.ThixApp);
        }
        catch (Exception exception) when (exception is HttpRequestException or HttpIOException or IOException { InnerException: SocketException })
        {
            // the person reads a sentence, the output of the job keeps what .NET says
            context.Step(exception.Message);
            throw new Models.BusinessException(exception is HttpRequestException
                ? T("Der Download-Server antwortet nicht.", "The download server does not answer.")
                : T("Der Download ist abgebrochen.", "The download was interrupted."));
        }

        context.Step(string.IsNullOrWhiteSpace(plan.Sha256) ? T("Heruntergeladen (keine Prüfsumme bekannt)", "Downloaded (no checksum known)") : T("Heruntergeladen, Prüfsumme stimmt", "Downloaded, checksum matches"));
        return target;
    }

    /// <summary>
    /// Reports at once and in order. Progress&lt;T&gt; would report on other threads: a late "Lade herunter …" after
    /// "Installiere …" stays on the screen for the whole installation.
    /// </summary>
    private sealed class DownloadProgress(JobContext context) : IProgress<double>
    {
        public void Report(double fraction) => context.Report(T("Lade herunter …", "Downloading …"), fraction);
    }

    public static void Remove(string? file)
    {
        if (file is null)
        {
            return;
        }

        try
        {
            var folder = Path.GetDirectoryName(file);
            if (folder is not null && Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Could not remove the download {file}: {exception.Message}");
        }
    }

    /// <summary>A file name without paths or odd characters, with the extension its kind needs.</summary>
    internal static string SafeFileName(string? name, InstallerKind? kind)
    {
        var clean = new string((name ?? "").Where(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_').ToArray()).Trim('.');
        if (clean.Length == 0)
        {
            clean = "installer";
        }

        var extension = kind switch
        {
            InstallerKind.Msi => ".msi",
            InstallerKind.Msix => clean.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) || clean.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) || clean.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase) ? "" : ".msix",
            InstallerKind.Exe => ".exe",
            InstallerKind.Dmg => ".dmg",
            InstallerKind.Pkg => ".pkg",
            InstallerKind.Zip => ".zip",
            _ => "",
        };
        return extension.Length > 0 && !clean.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? clean + extension : clean;
    }
}
