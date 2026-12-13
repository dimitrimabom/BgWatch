using System.Text.Json;

namespace BgWatch;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Diagnostic : BgWatch.exe --dump sortie.json [--all]  → écrit ce qui est détecté, sans interface.
        int dump = Array.IndexOf(args, "--dump");
        if (dump >= 0 && dump + 1 < args.Length)
        {
            Dump(args[dump + 1], args.Contains("--all"));
            return;
        }

        // Diagnostic : BgWatch.exe --console <pid> sortie.txt  → écrit le texte lu dans cette console.
        int con = Array.IndexOf(args, "--console");
        if (con >= 0 && con + 2 < args.Length)
        {
            var t = ConsoleReader.Read(uint.Parse(args[con + 1]));
            File.WriteAllText(args[con + 2], t == null ? "(illisible)" :
                $"cursor={t.CursorIndex}\n--- top ---\n{string.Join("\n", t.TopLines)}\n--- tail ---\n{string.Join("\n", t.Lines)}");
            return;
        }

        // Outils de build / test : --export-icon chemin.ico  |  --render-welcome sortie.png
        int exi = Array.IndexOf(args, "--export-icon");
        if (exi >= 0 && exi + 1 < args.Length) { AppIcon.ExportIco(args[exi + 1]); return; }
        int rw = Array.IndexOf(args, "--render-welcome");
        if (rw >= 0 && rw + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var wf = new WelcomeForm();
            using var bmp = new Bitmap(wf.ClientSize.Width, wf.ClientSize.Height);
            using (var g = Graphics.FromImage(bmp))
                wf.GetType().GetMethod("OnPaint", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                  .Invoke(wf, [new PaintEventArgs(g, new Rectangle(Point.Empty, bmp.Size))]);
            bmp.Save(args[rw + 1]);
            return;
        }

        // Diagnostic : BgWatch.exe --render sortie.png  → dessine le panneau dans une image.
        int ren = Array.IndexOf(args, "--render");
        if (ren >= 0 && ren + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            var scanner = new Scanner();
            var finished = new List<JobSnapshot>();
            TickResult r = scanner.Tick(false);
            for (int i = 0; i < 3; i++) { Thread.Sleep(1000); r = scanner.Tick(false); finished.AddRange(r.Finished); }
            using var list = new JobListControl { Running = r.Running, Finished = finished, Phase = 20 };
            int full = list.LayoutItems(420);
            int h = Math.Min(full, 460); // même hauteur max que le panneau sur un petit écran
            list.Size = new Size(420, h);
            list.LayoutItems(420);
            using var bmp = new Bitmap(420, h);
            list.DrawToBitmap(bmp, new Rectangle(0, 0, 420, h));
            bmp.Save(args[ren + 1]);
            using var ico = IconRenderer.Render(r.Running.Count, null, 3, false);
            ico.Save(Path.ChangeExtension(args[ren + 1], ".icon.png"));
            return;
        }

        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\BgWatch.Show");
        using var mutex = new Mutex(true, @"Local\BgWatch.SingleInstance", out bool first);
        if (!first)
        {
            // Déjà lancée : on demande à l'instance existante d'ouvrir son panneau.
            Native.AllowSetForegroundWindow(0xFFFFFFFF); // ASFW_ANY : le panneau peut passer au premier plan
            showSignal.Set();
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log.Error(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Log.Error(ex); };
        Application.Run(new TrayApp(showSignal, showOnStart: args.Contains("--show"), autostart: args.Contains("--autostart")));
    }

    static void Dump(string path, bool all)
    {
        var scanner = new Scanner();
        TickResult r = scanner.Tick(all);
        for (int i = 0; i < 3; i++) { Thread.Sleep(1000); r = scanner.Tick(all); }
        File.WriteAllText(path, JsonSerializer.Serialize(r.Running, new JsonSerializerOptions { WriteIndented = true }));
    }
}
