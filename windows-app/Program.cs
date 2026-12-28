namespace QuarkPoolDownloader;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var form = new MainForm();
        if (args.Contains("--tab=accounts"))
            form.SelectPage(1);
        else if (args.Contains("--tab=queue"))
            form.SelectPage(2);
        else if (args.Contains("--tab=files"))
            form.SelectPage(3);
        else if (args.Contains("--tab=settings"))
            form.SelectPage(4);
        if (args.Contains("--selftest"))
        {
            var timer = new System.Windows.Forms.Timer { Interval = 700 };
            timer.Tick += (_, _) => { timer.Stop(); form.Close(); };
            timer.Start();
        }
        Application.Run(form);
    }
}
