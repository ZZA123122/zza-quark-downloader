namespace QuarkPoolDownloader;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var form = new MainForm();
        if (args.Contains("--tab=queue"))
            form.SelectQueueTab();
        if (args.Contains("--selftest"))
        {
            var timer = new System.Windows.Forms.Timer { Interval = 700 };
            timer.Tick += (_, _) => { timer.Stop(); form.Close(); };
            timer.Start();
        }
        Application.Run(form);
    }
}
