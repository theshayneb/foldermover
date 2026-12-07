namespace FolderMover;

static class Program
{
    const string MutexName = @"Local\FolderMover-6f1c2b8e-instance";
    const string ShowEventName = @"Local\FolderMover-6f1c2b8e-show";

    [STAThread]
    static void Main(string[] args)
    {
        // Only one copy runs; launching it again just brings the window back.
        using var mutex = new Mutex(true, MutexName, out bool isFirstInstance);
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
            return;
        }

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool startHidden = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        var form = new MainForm(showEvent);
        if (!startHidden || form.IsFirstRun)
            form.Show();

        Application.Run();
        GC.KeepAlive(mutex);
    }
}
