namespace FolderMover;

public enum LogKind
{
    Moved,
    Skipped,
    Error,
    Info,
}

public sealed record LogEntry(DateTime Time, LogKind Kind, string File, string Details);

/// <summary>
/// Watches the enabled rules' folders and moves matching files. Every check is a
/// full "sweep" of the folder, so a file that is still downloading, locked, or
/// missed by the watcher is simply picked up on a later sweep.
/// </summary>
public sealed class MoverEngine : IDisposable
{
    const int SettleDelayMs = 750;
    const long MaxLogBytes = 1024 * 1024;

    readonly object _lifecycleLock = new();
    readonly object _sweepLock = new();
    readonly object _logLock = new();
    readonly List<RuleWatch> _watches = new();
    // Last problem logged per file, so a file that stays stuck is logged once, not every sweep.
    readonly Dictionary<string, string> _reported = new(StringComparer.OrdinalIgnoreCase);
    readonly string? _logPath;
    System.Threading.Timer? _periodic;

    public event Action<LogEntry>? Logged;
    public event Action<Rule, int, string>? FilesMoved;

    public MoverEngine(string? logPath = null)
    {
        _logPath = logPath;
    }

    public bool IsRunning
    {
        get { lock (_lifecycleLock) return _periodic is not null; }
    }

    public void Start(IEnumerable<Rule> rules, TimeSpan interval)
    {
        lock (_lifecycleLock)
        {
            StopCore();
            foreach (var rule in rules)
            {
                _watches.Add(new RuleWatch(this, rule.Clone()));
                Emit(LogKind.Info, rule.WatchFolder, $"Watching for {rule.ExtensionsText} → {rule.Destination}");
            }
            _periodic = new System.Threading.Timer(_ => SweepAll(), null, TimeSpan.Zero, interval);
        }
    }

    public void Stop()
    {
        lock (_lifecycleLock) StopCore();
    }

    void StopCore()
    {
        _periodic?.Dispose();
        _periodic = null;
        foreach (var watch in _watches)
            watch.Dispose();
        _watches.Clear();
    }

    public void Dispose() => Stop();

    public void SweepAll()
    {
        RuleWatch[] watches;
        lock (_lifecycleLock) watches = _watches.ToArray();
        foreach (var watch in watches)
            watch.Sweep();
    }

    /// <summary>Moves every matching file currently in the rule's folder. Returns how many moved.</summary>
    public int SweepRule(Rule rule)
    {
        lock (_sweepLock)
        {
            if (_reported.Count > 2000)
                _reported.Clear();

            if (!Directory.Exists(rule.WatchFolder))
            {
                Report(rule.WatchFolder, LogKind.Error, "Watched folder not found");
                return 0;
            }
            _reported.Remove(rule.WatchFolder);

            string destRoot = Path.GetFullPath(rule.Destination);
            List<string> files;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = rule.IncludeSubfolders, IgnoreInaccessible = true };
                files = Directory.EnumerateFiles(Path.GetFullPath(rule.WatchFolder), "*", options).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Report(rule.WatchFolder, LogKind.Error, ex.Message);
                return 0;
            }

            int moved = 0;
            string lastName = "";
            foreach (string source in files)
            {
                if (!rule.Matches(source) || IsInside(source, destRoot) || !IsReady(source))
                    continue;
                if (MoveOne(rule, source, destRoot))
                {
                    moved++;
                    lastName = Path.GetFileName(source);
                }
            }

