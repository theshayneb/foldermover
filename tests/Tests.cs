using FolderMover;

int failures = 0;
void Check(bool ok, string name) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }

string root = Path.Combine(Path.GetTempPath(), "fm-test-" + Guid.NewGuid().ToString("N"));
string watch = Path.Combine(root, "in"), dest = Path.Combine(root, "out");
Directory.CreateDirectory(watch);
void Touch(string p, string content = "x") { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, content); }

// ParseExtensions
Check(Rule.ParseExtensions("pdf, .DOCX; *.jpg  png,pdf").SequenceEqual(new[] { "pdf", "docx", "jpg", "png" }), "ParseExtensions normalizes and dedupes");

var rule = new Rule { WatchFolder = watch, Destination = dest, Extensions = new() { "pdf", "tar.gz" } };
Check(rule.Matches("a/b/Report.PDF") && rule.Matches("x.tar.gz") && !rule.Matches("x.gz") && !rule.Matches("pdf") && !rule.Matches("a.pdf.crdownload"), "Matches: case, multi-part, partial downloads");

var engine = new MoverEngine(Path.Combine(root, "activity.log"));
var log = new List<LogEntry>(); engine.Logged += e => { lock (log) log.Add(e); };

// Basic move + filter + dest auto-created
Touch(Path.Combine(watch, "a.pdf")); Touch(Path.Combine(watch, "b.txt")); Touch(Path.Combine(watch, "c.tar.gz"));
Check(engine.SweepRule(rule) == 2, "moves 2 matching files");
Check(File.Exists(Path.Combine(dest, "a.pdf")) && File.Exists(Path.Combine(dest, "c.tar.gz")) && File.Exists(Path.Combine(watch, "b.txt")), "right files moved, others left");

// KeepBoth
Touch(Path.Combine(watch, "a.pdf"), "second");
engine.SweepRule(rule);
Check(File.ReadAllText(Path.Combine(dest, "a (1).pdf")) == "second" && File.ReadAllText(Path.Combine(dest, "a.pdf")) == "x", "keep both adds (1)");

// Skip, logged once
rule.IfExists = ConflictAction.Skip;
Touch(Path.Combine(watch, "a.pdf"), "third");
engine.SweepRule(rule); engine.SweepRule(rule);
Check(File.Exists(Path.Combine(watch, "a.pdf")) && log.Count(e => e.Kind == LogKind.Skipped) == 1, "skip leaves file, logs once");

// Overwrite
rule.IfExists = ConflictAction.Overwrite;
engine.SweepRule(rule);
Check(File.ReadAllText(Path.Combine(dest, "a.pdf")) == "third" && !File.Exists(Path.Combine(watch, "a.pdf")), "overwrite replaces");

