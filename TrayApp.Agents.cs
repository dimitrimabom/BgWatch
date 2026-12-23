namespace BgWatch;

/// <summary>Page « Agents » : brancher Claude Code, Codex, Gemini… sur BgWatch par le serveur MCP (2.12).</summary>
internal sealed partial class TrayApp
{
    static string McpExe => Environment.ProcessPath ?? "BgWatch.exe";

    /// <summary>Phrase que l'agent range dans ses instructions permanentes : sans elle, il ne pense pas à annoncer son travail.</summary>
    internal static string AgentInstruction() => L.T(
        "Quand tu lances un travail long (plus d'une minute : refonte, recherche, plan en plusieurs étapes), annonce-le à BgWatch avec l'outil bgwatch task_start, mets-le à jour avec task_update (étape en cours, pourcentage seulement s'il est réel) et termine toujours par task_end. Si tu es bloqué en attendant ma réponse, appelle needs_input. Si tu es Claude et que tu disposes d'un outil qui donne les limites de mon abonnement (par exemple get_usage dans l'appli de bureau), appelle bgwatch report_quota avec ses chiffres exacts au début et à la fin de chaque travail long, sans jamais les deviner.",
        "When you start long work (over a minute: refactor, research, multi-step plan), announce it to BgWatch with the bgwatch task_start tool, update it with task_update (current step, a percentage only if it is real) and always finish with task_end. If you are blocked waiting for my answer, call needs_input. If you are Claude and have a tool that returns my plan limits (for example get_usage in the desktop app), call bgwatch report_quota with its exact numbers at the start and end of each long piece of work, never guessing them.");

    /// <summary>
    /// Le prompt à coller dans une nouvelle conversation de n'importe quel agent : l'agent s'installe lui-même
    /// (serveur MCP + consigne dans ses instructions permanentes), l'utilisateur n'a rien d'autre à faire.
    /// </summary>
    internal static string InstallPrompt() => L.T(
        $"""
        Installe BgWatch pour toi, une seule fois. BgWatch est une appli Windows qui affiche dans une petite fenêtre ce que font mes agents IA.

        Étape 1. Ajoute ce serveur MCP à ta propre configuration, pour tous mes projets (portée « utilisateur » / globale), en utilisant ta méthode habituelle :
        - nom : bgwatch
        - type : stdio (local)
        - commande : {McpExe}
        - argument : {McpServer.Arg}
        (Par exemple, Claude Code : claude mcp add --scope user bgwatch -- "{McpExe}" {McpServer.Arg})

        Étape 2. Ajoute cette phrase à tes instructions permanentes globales (le fichier que tu lis à chaque conversation : CLAUDE.md, AGENTS.md, GEMINI.md…), sans effacer le reste :
        « {AgentInstruction()} »

        Étape 3. Dis-moi ce que tu as modifié, puis dis-moi de te redémarrer ou d'ouvrir une nouvelle conversation pour que le changement soit pris en compte.
        N'envoie rien sur Internet et ne touche à rien d'autre.
        """,
        $"""
        Install BgWatch for yourself, just once. BgWatch is a Windows app that shows in a small window what my AI agents are doing.

        Step 1. Add this MCP server to your own configuration, for all my projects (user / global scope), using your usual method:
        - name: bgwatch
        - type: stdio (local)
        - command: {McpExe}
        - argument: {McpServer.Arg}
        (For example, Claude Code: claude mcp add --scope user bgwatch -- "{McpExe}" {McpServer.Arg})

        Step 2. Add this sentence to your global permanent instructions (the file you read in every conversation: CLAUDE.md, AGENTS.md, GEMINI.md…), without deleting the rest:
        "{AgentInstruction()}"

        Step 3. Tell me what you changed, then tell me to restart you or open a new conversation so the change takes effect.
        Send nothing over the Internet and do not touch anything else.
        """);

