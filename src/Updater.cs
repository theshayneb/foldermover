using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FolderMover;

/// <summary>
/// Updates from GitHub Releases, in the app: checks for a newer release a little after start (and from the tray
/// menu), and replaces this .exe with the new one. A running .exe can be renamed, so: download the new one to the
/// temp folder, rename X.exe to "X.exe.old", put the new one in as X.exe, start it with --updated (it waits for
/// this one to close), exit. The .old file is deleted at the next start.
/// When X.exe's folder needs admin rights (Program Files), the rename and copy are done by the downloaded .exe
/// itself, started with --install-update and Windows' "run as administrator" prompt.
/// </summary>
internal static class Updater
{
    private const string Repo = "theshayneb/foldermover";

    internal sealed record Release(Version Version, string Url);

    private static string ExePath => Environment.ProcessPath!;

    internal static Version Current => Normal(typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0));

    private const string AssetName = "FolderMover.exe";

    /// <summary>The newest release if it's newer than this copy, else null. Throws when GitHub can't be reached.</summary>
    internal static async Task<Release?> CheckAsync()
    {
        using var http = Client();
        string json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        return Parse(json, AssetName, Current);
    }

    internal static Release? Parse(string json, string assetName, Version current)
    {
        var tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9]+(?:\\.[0-9]+){1,3})\"");
        var url = Regex.Match(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]*/" + Regex.Escape(assetName) + ")\"");
        if (!tag.Success || !url.Success || !Version.TryParse(tag.Groups[1].Value, out var version)) return null;
        return Normal(version) > Normal(current) ? new Release(Normal(version), url.Groups[1].Value) : null;
    }

    private static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>Downloads the release and puts it in this .exe's place, then starts it. The caller exits next.</summary>
    internal static async Task InstallAsync(Release release)
    {
        string exe = ExePath;
        string fresh = Path.Combine(Path.GetTempPath(), $"FolderMover-{release.Version.ToString(3)}.exe");
        using (var http = Client())
        {
            byte[] bytes = await http.GetByteArrayAsync(release.Url);
            if (bytes.Length < 10_000 || bytes[0] != 'M' || bytes[1] != 'Z') throw new IOException("The download isn't a program.");
            await File.WriteAllBytesAsync(fresh, bytes);
        }

        try
        {
            Swap(fresh, exe);
        }
        catch (UnauthorizedAccessException)
        {
            await SwapAsAdminAsync(fresh, exe);
        }
        finally
        {
            try { File.Delete(fresh); } catch { }
        }
        Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false });
    }

    /// <summary>Puts <paramref name="fresh"/> in place of the running <paramref name="exe"/>, which is kept as .old.</summary>
    internal static void Swap(string fresh, string exe)
    {
        string old = exe + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Copy(fresh, exe); }
        catch { File.Move(old, exe); throw; } // put this one back
    }

    // Program Files and other protected folders: let the new .exe do the swap with admin rights.
    static async Task SwapAsAdminAsync(string fresh, string exe)
    {
        string errorFile = fresh + ".error";
        try { File.Delete(errorFile); } catch { }
        Process? helper;
        try
        {
            helper = Process.Start(new ProcessStartInfo(fresh)
            {
                UseShellExecute = true,
                Verb = "runas",
                ArgumentList = { InstallArg, exe, errorFile },
            });
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED
        {
            throw new IOException($"FolderMover is in {Path.GetDirectoryName(exe)}, which needs administrator permission to update. "
                + "Choose Yes on the Windows prompt next time, or move FolderMover.exe to a folder of your own.");
        }
        if (helper is null)
            throw new IOException("Windows didn't start the updater.");
        using (helper)
        {
            await helper.WaitForExitAsync();
            if (helper.ExitCode != 0)
            {
                string reason = File.Exists(errorFile) ? File.ReadAllText(errorFile) : $"error {helper.ExitCode}";
                try { File.Delete(errorFile); } catch { }
                throw new IOException(reason);
            }
        }
    }

    internal const string InstallArg = "--install-update";

    /// <summary>
    /// Runs in the new .exe, with admin rights, when started with --install-update "target.exe" "error file".
    /// Returns the process exit code: 0 when the new version is in place.
    /// </summary>
    internal static int RunInstallHelper(string[] args)
    {
        string errorFile = args.Length > 2 ? args[2] : "";
        try
        {
            if (args.Length < 2 || !Path.IsPathFullyQualified(args[1]) || !args[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("No program to update was given.");
            Swap(ExePath, args[1]);
            return 0;
        }
        catch (Exception ex)
        {
            try { if (errorFile.Length > 0) File.WriteAllText(errorFile, ex.Message); } catch { }
            return 1;
        }
    }

    /// <summary>At start: the copy an update replaced is no longer running, so it can go.</summary>
    internal static void CleanUp()
    {
        try { File.Delete(ExePath + ".old"); } catch { }
        try { File.Delete(ExePath + ".new"); } catch { } // left by 1.1.0–1.2.0
    }

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("app-updater/1.0");
        return http;
    }
}
