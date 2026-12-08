namespace FolderMover;

static class Program
{
    const string MutexName = @"Local\FolderMover-6f1c2b8e-instance";
    const string ShowEventName = @"Local\FolderMover-6f1c2b8e-show";

    [STAThread]
    static int Main(string[] args)
    {
        // An update into a folder that needs admin rights: this is the new .exe, swapping itself in. No window.
        if (args.Length > 0 && args[0] == Updater.InstallArg)
            return Updater.RunInstallHelper(args);

        // Only one copy runs; launching it again just brings the window back.
        Updater.CleanUp();
        bool updated = args.Contains("--updated");
        using var mutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance && updated)
        {
            // Started by an update: the old copy is closing; wait for it.
            try { isFirstInstance = mutex.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { isFirstInstance = true; }
        }
        if (!isFirstInstance)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            return 0;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool startHidden = updated || args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        var form = new MainForm(showEvent);
        if (!startHidden || form.IsFirstRun)
            form.Show();

        Application.Run();
        GC.KeepAlive(mutex);
        return 0;
    }
}
