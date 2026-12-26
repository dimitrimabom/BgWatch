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
            Form f = args[rd + 2].StartsWith("pair")
                ? new PairForm("https://example.org/BgWatch-Android.apk", "bgwatch://pair?x=1234567890abcdef1234567890abcdef", () => args.Contains("--sample-connected") ? ["Pixel 9"] : [], () => null) { Step = args[rd + 2] == "pair1" ? 1 : 0 }
                : new UpdateDialog(new Version(9, 9, 9), DateTime.Now, "2.22.1", "· Le téléphone montre ce qui tourne en direct.\r\n· Un nouveau réglage « Montrer ce qui tourne sur le téléphone ».\r\n· Jamais la ligne de commande ni une conversation.", false);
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
            int tab = args.Contains("--tab2") ? 1 : 0;
            string[] plans = ["Free", "Pro", "Max 5x", "Max 20x", "Team", "Enterprise"];
            SettingsForm.Row Agent(string title, string? d, string label) => new SettingsForm.Button(title, d, label, () => { });
            var sections = new SettingsForm.Section[]
            {
                new(L.T("Général", "General"), "\uE713", [
                    new SettingsForm.Heading(L.T("Démarrage et mises à jour", "Startup and updates")),
                    new SettingsForm.Toggle(L.T("Lancer BgWatch au démarrage de Windows", "Start BgWatch with Windows"), L.T("L'icône apparaît dans la barre des tâches dès l'ouverture de votre session", "The icon appears in the taskbar as soon as you sign in"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Installer les mises à jour automatiquement", "Install updates automatically"), L.T("Désactivé : un bouton ⬇ apparaît dans le panneau et vous choisissez quand installer", "Off: a ⬇ button appears in the panel and you choose when to install"), () => a, v => a = v),
                    new SettingsForm.Heading(L.T("Apparence", "Appearance")),
                    new SettingsForm.Choice(L.T("Thème", "Theme"), L.T("« Comme Windows » suit le mode clair ou sombre de votre système", "“Like Windows” follows your system's light or dark mode"), [L.T("Comme Windows", "Like Windows"), L.T("Sombre", "Dark"), L.T("Clair", "Light")], () => t, v => t = v),
                    new SettingsForm.Heading(L.T("Aide", "Help")),
                    Agent(L.T("Signaler un problème", "Report a problem"), L.T("Ouvre une issue GitHub, avec la version déjà remplie", "Opens a GitHub issue with the version prefilled"), L.T("Signaler", "Report")),
                    Agent(L.T("Nouveautés", "What's new"), L.T("Ce que change chaque version", "What each version changes"), L.T("Voir", "View"))],
                    L.T("Application", "Application"), L.T("Démarrage, apparence, mises à jour et aide.", "Startup, appearance, updates and help.")),
                new(L.T("Panneau", "Panel"), "\uE8A1", [
                    new SettingsForm.Heading(L.T("Fenêtre", "Window")),
                    new SettingsForm.Toggle(L.T("Garder le panneau au-dessus des autres fenêtres", "Keep the panel above other windows"), L.T("Quand il est épinglé. Sinon il reste ouvert mais peut passer derrière", "When pinned. Otherwise it stays open but can go behind"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Raccourci clavier Ctrl+Alt+B", "Keyboard shortcut Ctrl+Alt+B"), L.T("Ouvre ou ferme le panneau depuis n'importe où", "Opens or closes the panel from anywhere"), () => a, v => a = v),
                    new SettingsForm.Heading(L.T("Tâches en cours", "Running tasks")),
                    new SettingsForm.Toggle(L.T("Regrouper par projet", "Group by project"), L.T("Un intitulé par projet quand plusieurs projets tournent en même temps", "One heading per project when several projects run at once"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Afficher le détail technique sous chaque tâche", "Show technical detail under each task"), L.T("CPU, mémoire et programme. Dans tous les cas, ils s'affichent en survolant la tâche", "CPU, memory and program. Either way, they show when you hover the task"), () => b, v => b = v),
                    new SettingsForm.Choice(L.T("Garder une tâche terminée à l'écran pendant", "Keep a finished task on screen for"), L.T("Avant qu'elle ne passe dans l'historique", "Before it moves to the history"), ["6 s", "30 s", "2 min"], () => 0, v => { }),
                    new SettingsForm.Heading(L.T("Historique", "History")),
                    new SettingsForm.Choice(L.T("Conserver l'historique pendant", "Keep the history for"), L.T("Les tâches plus anciennes sont effacées de ce PC", "Older tasks are deleted from this PC"), [L.T("Aujourd'hui", "Today"), L.T("7 jours", "7 days"), L.T("30 jours", "30 days")], () => 1, v => { })],
                    L.T("Application", "Application"), L.T("Ce que montre la fenêtre qui s'ouvre depuis l'icône.", "What the window that opens from the icon shows.")),
                new(L.T("Tâches", "Tasks"), "\uE9D9", [
                    new SettingsForm.Heading(L.T("Agents IA", "AI agents")),
                    new SettingsForm.Toggle(L.T("Suivre les commandes lancées par les agents", "Track commands run by agents"), L.T("Ce que Claude Code et les agents compatibles exécutent en arrière-plan", "What Claude Code and compatible agents run in the background"), () => a, v => a = v),
                    new SettingsForm.Toggle(L.T("Titres précis pour Claude Code", "Precise titles for Claude Code"), L.T("Ajoute un petit « hook » : chaque commande garde sa description et son projet", "Adds a small “hook”: each command keeps its description and project"), () => a, v => a = v),
                    new SettingsForm.Heading(L.T("Autres programmes", "Other programs")),
                    new SettingsForm.Toggle(L.T("Suivre aussi les scripts sans fenêtre", "Also track scripts with no window"), L.T("Commandes lancées en tâche de fond, sans console visible", "Commands started in the background with no visible console"), () => b, v => b = v),
                    new SettingsForm.Heading(L.T("Estimations", "Estimates")),
                    Agent(L.T("Effacer les durées mémorisées", "Clear remembered durations"), L.T("BgWatch s'en sert pour estimer l'avancement (« ≈ 60 % ») des commandes qui n'en affichent pas", "BgWatch uses them to estimate progress (“≈ 60%”) for commands that show none"), L.T("Effacer", "Clear"))],
                    L.T("Surveillance", "Monitoring"), L.T("Ce que BgWatch surveille sur ce PC. Rien ne quitte votre ordinateur.", "What BgWatch watches on this PC. Nothing leaves your computer.")),
                new(L.T("Quotas", "Quotas"), "\uEC4A", [
                    new SettingsForm.Toggle(L.T("Afficher les quotas dans le panneau", "Show quotas in the panel"), L.T("Une ligne par agent, avec les jauges 5 heures et semaine", "One line per agent, with the 5-hour and weekly gauges"), () => !off, v => { }),
                    new SettingsForm.Toggle(L.T("Me prévenir quand une limite approche", "Alert me when a limit is near"), L.T("Avant la remise à zéro, ou quand une conversation devient très lourde", "Before the reset, or when a conversation gets very heavy"), () => a, v => a = v) { Enabled = () => !off },
                    new SettingsForm.Heading(L.T("Corriger les chiffres d'un agent", "Correct an agent's figures")),
                    new SettingsForm.Tabs(["Claude", "Antigravity"], () => tab, i => tab = i),
                    new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"), () => L.T("Estimation à corriger ci-dessous", "Estimate: correct it below"), () => "5 h ≈ 23 %  ·  " + L.T("semaine", "week") + " ≈ 9 %") { Visible = () => tab == 0 },
                    new SettingsForm.Stepper(L.T("Session (5 h) : % utilisé", "Session (5 h): % used"), L.T("Maj+clic sur − ou + : pas plus grand", "Shift+click on − or +: bigger steps"), () => "23 %", (d, big) => { }) { Visible = () => tab == 0 },
                    new SettingsForm.Stepper(L.T("Semaine : % utilisé", "Week: % used"), null, () => "9 %", (d, big) => { }) { Visible = () => tab == 0 },
                    new SettingsForm.Choice(L.T("Abonnement", "Plan"), L.T("Base des estimations", "Basis for estimates"), plans, () => 1, v => { }) { Visible = () => tab == 0 },
                    new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"), () => L.T("Saisissez un relevé pour avoir un %", "Enter a reading to get a %"), () => L.T("semaine", "week") + " -") { Visible = () => tab == 1 },
                    new SettingsForm.Stepper(L.T("Semaine : % restant", "Week: % left"), null, () => "80 %", (d, big) => { }) { Visible = () => tab == 1 },
                    new SettingsForm.Choice(L.T("Abonnement", "Plan"), L.T("AI Pro et AI Ultra : 5 h et semaine ; sinon la semaine", "AI Pro and AI Ultra: 5 h and week; otherwise week only"), AntigravityQuotaProvider.Plans, () => 0, v => { }) { Visible = () => tab == 1 }],
                    L.T("Surveillance", "Monitoring"), L.T("Ce qu'il reste sur chaque abonnement, à caler sur le vrai chiffre.", "What is left on each plan, to calibrate on the real figure.")),
                new(L.T("Sur ce PC", "On this PC"), "\uEA8F", [
                    new SettingsForm.Heading(L.T("Quand une tâche se termine", "When a task finishes")),
                    new SettingsForm.Toggle(L.T("Me notifier à la fin d'une tâche", "Notify me when a task finishes"), L.T("Une notification Windows, au plus une toutes les 30 s (les fins rapprochées sont groupées)", "A Windows notification, at most one every 30 s (close finishes are grouped)"), () => !off, v => { }),
                    new SettingsForm.Choice(L.T("Ignorer les tâches plus courtes que", "Ignore tasks shorter than"), L.T("Évite d'être prévenu pour une commande de quelques secondes", "Avoids alerts for a command that lasts a few seconds"), ["10 s", "30 s", "1 min", "5 min"], () => c, v => c = v) { Enabled = () => !off },
                    new SettingsForm.Heading(L.T("Agents IA", "AI agents")),
                    new SettingsForm.Toggle(L.T("Me prévenir quand un agent attend ma réponse", "Alert me when an agent is waiting for me"), L.T("Autorisation ou question en attente (nécessite l'intégration de l'agent, voir « Agents »)", "Pending permission or question (needs the agent integration, see “Agents”)"), () => a, v => a = v),
                    new SettingsForm.Heading(L.T("Règles par commande ou par projet (passent avant le reste)", "Rules per command or project (override the rest)")),
                    new SettingsForm.Choice("flutter build apk", TrayApp.RuleDesc(NotifyRules.Command), TrayApp.RuleChoices, () => 0, v => { }) { Enabled = () => !off }],
                    L.T("Alertes", "Alerts"), L.T("Quand et comment BgWatch vous prévient sur ce PC.", "When and how BgWatch alerts you on this PC.")),
                new(L.T("Téléphone", "Phone"), "\uE8EA", [
                    new SettingsForm.Heading(L.T("Connexion", "Connection")),
                    new SettingsForm.Toggle(L.T("Appli BgWatch pour Android", "BgWatch app for Android"), L.T("Sur le même Wi-Fi que ce PC, sans passer par Internet", "On the same Wi-Fi as this PC, never through the Internet"), () => !off, v => { }),
                    new SettingsForm.Info(L.T("Téléphones connectés", "Connected phones"), () => "1", () => null)],
                    L.T("Alertes", "Alerts"), L.T("Les notifications et ce qui tourne sur le PC, sur le même Wi-Fi, jamais par Internet.", "Notifications and what runs on the PC, on the same Wi-Fi, never over the Internet.")),
                new(L.T("Agents", "Agents"), "\uE99A", [
                    new SettingsForm.Heading(L.T("Brancher un agent", "Connect an agent")),
                    Agent(L.T("Copier le prompt d'installation", "Copy the install prompt"), L.T("Collez-le dans une nouvelle conversation de votre agent (Claude Code, Codex, Gemini…) : il s'installe tout seul", "Paste it into a new conversation with your agent (Claude Code, Codex, Gemini…): it sets itself up"), L.T("Copier", "Copy")),
                    new SettingsForm.Heading(L.T("Ce qu'ils annoncent", "What they announce")),
                    new SettingsForm.Toggle(L.T("Afficher ce que les agents annoncent", "Show what agents announce"), L.T("Les tâches longues, leur avancement et les attentes de réponse apparaissent dans le panneau", "Long tasks, their progress and waits for your answer show in the panel"), () => a, v => a = v),
                    new SettingsForm.Info(L.T("Dernier message reçu", "Last message received"), () => "Claude Code · " + L.T("à l'instant", "just now"), () => null),
                    Agent(L.T("Essayer avec une fausse tâche", "Try with a fake task"), L.T("Fait apparaître une tâche de démonstration dans le panneau", "Shows a demo task in the panel"), L.T("Essayer", "Try")),
                    new SettingsForm.Info(L.T("Confidentialité", "Privacy"), () => L.T("Tout reste sur ce PC : rien n'est envoyé sur Internet.", "Everything stays on this PC: nothing is sent over the Internet."), () => null)],
                    L.T("Agents IA", "AI agents"), L.T("Une seule étape : copiez le prompt et collez-le dans votre agent.", "One step: copy the prompt and paste it into your agent.")),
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
            _ = f.Handle; foreach (Control cc in f.Controls) _ = cc.Handle;
            if (args.Contains("--sample-flash")) f.FlashAll();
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
            _ = f.Handle; foreach (Control cc in f.Controls) _ = cc.Handle;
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
            if (args.Contains("--sample-claude") && r.Running.Count > 0) r = r with { Running = r.Running.Select((j, i) => i == 0 ? j with { FromClaude = true } : j).ToList() };
            if (args.Contains("--sample-empty")) r = r with { Running = [] };
            if (args.Contains("--sample-many"))
            {
                var mnow = DateTime.Now;
                string[] names = ["vite build", "npm run test:e2e", "hf download", "ffmpeg -i in.mov", "robocopy D:\\ E:\\", "dotnet publish", "docker build .", "cargo build", "pytest", "gradlew assemble", "tsc --watch", "make all"];
                r = r with { Running = names.Select((t, i) => new JobSnapshot { Key = t, Title = t, CommandLine = t, ExeName = "x", ShellName = "PowerShell", StartedAt = mnow.AddMinutes(-(i + 1) * 3), State = JobState.Running }).ToList() };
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
                if (args.Contains("--sample-monthly"))
                    list.Quotas = list.Quotas.Append(ManualMonthlyQuotaProvider.Build("Cursor", "cursor", new QuotaSnapshot("cursor", now.AddDays(-2), null, "manual",
                        [new QuotaReading("seven_day", 64, now.AddDays(11))]), now)).ToList();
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
