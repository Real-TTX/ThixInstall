using ThixInstall.Core.Platform;
using ThixInstall.Shared;

namespace ThixInstall.Core.Installers;

/// <summary>
/// What installing a Thix app (<see cref="InstallMethod.ThixApp"/>) needs besides the download: the arguments come from
/// <see cref="ThixAppSetup"/> (Windows: the setup with "--quiet" and the options; macOS, and Windows after an .msi: the app's own program with
/// "--configure"), and exit code 2 means the app refused the options and installed (or changed) nothing.
/// </summary>
internal static class ThixAppInstall
{
    /// <summary>The message of a refused setup: what the app wrote last (its reason, on stderr).</summary>
    public static string RefusedMessage(PackageDto package, string? output)
    {
        var message = (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return string.IsNullOrEmpty(message)
            ? F("Das Setup von {0} hat die Installationsoptionen abgelehnt und nichts geändert.", "The setup of {0} refused the installation options and changed nothing.", package.Name)
            : F("Das Setup von {0} hat die Installationsoptionen abgelehnt und nichts geändert: {1}", "The setup of {0} refused the installation options and changed nothing: {1}", package.Name, message);
    }

    /// <summary>Runs the installed program once with its install options ("--configure …"); <paramref name="label"/> is how the output names it.</summary>
    public static async Task<JobOutcome> ConfigureAsync(PackageDto package, string program, string label, IReadOnlyList<string> arguments, JobContext context)
    {
        var result = await RunConfigureAsync(package, program, label, arguments, context);
        if (result.Cancelled)
        {
            return new JobOutcome(false, null, context.Combine(result.Output), T("Abgebrochen.", "Canceled."), Cancelled: true);
        }

        if (result.ExitCode == ThixAppSetup.RefusedExitCode)
        {
            return JobOutcome.Fail(context, RefusedMessage(package, result.Output), result.Output, result.ExitCode);
        }

        return result.Succeeded()
            ? new JobOutcome(true, 0, context.Combine(result.Output))
            : JobOutcome.Fail(context, F("Die Installationsoptionen konnten nicht angewandt werden (Code {0}).", "The installation options could not be applied (code {0}).", result.ExitCode?.ToString() ?? "–"), result.Output, result.ExitCode);
    }

    public static Task<ProcessResult> RunConfigureAsync(PackageDto package, string program, string label, IReadOnlyList<string> arguments, JobContext context)
    {
        context.Step($"{label} {string.Join(' ', arguments)}");
        context.Report(F("Richte {0} ein …", "Setting up {0} …", package.Name));
        return ProcessRunner.RunAsync(program, arguments, TimeSpan.FromMinutes(2), context.Cancellation);
    }

    /// <summary>
    /// The program an .msi of a Thix app installed: every one goes per user to %LocalAppData%\Programs\&lt;App&gt;\&lt;App&gt;.exe.
    /// <paramref name="names"/>: the name in "Installierte Apps", then the one of the catalog (an administrator may have changed it). Null = not there.
    /// </summary>
    public static string? WindowsProgram(string programs, params string?[] names) => names
        .Where(name => !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim('.').Length > 0)
        .Select(name => Path.Combine(programs, name!, name + ".exe"))
        .FirstOrDefault(File.Exists);

    /// <summary>
    /// The program inside a macOS app bundle: Contents/MacOS/&lt;name of the bundle&gt; (every Thix app is built that way), else the only
    /// file there; null when there is none.
    /// </summary>
    public static string? MacExecutable(string bundle)
    {
        var folder = Path.Combine(bundle, "Contents", "MacOS");
        if (!Directory.Exists(folder))
        {
            return null;
        }

        var named = Path.Combine(folder, Path.GetFileNameWithoutExtension(bundle));
        if (File.Exists(named))
        {
            return named;
        }

        var files = Directory.GetFiles(folder);
        return files.Length == 1 ? files[0] : null;
    }
}
