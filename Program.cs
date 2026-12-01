namespace AndroidInputPad;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var instance = new Mutex(true, "AndroidInputPad", out bool first);
        if (!first)
        {
            MessageBox.Show("Android Input Pad 已经打开。", "Android Input Pad");
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