// Locked file skipped, then moved once released
var held = new FileStream(Path.Combine(watch, "locked.pdf"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
Check(engine.SweepRule(rule) == 0 && File.Exists(Path.Combine(watch, "locked.pdf")), "file still being written is skipped");
held.Dispose();
Check(engine.SweepRule(rule) == 1, "moved after it's released");

// Subfolders, destination inside watch folder not re-processed
var nested = new Rule { WatchFolder = watch, Destination = Path.Combine(watch, "sorted"), Extensions = new() { "pdf" }, IncludeSubfolders = true };
Touch(Path.Combine(watch, "sub", "deep.pdf"));
Check(engine.SweepRule(nested) == 1 && File.Exists(Path.Combine(watch, "sorted", "deep.pdf")), "subfolder file moved");
Check(engine.SweepRule(nested) == 0, "destination inside watch folder is left alone");
var flat = new Rule { WatchFolder = watch, Destination = dest, Extensions = new() { "pdf" } };
Touch(Path.Combine(watch, "sub", "deep2.pdf"));
Check(engine.SweepRule(flat) == 0, "subfolders ignored when option off");

// Missing watch folder logged once, no throw
var missing = new Rule { WatchFolder = Path.Combine(root, "nope"), Destination = dest, Extensions = new() { "pdf" } };
engine.SweepRule(missing); engine.SweepRule(missing);
Check(log.Count(e => e.Kind == LogKind.Error && e.Details.Contains("not found")) == 1, "missing folder reported once");

// Live watcher end-to-end
int movedEvents = 0; engine.FilesMoved += (_, n, _) => Interlocked.Add(ref movedEvents, n);
engine.Start(new[] { new Rule { WatchFolder = watch, Destination = dest, Extensions = new() { "png" } } }, TimeSpan.FromSeconds(60));
Thread.Sleep(300);
Touch(Path.Combine(watch, "photo.png.crdownload"));
Thread.Sleep(1500);
Check(File.Exists(Path.Combine(watch, "photo.png.crdownload")), "in-progress download untouched");
File.Move(Path.Combine(watch, "photo.png.crdownload"), Path.Combine(watch, "photo.png"));
var sw = System.Diagnostics.Stopwatch.StartNew();
while (!File.Exists(Path.Combine(dest, "photo.png")) && sw.ElapsedMilliseconds < 5000) Thread.Sleep(50);
Check(File.Exists(Path.Combine(dest, "photo.png")), $"watcher moves file after rename ({sw.ElapsedMilliseconds} ms, well before the 60s re-check)");
engine.Stop();
Touch(Path.Combine(watch, "after-stop.png"));
Thread.Sleep(1500);
Check(File.Exists(Path.Combine(watch, "after-stop.png")), "nothing moves after Stop");

// Settings round-trip
var s = new AppSettings { Rules = { rule } };
string json = System.Text.Json.JsonSerializer.Serialize(s, new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
Check(json.Contains("\"Overwrite\"") && !json.Contains("DisplayName"), "settings JSON readable");

Check(File.ReadAllText(Path.Combine(root, "activity.log")).Contains("Moved"), "activity.log written");

// Export / import between PCs
string annProfile = Path.Combine(root, "Users", "Ann"), bobProfile = Path.Combine(root, "Users", "Bob");
Directory.CreateDirectory(Path.Combine(bobProfile, "Downloads"));
var annSettings = new AppSettings
{
    SweepIntervalSeconds = 30, ShowNotifications = false,
    Rules =
    {
        new Rule { Name = "PDFs", WatchFolder = Path.Combine(annProfile, "Downloads"), Destination = Path.Combine(annProfile, "Documents", "PDFs"), Extensions = new() { "pdf" } },
        new Rule { WatchFolder = Path.Combine(root, "Elsewhere"), Destination = Path.Combine(root, "Sorted"), Extensions = new() { "jpg", "png" }, IncludeSubfolders = true },
    },
};
string exported = SettingsExport.From(annSettings, true, annProfile).ToJson();
Check(exported.Contains("%USERPROFILE%") && !exported.Contains(annProfile), "export stores user-folder paths as %USERPROFILE%");
Check(SettingsExport.ToPortable(annProfile + "Smith", annProfile) == annProfile + "Smith", "a folder that only starts with the user name is left alone");

var parsed = SettingsExport.Parse(exported);
var bobSettings = new AppSettings();
var replaced = parsed.ApplyTo(bobSettings, bobProfile, replace: true);
Check(bobSettings.Rules.Count == 2 && bobSettings.Rules[0].WatchFolder == Path.Combine(bobProfile, "Downloads")
      && bobSettings.Rules[0].Destination == Path.Combine(bobProfile, "Documents", "PDFs")
      && bobSettings.Rules[1].WatchFolder == Path.Combine(root, "Elsewhere") && bobSettings.Rules[1].IncludeSubfolders,
      "import maps paths onto the other PC's user folder");
Check(bobSettings.SweepIntervalSeconds == 30 && !bobSettings.ShowNotifications && parsed.StartWithWindows == true, "replace copies the options");
Check(replaced.MissingWatchFolders.SequenceEqual(new[] { Path.Combine(root, "Elsewhere") }), "import lists watched folders missing on this PC");

var merged = new AppSettings { SweepIntervalSeconds = 5, Rules = { new Rule { WatchFolder = Path.Combine(bobProfile, "Downloads"), Destination = Path.Combine(bobProfile, "Documents", "PDFs"), Extensions = new() { "PDF" } } } };
var added = parsed.ApplyTo(merged, bobProfile, replace: false);
Check(merged.Rules.Count == 2 && added.Added == 1 && added.SkippedDuplicates == 1 && merged.SweepIntervalSeconds == 5, "add skips rules you already have and keeps your options");

Check(SettingsExport.Parse(System.Text.Json.JsonSerializer.Serialize(annSettings, AppSettings.JsonOptions)).Rules.Count == 2, "a copied settings.json can be imported too");
bool Rejects(string json) { try { SettingsExport.Parse(json); return false; } catch (FormatException) { return true; } }
Check(Rejects("not json") && Rejects("{}") && Rejects("[1]") && Rejects("{\"App\":\"Other\",\"Rules\":[]}") && Rejects("{\"Format\":99,\"Rules\":[]}"), "wrong or newer files are refused with a message");
Check(SettingsExport.Parse("{\"Rules\":[{\"WatchFolder\":\"C:\\\\a\",\"Destination\":\"\",\"Extensions\":[\"pdf\"]},{\"WatchFolder\":\"C:\\\\a\",\"Destination\":\"C:\\\\b\",\"Extensions\":[\".PDF\",\"\"]},null]}").Rules
      is [{ Extensions: ["pdf"] }], "broken rules in the file are dropped, extensions cleaned up");

// Updater: swapping in the new .exe
string app = Path.Combine(root, "app"), target = Path.Combine(app, "FolderMover.exe"), fresh = Path.Combine(root, "new.exe");
Touch(target, "v1"); Touch(fresh, "v2"); Touch(target + ".old", "older");
Updater.Swap(fresh, target);
Check(File.ReadAllText(target) == "v2" && File.ReadAllText(target + ".old") == "v1" && File.Exists(fresh), "update swaps in the new exe and keeps the old one as .old");
bool threw = false;
try { Updater.Swap(Path.Combine(root, "missing.exe"), target); } catch (IOException) { threw = true; }
Check(threw && File.ReadAllText(target) == "v2", "a failed update puts the running exe back");
string errorFile = Path.Combine(root, "update.error");
Check(Updater.RunInstallHelper(new[] { Updater.InstallArg, "relative.exe", errorFile }) == 1 && File.ReadAllText(errorFile).Length > 0,
      "admin helper refuses a bad target and reports why");
Check(Updater.Parse("{\"tag_name\":\"v1.2.1\",\"assets\":[{\"browser_download_url\":\"https://x/v1.2.1/FolderMover.exe\"}]}", "FolderMover.exe", new Version(1, 2, 0))?.Version == new Version(1, 2, 1, 0)
      && Updater.Parse("{\"tag_name\":\"v1.2.0\",\"assets\":[{\"browser_download_url\":\"https://x/FolderMover.exe\"}]}", "FolderMover.exe", new Version(1, 2, 0)) is null,
      "update check offers only newer releases");

Directory.Delete(root, true);
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;
