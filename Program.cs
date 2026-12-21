using System.Text.Json;

namespace BgWatch;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Barre d'état de Claude Code : appelée à chaque rafraîchissement, doit répondre vite et sans interface.
        if (args.Length == 1 && args[0] == ClaudeStatusLine.Arg) { ClaudeStatusLine.Run(); return; }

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
            if (args.Contains("--res"))
            {
                // Exemple de ressources : une compilation qui monte en mémoire, avec un pic de CPU.
                var track = new ResourceTrack();
                for (int s = 0; s < 150; s++)
                    track.Add(s is > 40 and < 70 ? 85 : 12 + s % 7, (long)((300 + s * 9) * 1024 * 1024), 6 * 1024 * 1024, 1);
                var demo = new JobSnapshot { Key = "k", Title = "t", CommandLine = args[rt + 2], ExeName = "x", ShellName = "PowerShell",
                    CpuPercent = 14, MemoryBytes = 1400L * 1024 * 1024, EndedAt = args.Contains("--done") ? DateTime.Now : null,
                    PeakMemoryBytes = track.PeakMemory, AvgCpuPercent = track.AverageCpu, IoTotalBytes = (long)track.IoTotalBytes };
                text = JobListControl.WithResources(text, demo);
            }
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
            try { ClaudeStatusLine.Uninstall(); } catch (Exception ex) { Log.Error(ex); }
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
        // Diagnostic : --en force l'anglais, --light le thème clair pour les rendus ci-dessous.
        if (args.Contains("--en")) L.Fr = false;
        if (args.Contains("--light")) Theme.Apply(ThemeMode.Light);

        // Diagnostic : BgWatch.exe --render-menu sortie.png [--help] → le menu de l'icône, capturé à l'écran.
        int rm = Array.IndexOf(args, "--render-menu");
        if (rm >= 0 && rm + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var menu = TrayApp.BuildMenu(() => { }, () => { }, () => { }, () => { }, out _);
            var at = new Point(200, 200);
            menu.Show(at);
            var help = menu.Items.OfType<ToolStripMenuItem>().First(i => i.HasDropDownItems);
            if (args.Contains("--help")) help.ShowDropDown();
            for (int k = 0; k < 20; k++) { Application.DoEvents(); Thread.Sleep(25); }
            var area = Rectangle.Union(menu.Bounds, help.DropDown.Visible ? help.DropDown.Bounds : menu.Bounds);
            using var shot = new Bitmap(area.Width + 8, area.Height + 8);
            using (var gg = Graphics.FromImage(shot)) gg.CopyFromScreen(area.X - 4, area.Y - 4, 0, 0, shot.Size);
            shot.Save(args[rm + 1]);
            return;
        }

        // Diagnostic : BgWatch.exe --render-settings sortie.png [section] → la fenêtre de réglages (valeurs d'exemple).
        int rs = Array.IndexOf(args, "--render-settings");
        if (rs >= 0 && rs + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            bool a = true, b = false, off = args.Contains("--sample-off"); int c = 1, t = 0;
            var sections = new SettingsForm.Section[]
            {
                new(L.T("Suivi", "Tracking"), "\uE9D9", [
                    new SettingsForm.Toggle(L.T("Commandes lancées par Claude", "Commands run by Claude"), L.T("Afficher ce que Claude Code exécute en arrière-plan", "Show what Claude Code runs"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Titres précis pour Claude (hook)", "Precise titles for Claude (hook)"), L.T("Description et projet de chaque commande de Claude", "Description and project"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Autres commandes non interactives", "Other non-interactive commands"), L.T("Scripts lancés sans fenêtre de console", "Scripts without a console"), () => b, v => b = v),
                    new SettingsForm.Button(L.T("Durées enregistrées", "Recorded durations"), L.T("Servent à estimer l'avancement (« ≈ 60 % »)", "Used for estimates"), L.T("Oublier", "Forget"), () => { })]),
                new(L.T("Quota", "Quota"), "\uEC4A", [
                    new SettingsForm.Toggle(L.T("Afficher le quota dans le panneau", "Show quota in the panel"), L.T("Jauges 5 h et semaine de chaque agent installé", "Gauges for each installed agent"), () => !off, v => { }),
                    new SettingsForm.Toggle(L.T("Alertes de quota", "Quota alerts"), L.T("Limite proche avant la remise à zéro, conversation très lourde", "Limit near"), () => a, v => a = v) { Enabled = () => !off },
                    new SettingsForm.Heading("Claude"),
                    new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"), () => L.T("Estimation à corriger ci-dessous", "Estimate: correct it below"), () => "5 h ≈ 23 %  ·  " + L.T("semaine", "week") + " ≈ 6 %"),
                    new SettingsForm.Stepper(L.T("Session (5 h) : % utilisé", "Session (5 h): % used"), L.T("Maj+clic sur − ou + : pas plus grand", "Shift+click: bigger steps"), () => "14 %", (d, big) => { }),
                    new SettingsForm.Choice(L.T("Abonnement", "Plan"), L.T("Base des estimations", "Basis for estimates"), ["Free", "Pro", "Max 5x", "Max 20x", "Team", "Enterprise"], () => 1, v => { }),
                    new SettingsForm.Heading("Antigravity (Gemini)"),
                    new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"), () => L.T("Saisissez un relevé pour avoir un %", "Enter a reading to get a %"), () => L.T("semaine", "week") + " —"),
                    new SettingsForm.Stepper(L.T("Session (5 h) : % restant", "Session (5 h): % left"), null, () => "100 %", (d, big) => { }) { Enabled = () => false },
                    new SettingsForm.Stepper(L.T("Semaine : % restant", "Week: % left"), null, () => "80 %", (d, big) => { }),
                    new SettingsForm.Choice(L.T("Abonnement", "Plan"), L.T("AI Pro et AI Ultra : 5 h et semaine ; sinon la semaine", "AI Pro and AI Ultra: 5 h and week; otherwise week only"), AntigravityQuotaProvider.Plans, () => 0, v => { })]),
                new(L.T("Notifications", "Notifications"), "\uEA8F", [
                    new SettingsForm.Toggle(L.T("Me notifier quand une tâche se termine", "Notify me"), null, () => !off, v => { }),
                    new SettingsForm.Choice(L.T("Seulement les tâches de plus de", "Only tasks longer than"), null, ["10 s", "30 s", "1 min", "5 min"], () => c, v => c = v) { Enabled = () => !off },
                    new SettingsForm.Choice(L.T("Bilan de la journée", "Daily summary"), L.T("Tâches, échecs, la plus longue", "Tasks, failures, the longest one"), [L.T("Jamais", "Never"), "17 h", "18 h", "19 h", "20 h"], () => 2, v => { }),
                    new SettingsForm.Heading(L.T("Sur le téléphone", "On your phone")),
                    new SettingsForm.Toggle(L.T("Appli BgWatch pour Android", "BgWatch app for Android"), L.T("Sur le même Wi-Fi que ce PC, sans passer par Internet", "On the same Wi-Fi as this PC, never through the Internet"), () => !off, v => { }),
                    new SettingsForm.Info(L.T("Téléphones connectés", "Connected phones"), () => "Pixel 7", () => null) { Visible = () => !off },
                    new SettingsForm.Button(L.T("Associer un téléphone", "Pair a phone"), L.T("Installer l'appli, puis scanner le QR code", "Install the app, then scan the QR code"), L.T("Afficher", "Show"), () => { }) { Visible = () => !off },
                    new SettingsForm.Toggle(L.T("Ou via ntfy (aussi hors Wi-Fi)", "Or through ntfy (also away from Wi-Fi)"), L.T("Appli ntfy, passe par le serveur ntfy.sh", "ntfy app, goes through the ntfy.sh server"), () => false, v => { }),
                    new SettingsForm.Button(L.T("Envoyer un essai", "Send a test"), L.T("Part tout de suite, même si vous êtes au PC", "Sent right away, even if you are at the PC"), L.T("Essayer", "Try"), () => { }) { Visible = () => !off },
                    new SettingsForm.Heading(L.T("Règles par commande ou par projet (passent avant le reste)", "Rules per command or project (override the rest)")),
                    new SettingsForm.Choice("flutter build apk", TrayApp.RuleDesc(NotifyRules.Command), TrayApp.RuleChoices, () => 0, v => { }) { Enabled = () => !off },
                    new SettingsForm.Choice("site-vitrine", TrayApp.RuleDesc(NotifyRules.Project), TrayApp.RuleChoices, () => 1, v => { }) { Enabled = () => !off }]),
                new(L.T("Panneau", "Panel"), "\uE8A1", [
                    new SettingsForm.Choice(L.T("Thème", "Theme"), null, [L.T("Comme Windows", "Like Windows"), L.T("Sombre", "Dark"), L.T("Clair", "Light")], () => t, v => t = v),
                    new SettingsForm.Toggle(L.T("Panneau épinglé au-dessus des autres fenêtres", "Pinned panel on top"), L.T("Sinon, il reste ouvert mais peut passer derrière", "Otherwise it can go behind"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Raccourci clavier Ctrl+Alt+B", "Shortcut Ctrl+Alt+B"), L.T("Ouvre ou ferme le panneau depuis n'importe où", "Opens or closes the panel"), () => a, v => a = v),
                    new SettingsForm.Choice(L.T("Tâches terminées affichées pendant", "Show finished tasks for"), null, ["6 s", "30 s", "2 min"], () => 0, v => { }),
                    new SettingsForm.Choice(L.T("Historique conservé", "Keep history for"), null, [L.T("Aujourd'hui", "Today"), L.T("7 jours", "7 days"), L.T("30 jours", "30 days")], () => 1, v => { })]),
                new(L.T("Système", "System"), "\uE770", [
                    new SettingsForm.Toggle(L.T("Lancer au démarrage de Windows", "Start with Windows"), null, () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Mettre à jour automatiquement", "Update automatically"), L.T("Sinon, un bouton ⬇ apparaît dans le panneau", "Otherwise a ⬇ button appears in the panel"), () => a, v => a = v)]),
                new(L.T("Aide", "Help"), "\uE897", [
                    new SettingsForm.Button(L.T("Signaler un problème", "Report a problem"), L.T("Ouvre une issue GitHub, version déjà remplie", "Opens a GitHub issue, version prefilled"), L.T("Signaler", "Report"), () => { }),
                    new SettingsForm.Button(L.T("BgWatch sur GitHub", "BgWatch on GitHub"), L.T("Code source et documentation", "Source code and documentation"), L.T("Ouvrir", "Open"), () => { }),
                    new SettingsForm.Button(L.T("Nouveautés", "What's new"), L.T("Ce que change chaque version", "What each version changes"), L.T("Voir", "View"), () => { })]),
            };
            int sec = rs + 2 < args.Length && int.TryParse(args[rs + 2], out var n) ? n : 0;
            using var f = new SettingsForm(sections, sec)
            {
                UpdateState = () => args.Contains("--sample-update")
                    ? new UpdateStatus(L.T("Téléchargement de la version 9.9.9", "Downloading version 9.9.9"), 45, UpdateKind.Busy, "19 Mo / 42 Mo") : null,
                UpdateAvailable = () => args.Contains("--sample-available") || args.Contains("--sample-update") ? "9.9.9" : null,
                UpdateClick = () => { },
            };
            _ = f.Handle;
            using var bmp = new Bitmap(f.Width, f.Height); // fenêtre entière, barre de titre comprise
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            var origin = f.PointToScreen(Point.Empty);
            using var content = bmp.Clone(new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height), bmp.PixelFormat);
            content.Save(args[rs + 1]); // le contenu seul, sans la bordure de fenêtre
            return;
        }

        // Diagnostic : BgWatch.exe --phone-test lien.txt → serveur local seul (clé jetable), fenêtre d'association,
        // une notification d'essai toutes les 15 s vers les téléphones connectés. Le lien d'association est écrit dans lien.txt.
        int pt = Array.IndexOf(args, "--phone-test");
        if (pt >= 0 && pt + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            var key = PhoneCrypto.NewKey();
            using var link = new PhoneLink(key, PhoneLink.DefaultPort, "e2e0e2e0");
            link.Start();
            string pairLink = PhonePairing.Link("e2e0e2e0", Environment.MachineName, PhoneLink.DefaultPort,
                PhonePairing.LocalAddresses().Select(a => a.Address.ToString()), key);
            File.WriteAllText(args[pt + 1], pairLink);
            using var f = new PairForm(PhonePairing.ApkUrl, pairLink, () => link.Connected, () => link.Error);
            link.Changed += () => { if (f.IsHandleCreated) f.BeginInvoke(f.Invalidate); };
            int n = 0;
            using var t = new System.Windows.Forms.Timer { Interval = 15000 };
            t.Tick += (_, _) => { n++; link.Send(n % 2 == 0 ? "Échec : npm test" : "Terminé : flutter build apk", $"Essai {n} · durée 1 min 0{n % 10} s", n % 2 == 0); };
            t.Start();
            Application.Run(f);
            return;
        }

        // Diagnostic : BgWatch.exe --render-pair sortie.png [--step2] → fenêtre d'association (lien d'exemple, clé factice).
        int rp = Array.IndexOf(args, "--render-pair");
        if (rp >= 0 && rp + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            var link = PhonePairing.Link("a1b2c3", "PC-DEMO", PhoneLink.DefaultPort, ["192.168.1.20"], new byte[32]);
            using var f = new PairForm(PhonePairing.ApkUrl, link, () => args.Contains("--sample-off") ? [] : ["Pixel 7"], () => null);
            if (args.Contains("--step2")) f.Step = 1;
            _ = f.Handle;
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            var origin = f.PointToScreen(Point.Empty);
            using var content = bmp.Clone(new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height), bmp.PixelFormat);
            content.Save(args[rp + 1]);
            return;
        }

        int ren = Array.IndexOf(args, "--render");
        if (ren >= 0 && ren + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            // --sample : n'affiche que des tâches d'exemple (captures publiques : aucune commande réelle du PC).
            bool sample = args.Contains("--sample");
            var finished = new List<JobSnapshot>();
            TickResult r = new([], []);
            if (!sample)
            {
                var scanner = new Scanner();
                r = scanner.Tick(false);
                for (int i = 0; i < 3; i++) { Thread.Sleep(1000); r = scanner.Tick(false); finished.AddRange(r.Finished); }
            }
            else r = new(DemoJobs(), []);
            using var list = new JobListControl { Running = r.Running, Finished = finished, Phase = 20, CardDetails = args.Contains("--sample-details") };
            if (args.Contains("--sample-update"))
            {
                list.UpdateState = new UpdateStatus(L.T("Téléchargement de la version 1.2.0", "Downloading version 1.2.0"), 45, UpdateKind.Busy, "19 Mo / 42 Mo");
                list.Pinned = true;
            }
            if (args.Contains("--sample-available")) list.UpdateAvailable = "9.9.9";
            if (args.Contains("--sample-quota"))
            {
                // Deux agents : Claude (5 h + semaine, relevé) et Antigravity gratuit (semaine seulement, estimé).
                var now = DateTime.UtcNow;
                list.Quotas =
                [
                    new QuotaReport(new QuotaWindowState(QuotaKind.FiveHour, 23, true, now.AddHours(2), now.AddMinutes(-40), 1.4, null),
                        new QuotaWindowState(QuotaKind.SevenDay, 9, true, now.AddDays(4), now.AddMinutes(-40), 6.1, null), null, "Pro", true),
                    new QuotaReport(new QuotaWindowState(QuotaKind.FiveHour, null, true, null, null, 0, null),
                        new QuotaWindowState(QuotaKind.SevenDay, 31, true, now.AddDays(3), now.AddDays(-1), 2.2, null), null, "Free", true,
                        Provider: "Antigravity", ProviderId: "antigravity", HasFiveHour: false),
                ];
                if (sample) list.Running = list.Running.Where((_, i) => i != 2).ToList(); // capture de la page web : pas plus haute qu'avant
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
                int q = Array.IndexOf(args, "--search");
                if (q >= 0 && q + 1 < args.Length) list.SearchText = args[q + 1];
                if (sample) list.Running = list.Running.Take(1).ToList(); // la capture montre surtout l'historique
            }
            int full = list.LayoutItems(420);
            int h = Math.Min(full, sample ? 900 : 460); // même hauteur max que le panneau sur un petit écran
            list.Size = new Size(420, h);
            list.LayoutItems(420);
            if (args.Contains("--live"))
            {
                // Le vrai champ de recherche ne se dessine qu'à l'écran : fenêtre affichée un instant, puis capture.
                using var f = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                    Location = new Point(0, 0), ClientSize = new Size(420, h), TopMost = true, ShowInTaskbar = false, BackColor = Theme.Bg };
                list.Dock = DockStyle.Fill;
                f.Controls.Add(list);
                f.Show();
                list.LayoutItems(420);
                for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(25); }
                if (args.Contains("--focus")) { f.Activate(); list.FocusSearch(); for (int i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(25); } }
                using var shot = new Bitmap(420, h);
                using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(f.PointToScreen(Point.Empty), Point.Empty, shot.Size);
                shot.Save(args[ren + 1]);
                f.Controls.Remove(list);
                return;
            }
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

    /// <summary>Tâches d'exemple pour les captures publiques.</summary>
    static List<JobSnapshot> DemoJobs()
    {
        var now = DateTime.Now;
        JobSnapshot J(string label, string cmd, string shell, int sec, ProgressInfo? p, string? url = null) => new()
        {
            Key = label, Title = cmd, Label = label, CommandLine = cmd, ExeName = "x", ShellName = shell,
            StartedAt = now.AddSeconds(-sec), Progress = p, ServerUrl = url, CpuPercent = 7, MemoryBytes = 182 * 1024 * 1024,
        };
        return
        [
            J(L.T("Téléchargement du dépôt linux", "Cloning repository linux"), "git clone https://github.com/torvalds/linux.git", "PowerShell 7", 94,
              new ProgressInfo(46, "12.4 MiB/s", "0:58", L.T("Réception des objets · 48 %", "Receiving objects · 48%"))),
            J(L.T("Installation de torch", "Installing torch"), "pip install torch", "PowerShell 7", 41,
              new ProgressInfo(72, "25.1 MB/s", "0:16", "Downloading torch-2.5.1-cp312-win_amd64.whl  1.8/2.5 GB")),
            J(L.T("Compilation de l'APK Android de mon-appli (release)", "Building the Android APK of my-app (release)"), "flutter build apk --release", "Claude · my-app", 128,
              new ProgressInfo(64, null, "≈ 1 min 12 s", L.T("Gradle : assembleRelease", "Gradle: assembleRelease"), Estimated: true)),
            J(L.T("Serveur de développement de mon-site", "my-site dev server"), "npm run dev", "PowerShell 7", 754, null, "http://localhost:5173"),
        ];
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
