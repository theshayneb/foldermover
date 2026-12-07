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
Directory.Delete(root, true);
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;