    SettingsForm.Section AgentsSection() => new(L.T("Agents", "Agents"), "\uE99A",
    [
        new SettingsForm.Heading(L.T("Brancher un agent", "Connect an agent")),
        new SettingsForm.Button(L.T("Copier le prompt d'installation", "Copy the install prompt"),
            L.T("Collez-le dans une nouvelle conversation de votre agent (Claude Code, Codex, Gemini…) : il s'installe tout seul", "Paste it into a new conversation with your agent (Claude Code, Codex, Gemini…): it sets itself up"),
            L.T("Copier", "Copy"), () => Clipboard.SetText(InstallPrompt()), L.T("Copié ✓", "Copied ✓")),
        new SettingsForm.Heading(L.T("Ce qu'ils annoncent", "What they announce")),
        new SettingsForm.Toggle(L.T("Afficher ce que les agents annoncent", "Show what agents announce"),
            L.T("Les tâches longues, leur avancement et les attentes de réponse apparaissent dans le panneau", "Long tasks, their progress and waits for your answer show in the panel"),
            () => _settings.AgentsEnabled, v => { _settings.AgentsEnabled = v; _settings.Save(); }),
        new SettingsForm.Info(L.T("Dernier message reçu", "Last message received"), () =>
            _agents.LastMessageUtc is DateTime t ? $"{_agents.LastAgent} · " + JobListControl.WhenText(t.ToLocalTime())
                : L.T("Aucun pour l'instant", "None yet"), () => null),
        new SettingsForm.Button(L.T("Essayer avec une fausse tâche", "Try with a fake task"),
            L.T("Fait apparaître une tâche de démonstration dans le panneau", "Shows a demo task in the panel"),
            L.T("Essayer", "Try"), RunAgentDemo, L.T("Lancé ✓", "Started ✓")),
            new SettingsForm.Heading(L.T("Ce qu'ils lancent", "What they run")),
            new SettingsForm.Toggle(L.T("Suivre les commandes lancées par les agents", "Track commands run by agents"),
                L.T("Ce que Claude Code et les agents compatibles exécutent en arrière-plan", "What Claude Code and compatible agents run in the background"),
                () => _settings.ShowClaude, v => { _settings.ShowClaude = v; _settings.Save(); }),
            new SettingsForm.Toggle(L.T("Titres précis pour Claude Code", "Precise titles for Claude Code"),
                L.T("Ajoute un petit « hook » : chaque commande garde sa description et son projet", "Adds a small “hook”: each command keeps its description and project"),
                ClaudeHooks.IsInstalled, _ => ToggleClaudeHook()),
            new SettingsForm.Toggle(L.T("Journal des commandes manquées", "Log of missed commands"),
                L.T("Si une commande d'un agent tourne sans apparaître, BgWatch le note sur ce PC (nom du programme et du projet seulement, jamais la commande). Rien n'est envoyé.",
                    "If an agent's command runs but doesn't show up, BgWatch notes it on this PC (program and project name only, never the command). Nothing is sent."),
                () => _settings.MissedLog, v => { _settings.MissedLog = v; _settings.Save(); }),
            new SettingsForm.Button(L.T("Ouvrir le journal", "Open the log"), L.T("Le fichier claude-missed.log, à joindre à un signalement", "The claude-missed.log file, to attach to a report"),
                L.T("Ouvrir", "Open"), () =>
                {
                    try
                    {
                        if (File.Exists(MissedCommandLog.FilePath)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{MissedCommandLog.FilePath}\"");
                        else System.Diagnostics.Process.Start("explorer.exe", $"\"{Settings.Dir}\"");
                    }
                    catch (Exception ex) { Log.Error(ex); }
                }),
        new SettingsForm.Info(L.T("Confidentialité", "Privacy"), () =>
            L.T("Tout reste sur ce PC : rien n'est envoyé sur Internet.", "Everything stays on this PC: nothing is sent over the Internet."), () => null),
    ], GroupAgents, L.T("Une seule étape : copiez le prompt et collez-le dans votre agent.", "One step: copy the prompt and paste it into your agent."));

    System.Windows.Forms.Timer? _demoTimer;

    /// <summary>Une tâche de démonstration (5 étapes) : montre l'effet des annonces sans avoir à brancher d'agent.</summary>
    void RunAgentDemo()
    {
        _demoTimer?.Dispose();
        ShowPopup(); // on voit tout de suite la tâche arriver dans le panneau
        int step = 0;
        var id = "demo-" + DateTime.Now.Ticks;
        var now = () => DateTime.UtcNow;
        _agents.Apply(new AgentEvent("start", id, "Démo", now(), L.T("Tâche d'essai d'un agent", "An agent's test task"), L.T("Étape 1 sur 5", "Step 1 of 5"), 0));
        _demoTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _demoTimer.Tick += (_, _) =>
        {
            step++;
            if (step < 5) _agents.Apply(new AgentEvent("update", id, "Démo", now(), null, L.T($"Étape {step + 1} sur 5", $"Step {step + 1} of 5"), step * 20));
            else
            {
                _agents.Apply(new AgentEvent("end", id, "Démo", now(), null, L.T("Essai terminé", "Test finished"), null, "success"));
                _demoTimer!.Stop();
            }
        };
        _demoTimer.Start();
    }
}
