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
            int si = Array.IndexOf(args, "--seconds");
            int seconds = si >= 0 && si + 1 < args.Length && int.TryParse(args[si + 1], out var n) ? n : 4;
            Dump(args[dump + 1], args.Contains("--all"), seconds);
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
        // Diagnostic : BgWatch.exe --render-tooltip sortie.png "commande" → l'infobulle telle qu'elle s'affiche.
        int rt = Array.IndexOf(args, "--render-tooltip");
        if (rt >= 0 && rt + 2 < args.Length)
        {
            string text = JobListControl.TipText(args[rt + 2]);
            using var font = new Font("Segoe UI", 8.25f);
            var sz = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix);
            using var bmp = new Bitmap(sz.Width + 16 + 40, sz.Height + 10 + 40);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(0x1c, 0x1c, 0x1c));
                var r = new Rectangle(20, 20, sz.Width + 16, sz.Height + 10);
                using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, r);
                using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255))) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
                TextRenderer.DrawText(g, text, font, new Rectangle(r.X + 8, r.Y + 5, r.Width - 16, r.Height - 10), Theme.Sub,
                    TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
            }
            bmp.Save(args[rt + 1]);
            return;
        }

        // Désinstallation : retirer le hook de Claude Code (appelé par l'installateur).
        if (args.Contains("--remove-claude-hook"))
        {
            try { ClaudeHooks.Uninstall(); } catch (Exception ex) { Log.Error(ex); }
            return;
        }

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

        // Diagnostic : BgWatch.exe --test-update sortie.txt  → interroge GitHub, télécharge et vérifie la dernière version, SANS l'installer.
        int tu = Array.IndexOf(args, "--test-update");
        if (tu >= 0 && tu + 1 < args.Length)
        {
            var log = new System.Text.StringBuilder();
            try
            {
                var r = Updater.GetLatestAsync().GetAwaiter().GetResult();
                log.AppendLine($"dernière : {r?.Tag} (plus récente que {AppInfo.VersionText} : {(r != null && Updater.IsNewer(r))})");
                if (r != null)
                {
                    int reports = 0;
                    var path = Updater.DownloadAndVerifyAsync(r, new SyncProgress(p => { reports++; }), () => log.AppendLine("vérification…"))
                        .GetAwaiter().GetResult();
                    log.AppendLine($"téléchargé et vérifié : {path} ({new FileInfo(path).Length} octets, {reports} étapes de progression)");
                    File.Delete(path);
                }
            }
            catch (Exception ex) { log.AppendLine("ERREUR : " + ex.Message); }
            File.WriteAllText(args[tu + 1], log.ToString());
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
            if (args.Contains("--sample-update"))
            {
                list.UpdateState = new UpdateStatus(L.T("Téléchargement de la version 1.2.0", "Downloading version 1.2.0"), 45, UpdateKind.Busy, "19 Mo / 42 Mo");
                list.Pinned = true;
            }
            if (args.Contains("--sample-today"))
            {
                // Rendu de test : un historique du jour d'exemple, déplié.
                var now = DateTime.Now;
                JobSnapshot S(string t, int sec, uint? code, int ago, string[]? lines = null) => new()
                {
                    Key = t, Title = t, CommandLine = t, ExeName = "x", ShellName = "PowerShell",
                    StartedAt = now.AddMinutes(-ago).AddSeconds(-sec), EndedAt = now.AddMinutes(-ago),
                    ExitCode = code, State = Fmt.StateFromExit(code), LastLines = lines,
                };
                list.Today = [S("flutter build apk --debug", 214, 0, 3),
                              S("npm run test", 48, 1, 12, ["FAIL src/app.test.ts", "  ✕ renders header (23 ms)", "Tests: 1 failed, 41 passed"]),
                              S("git pull", 6, 0, 40), S("python train.py", 1830, 0xC000013A, 95)];
                list.TodayExpanded = true;
            }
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

    static void Dump(string path, bool all, int seconds)
    {
        var scanner = new Scanner();
        TickResult r = scanner.Tick(all);
        for (int i = 1; i < seconds; i++) { Thread.Sleep(1000); r = scanner.Tick(all); }
        File.WriteAllText(path, JsonSerializer.Serialize(new { r.Running, ClaudeCompat = r.ClaudeCompat.ToString(), r.ClaudeCodeVersion,
                Hook = scanner.HookDebug.Distinct().ToList() },
            new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>IProgress synchrone (Progress&lt;T&gt; a besoin d'une boucle de messages).</summary>
sealed class SyncProgress(Action<(long Read, long? Total)> report) : IProgress<(long Read, long? Total)>
{
    public void Report((long Read, long? Total) value) => report(value);
}