            if (moved > 0)
                FilesMoved?.Invoke(rule, moved, lastName);
            return moved;
        }
    }

    bool MoveOne(Rule rule, string source, string destRoot)
    {
        string name = Path.GetFileName(source);
        string target = Path.Combine(destRoot, name);
        try
        {
            Directory.CreateDirectory(destRoot);
            bool overwrite = false;
            if (File.Exists(target))
            {
                switch (rule.IfExists)
                {
                    case ConflictAction.Skip:
                        Report(source, LogKind.Skipped, "Left in place: a file with this name is already in " + destRoot);
                        return false;
                    case ConflictAction.Overwrite:
                        overwrite = true;
                        break;
                    default:
                        target = GetFreePath(destRoot, name);
                        break;
                }
            }

            File.Move(source, target, overwrite);
            _reported.Remove(source);
            Emit(LogKind.Moved, source, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(source, LogKind.Error, ex.Message);
            return false;
        }
    }

    // A file still being downloaded or copied is open in another program; skip it until it's released.
    static bool IsReady(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool IsInside(string path, string folder)
    {
        string prefix = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // "report.pdf" -> "report (1).pdf", "report (2).pdf", ... whichever is free.
    public static string GetFreePath(string folder, string fileName)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        string candidate = Path.Combine(folder, fileName);
        for (int i = 1; File.Exists(candidate) || Directory.Exists(candidate); i++)
            candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
        return candidate;
    }

    void Report(string path, LogKind kind, string message)
    {
        if (_reported.TryGetValue(path, out string? previous) && previous == message)
            return;
        _reported[path] = message;
        Emit(kind, path, message);
    }

    void Emit(LogKind kind, string file, string details)
    {
        var entry = new LogEntry(DateTime.Now, kind, file, details);
        WriteLogFile(entry);
        Logged?.Invoke(entry);
    }

    void WriteLogFile(LogEntry entry)
    {
        if (_logPath is null)
            return;
        lock (_logLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
                var info = new FileInfo(_logPath);
                if (info.Exists && info.Length > MaxLogBytes)
                    File.Move(_logPath, Path.ChangeExtension(_logPath, ".old.log"), true);
                File.AppendAllText(_logPath, $"{entry.Time:yyyy-MM-dd HH:mm:ss}  {entry.Kind,-7}  {entry.File}  |  {entry.Details}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never stop files from being moved.
            }
        }
    }

    /// <summary>One rule's folder watcher, plus a short delay so a burst of events causes one sweep.</summary>
    sealed class RuleWatch : IDisposable
    {
        readonly MoverEngine _engine;
        readonly Rule _rule;
        readonly System.Threading.Timer _settle;
        readonly object _gate = new();
        FileSystemWatcher? _watcher;
        bool _disposed;

        public RuleWatch(MoverEngine engine, Rule rule)
        {
            _engine = engine;
            _rule = rule;
            _settle = new System.Threading.Timer(_ => Sweep());
            EnsureWatcher();
        }

        public void Sweep()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
            }
            EnsureWatcher();
            _engine.SweepRule(_rule);
        }

        // Called on start and on every sweep, so a folder that appears later (USB drive, network share) gets watched.
        void EnsureWatcher()
        {
            lock (_gate)
            {
                if (_disposed || _watcher is not null || !Directory.Exists(_rule.WatchFolder))
                    return;
                try
                {
                    var watcher = new FileSystemWatcher(_rule.WatchFolder)
                    {
                        IncludeSubdirectories = _rule.IncludeSubfolders,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    // Renamed matters: browsers download to .crdownload/.part and rename when done.
                    watcher.Created += OnChange;
                    watcher.Renamed += OnChange;
                    watcher.Changed += OnChange;
                    watcher.Error += OnError;
                    watcher.EnableRaisingEvents = true;
                    _watcher = watcher;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    // The periodic sweep still covers this folder; we'll try watching again next time.
                }
            }
        }

        void OnChange(object sender, FileSystemEventArgs e)
        {
            lock (_gate)
            {
                if (!_disposed)
                    _settle.Change(SettleDelayMs, Timeout.Infinite);
            }
        }

        // Buffer overflow or the folder went away: drop the watcher; the next sweep rescans and re-creates it.
        void OnError(object sender, ErrorEventArgs e)
        {
            lock (_gate)
            {
                _watcher?.Dispose();
                _watcher = null;
            }
            _engine.Emit(LogKind.Info, _rule.WatchFolder, "Lost track of changes; rescanning on the next check");
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _watcher?.Dispose();
                _watcher = null;
                _settle.Dispose();
            }
        }
    }
}
