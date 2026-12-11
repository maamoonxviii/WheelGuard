namespace WheelGuard;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\WheelGuard.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("WheelGuard is already running (look for it in the system tray).",
                "WheelGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        using var app = new TrayApp();
        Application.Run(app);
        GC.KeepAlive(mutex);
    }
}
