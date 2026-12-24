namespace MyDBConsoleLite;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var store = new LocalStore();
            using var form = new MainForm(store);
            Application.Run(form);
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "MyDBConsole Lite", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
