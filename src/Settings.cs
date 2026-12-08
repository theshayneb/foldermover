using System.Text.Json;
using System.Text.Json.Serialization;

namespace FolderMover;

public enum ConflictAction
{
    KeepBoth,
    Overwrite,
    Skip,
}

public sealed class Rule
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = "";
    public string WatchFolder { get; set; } = "";
    public List<string> Extensions { get; set; } = new();
    public string Destination { get; set; } = "";
    public bool IncludeSubfolders { get; set; }
    public ConflictAction IfExists { get; set; } = ConflictAction.KeepBoth;

    [JsonIgnore]
    public string DisplayName =>
        Name.Trim().Length > 0 ? Name.Trim() : string.Join(", ", Extensions.Take(3)) + (Extensions.Count > 3 ? "…" : "") + " files";

    [JsonIgnore]
    public string ExtensionsText => string.Join(", ", Extensions.Select(e => "." + e));

    public Rule Clone()
    {
        var copy = (Rule)MemberwiseClone();
        copy.Extensions = new List<string>(Extensions);
        return copy;
    }

    // EndsWith rather than Path.GetExtension so multi-part types like "tar.gz" work.
    public bool Matches(string path)
    {
        string name = Path.GetFileName(path);
        return Extensions.Any(ext => name.Length > ext.Length + 1
            && name.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase));
    }

    // Accepts "pdf, .docx; *.JPG  png" and returns ["pdf", "docx", "jpg", "png"].
    public static List<string> ParseExtensions(string text) =>
        text.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.TrimStart('*').Trim('.').ToLowerInvariant())
            .Where(e => e.Length > 0)
            .Distinct()
            .ToList();
}

public sealed class AppSettings
{
    public List<Rule> Rules { get; set; } = new();
    public int SweepIntervalSeconds { get; set; } = 10;
    public bool MinimizeToTray { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    public bool Paused { get; set; }

    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FolderMover");

    public static string SettingsPath => Path.Combine(DataFolder, "settings.json");
    public static string LogPath => Path.Combine(DataFolder, "activity.log");

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load(out bool firstRun, out string? warning)
    {
        firstRun = !File.Exists(SettingsPath);
        warning = null;
        if (firstRun)
            return new AppSettings();

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new AppSettings();
            settings.Rules.RemoveAll(r => r is null);
            settings.SweepIntervalSeconds = Math.Clamp(settings.SweepIntervalSeconds, 2, 3600);
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            string backup = SettingsPath + ".bad";
            try { File.Copy(SettingsPath, backup, true); } catch (IOException) { }
            warning = $"Your settings file could not be read ({ex.Message}).\n\nIt was copied to:\n{backup}\n\nFolderMover started with empty settings.";
            return new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(DataFolder);
        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(temp, SettingsPath, true);
    }
}
