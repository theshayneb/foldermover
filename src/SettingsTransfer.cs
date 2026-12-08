using System.Text.Json;

namespace FolderMover;

/// <summary>
/// The file "Export settings" writes and "Import settings" reads, to set FolderMover up the same way on another PC.
/// Paths inside your user folder are saved as %USERPROFILE%\…, so they land in the right place on a PC
/// where your Windows user name is different.
/// </summary>
public sealed class SettingsExport
{
    public const string AppId = "FolderMover";
    public const int CurrentFormat = 1;
    const string ProfileToken = "%USERPROFILE%";

    public string App { get; set; } = AppId;
    public int Format { get; set; } = CurrentFormat;
    public DateTime Exported { get; set; }
    public List<Rule> Rules { get; set; } = new();
    public int SweepIntervalSeconds { get; set; } = 10;
    public bool MinimizeToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool? StartWithWindows { get; set; }

    public static SettingsExport From(AppSettings settings, bool? startWithWindows, string userProfile) => new()
    {
        Exported = DateTime.Now,
        Rules = settings.Rules.Select(r => WithPaths(r, p => ToPortable(p, userProfile))).ToList(),
        SweepIntervalSeconds = settings.SweepIntervalSeconds,
        MinimizeToTray = settings.MinimizeToTray,
        ShowNotifications = settings.ShowNotifications,
        StartWithWindows = startWithWindows,
    };

    public string ToJson() => JsonSerializer.Serialize(this, AppSettings.JsonOptions);

    /// <summary>Reads an exported file (or a copied settings.json). Throws FormatException with a message fit to show.</summary>
    public static SettingsExport Parse(string json)
    {
        SettingsExport? export;
        try
        {
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Rules", out _))
                    throw new FormatException("This file doesn't contain FolderMover settings.");
            }
            export = JsonSerializer.Deserialize<SettingsExport>(json, AppSettings.JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException("This file isn't a FolderMover settings file (" + ex.Message + ")", ex);
        }

        if (export is null || !string.Equals(export.App, AppId, StringComparison.OrdinalIgnoreCase))
            throw new FormatException("This file doesn't contain FolderMover settings.");
        if (export.Format > CurrentFormat)
            throw new FormatException("This file was made by a newer FolderMover. Update this copy first (tray menu → Check for updates).");

        export.Rules = (export.Rules ?? new())
            .Where(r => r is not null)
            .Select(r =>
            {
                r.Name ??= "";
                r.WatchFolder = (r.WatchFolder ?? "").Trim();
                r.Destination = (r.Destination ?? "").Trim();
                r.Extensions = Rule.ParseExtensions(string.Join(",", r.Extensions ?? new()));
                return r;
            })
            .Where(r => r.WatchFolder.Length > 0 && r.Destination.Length > 0 && r.Extensions.Count > 0)
            .ToList();
        export.SweepIntervalSeconds = Math.Clamp(export.SweepIntervalSeconds, 2, 3600);
        return export;
    }

    /// <summary>
    /// Puts the imported rules into <paramref name="target"/>. Replacing swaps the rules and copies the options;
    /// adding keeps the current rules and options and skips rules that are already there.
    /// </summary>
    public ImportResult ApplyTo(AppSettings target, string userProfile, bool replace)
    {
        var incoming = Rules.Select(r => WithPaths(r, p => FromPortable(p, userProfile))).ToList();
        int skipped = 0;
        if (replace)
        {
            target.Rules = incoming;
            target.SweepIntervalSeconds = SweepIntervalSeconds;
            target.MinimizeToTray = MinimizeToTray;
            target.ShowNotifications = ShowNotifications;
        }
        else
        {
            foreach (var rule in incoming)
            {
                if (target.Rules.Any(existing => SameRule(existing, rule)))
                    skipped++;
                else
                    target.Rules.Add(rule);
            }
        }

        var missing = incoming
            .Select(r => r.WatchFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(folder => !Directory.Exists(folder))
            .ToList();
        return new ImportResult(incoming.Count - skipped, skipped, missing);
    }

    static Rule WithPaths(Rule rule, Func<string, string> map)
    {
        var copy = rule.Clone();
        copy.WatchFolder = map(copy.WatchFolder);
        copy.Destination = map(copy.Destination);
        return copy;
    }

    static bool SameRule(Rule a, Rule b) =>
        SamePath(a.WatchFolder, b.WatchFolder)
        && SamePath(a.Destination, b.Destination)
        && a.IncludeSubfolders == b.IncludeSubfolders
        && a.Extensions.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b.Extensions);

    static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // C:\Users\Ann\Downloads -> %USERPROFILE%\Downloads
    public static string ToPortable(string path, string userProfile)
    {
        string profile = userProfile.TrimEnd('\\', '/');
        if (profile.Length == 0 || !path.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
            return path;
        string rest = path[profile.Length..];
        return rest.Length == 0 || rest[0] is '\\' or '/' ? ProfileToken + rest : path;
    }

    // %USERPROFILE%\Downloads -> C:\Users\Bob\Downloads
    public static string FromPortable(string path, string userProfile) =>
        path.StartsWith(ProfileToken, StringComparison.OrdinalIgnoreCase)
            ? userProfile.TrimEnd('\\', '/') + path[ProfileToken.Length..]
            : path;
}

public sealed record ImportResult(int Added, int SkippedDuplicates, List<string> MissingWatchFolders);
