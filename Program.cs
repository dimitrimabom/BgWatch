using System.Text.Json;

namespace BgWatch;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Serveur MCP : parlé par les agents sur l'entrée et la sortie standard, sans interface.
        if (args.Length == 1 && args[0] == McpServer.Arg)
        {
            Environment.ExitCode = McpServer.Run(new StreamReader(Console.OpenStandardInput(), new System.Text.UTF8Encoding(false)),
                new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            return;
        }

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
        // Diagnostic : BgWatch.exe --render-update sortie.png [--en] [--light] → la fenêtre « mise à jour disponible ».
        // Diagnostic : BgWatch.exe --show-update → ouvre vraiment la fenêtre (exemple), sans rien installer.
        if (args.Contains("--show-update"))
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Theme.Apply(ThemeMode.Auto);
            string demo = UpdateDialog.CleanNotes("La fenêtre de mise à jour montre la version et ce qu'elle change, puis « Mettre à jour maintenant » ou « Plus tard ».\nChaque bouton des réglages confirme le clic.");
            using var df = new UpdateDialog(new Version(2, 15, 0), DateTime.UtcNow, "2.14.1", demo, false);
            Application.Run(df);
            return;
        }

        int ru = Array.IndexOf(args, "--render-update");
        if (ru >= 0 && ru + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            if (args.Contains("--en")) L.Fr = false;
            Theme.Apply(args.Contains("--light") ? ThemeMode.Light : ThemeMode.Dark);
            string notes = UpdateDialog.CleanNotes("La fenêtre de mise à jour montre la version et ce qu'elle change, puis « Mettre à jour maintenant » ou « Plus tard ».\nChaque bouton des réglages confirme le clic.\n\nCorrectif : un quota estimé au-dessus de 100 % s'affiche « ≥ 100 % ».");
            using var uf = new UpdateDialog(new Version(2, 15, 0), new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc), "2.14.1", notes, false);
            uf.ShowInTaskbar = false; uf.Opacity = 0; uf.Show(); Application.DoEvents();
            if (args.Contains("--downloading")) uf.SetProgress(new UpdateStatus(L.T("Téléchargement de la version 2.15.0", "Downloading version 2.15.0"), 42, UpdateKind.Busy, "17 Mo / 40 Mo"));
            if (args.Contains("--installing")) uf.SetProgress(new UpdateStatus(L.T("Installation de la version 2.15.0…", "Installing version 2.15.0…"), null, UpdateKind.Busy, L.T("BgWatch va se fermer puis redémarrer tout seul.", "BgWatch will close and restart by itself.")));
            Application.DoEvents();
            using var bmp = new Bitmap(uf.Width, uf.Height);
            uf.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
            bmp.Save(args[ru + 1]);
            return;
        }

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

        // Diagnostic : BgWatch.exe --render-dialog sortie.png pair0|pair1|update → fenêtre d'association ou de mise à jour.
        int rd = Array.IndexOf(args, "--render-dialog");
        if (rd >= 0 && rd + 2 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            if (args.Contains("--light")) Theme.Apply(ThemeMode.Light);
            Form f = new UpdateDialog(new Version(9, 9, 9), DateTime.Now, "2.22.1", "· Le téléphone montre ce qui tourne en direct.\r\n· Un nouveau réglage « Montrer ce qui tourne sur le téléphone ».\r\n· Jamais la ligne de commande ni une conversation.", false);
            _ = f.Handle; foreach (Control cc in f.Controls) _ = cc.Handle;
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            var origin = f.PointToScreen(Point.Empty);
            using var content = bmp.Clone(new Rectangle(origin.X - f.Left, origin.Y - f.Top, f.ClientSize.Width, f.ClientSize.Height), bmp.PixelFormat);
            content.Save(args[rd + 1]);
            return;
        }

        // Diagnostic : BgWatch.exe --render-settings sortie.png [section] → la fenêtre de réglages (valeurs d'exemple).
        int rs = Array.IndexOf(args, "--render-settings");
        if (rs >= 0 && rs + 1 < args.Length)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            bool a = true, b = false, off = args.Contains("--sample-off"); int c = 1, t = 0;
            // Aperçu des rubriques avec des valeurs d'exemple (la vraie fenêtre se construit dans TrayApp.Settings.cs).
            bool adv = args.Contains("--sample-adv");
            string[] plans = ["Free", "Pro", "Max 5x", "Max 20x", "Team", "Enterprise"];
            SettingsForm.Row Agent(string title, string? d, string label) => new SettingsForm.Button(title, d, label, () => { });
            var sections = new SettingsForm.Section[]
            {
                new(L.T("Réglages", "Settings"), "\uE713", [
                    new SettingsForm.Heading(L.T("Alertes", "Alerts")),
                    new SettingsForm.Toggle(L.T("Une tâche se termine", "A task finishes"), null, () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Une tâche échoue", "A task fails"), null, () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Un agent attend ma réponse", "An agent is waiting for me"), null, () => b, v => b = v),
                    new SettingsForm.Heading(L.T("Application", "Application")),
                    new SettingsForm.VersionRow("Version"),
                    new SettingsForm.Toggle(L.T("Lancer avec Windows", "Start with Windows"), null, () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Installer les mises à jour seul", "Install updates by itself"), null, () => b, v => b = v),
                    new SettingsForm.Fold(L.T("Avancé", "Advanced"), () => adv, () => adv = !adv),
                    new SettingsForm.Toggle(L.T("Grouper par projet", "Group by project"), null, () => a, v => a = v) { Visible = () => adv },
                    new SettingsForm.Toggle(L.T("Détail technique sous chaque tâche", "Technical detail under each task"), null, () => b, v => b = v) { Visible = () => adv },
                    new SettingsForm.Toggle(L.T("Suivre les scripts sans fenêtre", "Track windowless scripts"), null, () => a, v => a = v) { Visible = () => adv },
                    new SettingsForm.Cycle(L.T("Tâche « bloquée » après", "Task “stuck” after"), null, ["Jamais", "5 min", "10 min", "30 min"], () => 2, v => { }) { Visible = () => adv },
                    new SettingsForm.Cycle(L.T("Garder l'historique", "Keep history"), null, ["Aujourd'hui", "7 jours", "30 jours"], () => 2, v => { }) { Visible = () => adv },
                    new SettingsForm.Cycle(L.T("Tâche finie visible", "Finished task visible"), null, ["6 s", "30 s", "2 min"], () => 0, v => { }) { Visible = () => adv },
                    new SettingsForm.Cycle(L.T("Résumé chaque jour à", "Daily summary at"), null, ["Jamais", "17 h", "18 h"], () => 0, v => { }) { Visible = () => adv },
                    new SettingsForm.Toggle(L.T("Raccourci Ctrl+Alt+B", "Shortcut Ctrl+Alt+B"), null, () => a, v => a = v) { Visible = () => adv },
                    Agent(L.T("Effacer les durées mémorisées", "Clear remembered durations"), null, L.T("Effacer", "Clear")) with { Visible = () => adv },
                    Agent("Quotas", null, L.T("Ouvrir", "Open")) with { Visible = () => adv },
                    Agent(L.T("Téléphone", "Phone"), null, L.T("Ouvrir", "Open")) with { Visible = () => adv },
                    new SettingsForm.Links([(L.T("Signaler un problème", "Report a problem"), () => { }), (L.T("Nouveautés", "What's new"), () => { }), ("GitHub", () => { })]),
                    ]),
                new(L.T("Quotas", "Quotas"), "\uEC4A", [
                    new SettingsForm.Toggle(L.T("Afficher les quotas dans le panneau", "Show quotas in the panel"), L.T("Une ligne par agent, avec les jauges 5 heures et semaine", "One line per agent, with the 5-hour and weekly gauges"), () => !off, v => { }),
                    new SettingsForm.Toggle(L.T("Me prévenir quand une limite approche", "Alert me when a limit is near"), L.T("Avant la remise à zéro, ou quand une conversation devient très lourde", "Before the reset, or when a conversation gets very heavy"), () => a, v => a = v) { Enabled = () => !off },
                    new SettingsForm.Heading(L.T("Agents suivis", "Tracked agents")),
                    new SettingsForm.Info("Claude", () => L.T("Chiffre exact", "Exact figure"), () => "5 h 23 %  ·  " + L.T("semaine", "week") + " 9 %"),
                    new SettingsForm.Info("Antigravity", () => L.T("Chiffre exact", "Exact figure"), () => L.T("semaine", "week") + " 0 %"),
                    new SettingsForm.Info("Codex", () => L.T("Indisponible pour le moment", "Unavailable for now"), () => L.T("Non installé", "Not installed")),
                    new SettingsForm.Info("Cursor", () => L.T("Indisponible pour le moment", "Unavailable for now"), () => L.T("Prévu", "Planned")),
                    new SettingsForm.Info("Copilot", () => L.T("Indisponible pour le moment", "Unavailable for now"), () => L.T("Prévu", "Planned")),
                    new SettingsForm.Info("Gemini CLI", () => L.T("Indisponible pour le moment", "Unavailable for now"), () => L.T("Prévu", "Planned")),
                    new SettingsForm.Heading("Claude"),
                    new SettingsForm.Choice(L.T("Abonnement", "Plan"), L.T("Base des estimations", "Basis for estimates"), plans, () => 1, v => { }),
                    new SettingsForm.Toggle(L.T("Quota exact en terminal (barre d'état)", "Exact quota in terminal (status line)"), L.T("Claude Code en terminal transmet le vrai % à BgWatch", "Claude Code in a terminal sends the real % to BgWatch"), () => a, v => a = v),
                    ],
                    L.T("Surveillance", "Monitoring"), L.T("Ce qu'il reste sur chaque abonnement, tel que l'agent le donne.", "What is left on each plan, as the agent reports it.")),
                new(L.T("Alertes", "Alerts"), "\uEA8F", [
                    new SettingsForm.Heading(L.T("Quand une tâche se termine", "When a task finishes")),
                    new SettingsForm.Toggle(L.T("Me prévenir à la fin d'une tâche", "Alert me when a task ends"), null, () => !off, v => { }),
                    new SettingsForm.Choice(L.T("Ignorer celles de moins de", "Ignore those under"), null, ["10 s", "30 s", "1 min", "5 min"], () => 1, v => { }) { Enabled = () => !off },
                    new SettingsForm.Heading(L.T("Agents IA", "AI agents")),
                    new SettingsForm.Toggle(L.T("Un agent attend ma réponse", "An agent is waiting for me"), null, () => !off, v => { }),
                    new SettingsForm.Heading(L.T("Règles par commande ou projet", "Rules per command or project")),
                    new SettingsForm.Choice("flutter build apk", TrayApp.RuleDesc(NotifyRules.Command), TrayApp.RuleChoices, () => 0, v => { }) { Enabled = () => !off }],
                    L.T("Alertes", "Alerts"), L.T("Quand BgWatch te prévient sur ce PC.", "When BgWatch alerts you on this PC.")),
                new(L.T("Téléphone", "Phone"), "\uE8EA", [
                    new SettingsForm.Heading(L.T("Connexion", "Connection")),
                    new SettingsForm.Toggle(L.T("Appli BgWatch pour Android", "BgWatch app for Android"), L.T("Sur le même Wi-Fi que ce PC, sans passer par Internet", "On the same Wi-Fi as this PC, never through the Internet"), () => !off, v => { }),
                    new SettingsForm.Info(L.T("Téléphones connectés", "Connected phones"), () => "1", () => null)],
                    L.T("Alertes", "Alerts"), L.T("Les notifications et ce qui tourne sur le PC, sur le même Wi-Fi, jamais par Internet.", "Notifications and what runs on the PC, on the same Wi-Fi, never over the Internet.")),
                new(L.T("Agents IA", "AI agents"), "\uE99A", [
                    new SettingsForm.Heading(L.T("Brancher un agent", "Connect an agent")),
                    Agent(L.T("Copier le prompt", "Copy the prompt"), L.T("Colle-le dans une nouvelle conversation de ton agent : il s'installe tout seul.", "Paste it into a new conversation with your agent: it sets itself up."), L.T("Copier", "Copy")),
                    new SettingsForm.Heading(L.T("Ce qu'ils annoncent", "What they announce")),
                    new SettingsForm.Toggle(L.T("Afficher ce qu'ils annoncent", "Show what they announce"), null, () => !off, v => { }),
                    new SettingsForm.Info(L.T("Dernier message", "Last message"), () => "Claude Code · " + L.T("à l'instant", "just now"), () => null),
                    Agent(L.T("Essayer avec une fausse tâche", "Try with a fake task"), null, L.T("Essayer", "Try")),
                    new SettingsForm.Heading(L.T("Ce qu'ils lancent", "What they run")),
                    new SettingsForm.Toggle(L.T("Suivre les commandes des agents", "Track agent commands"), null, () => !off, v => { }),
                    new SettingsForm.Toggle(L.T("Titres précis pour Claude Code", "Precise titles for Claude Code"), null, () => !off, v => { }),
                    new SettingsForm.Toggle(L.T("Journal des commandes manquées", "Log of missed commands"), null, () => false, v => { }),
                    Agent(L.T("Ouvrir le journal", "Open the log"), null, L.T("Ouvrir", "Open")),
                    new SettingsForm.Info(L.T("Confidentialité", "Privacy"), () => L.T("Tout reste sur ce PC : rien n'est envoyé sur Internet.", "Everything stays on this PC: nothing is sent over the Internet."), () => null)],
                    L.T("Agents IA", "AI agents"), L.T("Une étape : copie le prompt, colle-le dans ton agent.", "One step: copy the prompt, paste it into your agent.")),
            };
            int sec = rs + 2 < args.Length && int.TryParse(args[rs + 2], out var n) ? n : 0;
            using var f = new SettingsForm(sections, sec)
            {
                UpdateState = () => args.Contains("--sample-update")
                    ? new UpdateStatus(L.T("Téléchargement de la version 9.9.9", "Downloading version 9.9.9"), 45, UpdateKind.Busy, "19 Mo / 42 Mo")
                    : args.Contains("--sample-uptodate") ? new UpdateStatus(L.T("BgWatch est à jour (version 2.14.0)", "BgWatch is up to date (version 2.14.0)"), 100, UpdateKind.Done) : null,
                UpdateAvailable = () => args.Contains("--sample-available") || args.Contains("--sample-update") ? "9.9.9" : null,
                UpdateClick = () => { },
            };
            f.Size = new Size((int)Math.Round(420 * f.DeviceDpi / 96.0), (int)Math.Round(640 * f.DeviceDpi / 96.0));   // la taille du panneau à cet écran
            if (args.Contains("--sample-scroll")) f.ScrollNow(2000);
            _ = f.Handle; foreach (Control cc in f.Controls) _ = cc.Handle;
            if (args.Contains("--sample-flash")) f.FlashAll();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            bmp.Save(args[rs + 1]);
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
            using var f = new PopupForm { TopMost = false, ShowInTaskbar = true };
            f.List.ShowPage(new PhonePage(pairLink, () => link.Connected, () => link.Error));
            f.Pinned = true;
            link.Changed += () => { if (f.IsHandleCreated) f.BeginInvoke(f.List.Invalidate); };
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
            using var lst = new JobListControl();
            int pw = (int)Math.Round(420 * lst.DeviceDpi / 96.0), ph = (int)Math.Round(640 * lst.DeviceDpi / 96.0);   // la taille réelle du panneau à cet écran
            lst.Size = new Size(pw, ph);
            lst.ShowPage(new PhonePage(link, () => args.Contains("--sample-off") ? [] : ["Pixel 7"], () => null));
            using var bmp = new Bitmap(pw, ph);
            lst.DrawToBitmap(bmp, new Rectangle(0, 0, pw, ph));
            bmp.Save(args[rp + 1]);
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
            if (args.Contains("--sample-claude") && r.Running.Count > 0) r = r with { Running = r.Running.Select((j, i) => i == 0 ? j with { FromClaude = true } : j).ToList() };
            if (args.Contains("--sample-empty")) r = r with { Running = [] };
            if (args.Contains("--sample-many"))
            {
                var mnow = DateTime.Now;
                string[] names = ["vite build", "npm run test:e2e", "hf download", "ffmpeg -i in.mov", "robocopy D:\\ E:\\", "dotnet publish", "docker build .", "cargo build", "pytest", "gradlew assemble", "tsc --watch", "make all"];
                r = r with { Running = names.Select((t, i) => new JobSnapshot { Cwd = args.Contains("--sample-project") ? @"C:\Dev\app" : null, Key = t, Title = t, CommandLine = t, ExeName = "x", ShellName = "PowerShell", StartedAt = mnow.AddMinutes(-(i + 1) * 3), State = JobState.Running }).ToList() };
            }
            if (args.Contains("--sample-agent"))
            {
                var ib = new AgentInbox();
                ib.Apply(new AgentEvent("start", "a1", "Claude Code", DateTime.UtcNow.AddMinutes(-4), "Refonte de la page d'accueil", "Étape 3 sur 7 : réécriture des tests", 42, null, "kit-starter"));
                r = r with { Running = r.Running.Concat(ib.Poll().Running).ToList() };
            }
            if (args.Contains("--sample-finished"))
            {
                var fnow = DateTime.Now;
                JobSnapshot F(string t, int sec, uint code, int ago) => new()
                {
                    Key = t, Title = t, CommandLine = t, ExeName = "x", ShellName = "PowerShell",
                    StartedAt = fnow.AddMinutes(-ago).AddSeconds(-sec), EndedAt = fnow.AddMinutes(-ago), ExitCode = code, State = Fmt.StateFromExit(code),
                };
                finished = [F("npm test", 42, 1, 4), F("flutter build apk", 125, 0, 6), F("python train.py", 1830, 0xC000013A, 9)];
            }
            using var list = new JobListControl { Running = r.Running, Finished = finished, Phase = 20, CardDetails = args.Contains("--sample-details") };
            if (args.Contains("--sample-update"))
            {
                list.UpdateState = new UpdateStatus(L.T("Téléchargement de la version 1.2.0", "Downloading version 1.2.0"), 45, UpdateKind.Busy, "19 Mo / 42 Mo");
                list.Pinned = true;
            }
            if (args.Contains("--sample-available")) list.UpdateAvailable = "9.9.9";
            if (args.Contains("--sample-waiting"))
                list.Waiting = [new ClaudeAttention("s1", @"C:\Dev\mon-appli", "Claude needs your permission to use Bash", "permission_prompt", DateTime.UtcNow.AddMinutes(-2))];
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
                if (args.Contains("--sample-unavailable"))
                    list.Quotas = list.Quotas.Concat(
                    [
                        QuotaReport.NotAvailable("Codex", "codex", QuotaReport.Missing),
                        QuotaReport.NotAvailable("Cursor", "cursor", QuotaReport.Planned),
                        QuotaReport.NotAvailable("Copilot", "copilot", QuotaReport.Planned),
                        QuotaReport.NotAvailable("Gemini CLI", "gemini", QuotaReport.Planned),
                    ]).ToList();
                if (args.Contains("--sample-codex"))
                    list.Quotas = list.Quotas.Append(CodexQuotaProvider.Build(new CodexLimits(now.AddMinutes(-3),
                        [new CodexWindow(12, 300, now.AddHours(3)), new CodexWindow(41, 10080, now.AddDays(2))], "Plus"), now)).ToList();
                if (args.Contains("--sample-advice"))
                    list.Quotas = list.Quotas.Select((q, i) => i == 0 ? q with { FiveHour = q.FiveHour with { Percent = 92, Estimated = false, ResetsAt = now.AddHours(2) } } : q).ToList();
                if (sample) list.Running = list.Running.Where((_, i) => i != 2).ToList(); // capture de la page web : pas plus haute qu'avant
            }
            if (args.Contains("--sample-refresh")) list.QuotaRefreshPending = true; // rendu de test : demande d'actualisation en attente
            if (args.Contains("--sample-chain") && list.Running.Count > 0)
            {
                // Rendu de test : la première tâche a une commande enchaînée et la deuxième est surveillée.
                list.Chained = new Dictionary<string, string> { [list.Running[0].Key] = "npm test" };
                if (list.Running.Count > 1) list.Watched = new HashSet<string> { list.Running[0].Key, list.Running[1].Key };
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
            if (args.Contains("--sample-theme-light")) list.ThemeChoice = ThemeMode.Light;
            if (args.Contains("--sample-theme-dark")) list.ThemeChoice = ThemeMode.Dark;
            if (args.Contains("--tab-quotas")) list.Tab = JobListControl.PanelTab.Quotas;
            if (args.Contains("--tab-tasks")) list.Tab = JobListControl.PanelTab.Tasks;
            if (args.Contains("--tab-history")) list.Tab = JobListControl.PanelTab.History;
            int fx(int v) => (int)Math.Round(v * list.DeviceDpi / 96.0);
            int rw0 = args.Contains("--fixed") ? fx(420) : 420;
            if (args.Contains("--fixed")) list.ViewportH = fx(640);
            int full = list.LayoutItems(rw0);
            int h = args.Contains("--fixed") ? fx(640) : Math.Min(full, sample ? 900 : 460); // même hauteur max que le panneau sur un petit écran
            list.Size = new Size(rw0, h);
            list.LayoutItems(rw0);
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
            int sc = Array.IndexOf(args, "--scroll");
            if (sc >= 0 && sc + 1 < args.Length && int.TryParse(args[sc + 1], out var scy)) list.ScrollNow(scy);
            using var bmp = new Bitmap(rw0, h);
            list.DrawToBitmap(bmp, new Rectangle(0, 0, rw0, h));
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
            Cwd = Environment.GetCommandLineArgs().Contains("--sample-project") ? @"C:\Dev\app" : null, Key = label, Title = cmd, Label = label, CommandLine = cmd, ExeName = "x", ShellName = shell,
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
