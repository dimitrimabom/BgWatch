using System.Diagnostics;
using System.Text.Json;

namespace BgWatch;

/// <summary>Page « Agents » : brancher Claude Code, Codex, Gemini… sur BgWatch par le serveur MCP (2.12).</summary>
internal sealed partial class TrayApp
{
    static string McpExe => Environment.ProcessPath ?? "BgWatch.exe";

    /// <summary>Commande qui ajoute BgWatch à Claude Code, pour tous les projets de l'utilisateur.</summary>
    internal static string ClaudeAddCommand() => $"claude mcp add --scope user bgwatch -- \"{McpExe}\" {McpServer.Arg}";

    /// <summary>Configuration à coller dans les agents qui lisent un fichier de serveurs MCP (format « mcpServers »).</summary>
    internal static string McpJson() => JsonSerializer.Serialize(new
    {
        mcpServers = new { bgwatch = new { command = McpExe, args = new[] { McpServer.Arg } } },
    }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Phrase à mettre dans CLAUDE.md, AGENTS.md ou GEMINI.md : sans elle, l'agent ne pense pas à annoncer son travail.</summary>
    internal static string AgentInstruction() => L.T(
        "Quand tu lances un travail long (plus d'une minute : refonte, recherche, plan en plusieurs étapes), annonce-le à BgWatch avec l'outil bgwatch task_start, mets-le à jour avec task_update (étape en cours, pourcentage seulement s'il est réel) et termine toujours par task_end. Si tu es bloqué en attendant ma réponse, appelle needs_input.",
        "When you start long work (over a minute: refactor, research, multi-step plan), announce it to BgWatch with the bgwatch task_start tool, update it with task_update (current step, a percentage only if it is real) and always finish with task_end. If you are blocked waiting for my answer, call needs_input.");

    SettingsForm.Section AgentsSection() => new(L.T("Agents", "Agents"), "\uE99A",
    [
        new SettingsForm.Heading(L.T("Annonces des agents", "Agent announcements")),
        new SettingsForm.Toggle(L.T("Afficher ce que les agents annoncent", "Show what agents announce"),
            L.T("Les tâches longues, leur avancement et les attentes de réponse apparaissent dans le panneau", "Long tasks, their progress and waits for your answer show in the panel"),
            () => _settings.AgentsEnabled, v => { _settings.AgentsEnabled = v; _settings.Save(); }),
        new SettingsForm.Info(L.T("Dernier message reçu", "Last message received"), () =>
            _agents.LastMessageUtc is DateTime t ? $"{_agents.LastAgent} · " + JobListControl.WhenText(t.ToLocalTime())
                : L.T("Aucun pour l'instant", "None yet"), () => null),
        new SettingsForm.Button(L.T("Envoyer une annonce d'essai", "Send a test announcement"),
            L.T("Fait apparaître une tâche de démonstration dans le panneau", "Shows a demo task in the panel"),
            L.T("Essayer", "Try"), RunAgentDemo),

        new SettingsForm.Heading(L.T("Brancher un agent (une seule fois)", "Connect an agent (once)")),
        new SettingsForm.Button(L.T("Claude Code : ajouter BgWatch", "Claude Code: add BgWatch"),
            L.T("Lance la commande « claude mcp add » pour vous. Redémarrez ensuite Claude Code", "Runs the “claude mcp add” command for you. Then restart Claude Code"),
            L.T("Ajouter", "Add"), AddToClaudeCode),
        new SettingsForm.Button(L.T("Autre agent : copier la configuration", "Other agent: copy the configuration"),
            L.T("Pour Codex, Gemini, Cursor… : à coller dans leur fichier de serveurs MCP", "For Codex, Gemini, Cursor…: paste it into their MCP servers file"),
            L.T("Copier", "Copy"), () => Clipboard.SetText(McpJson())),
        new SettingsForm.Button(L.T("Copier la commande pour Claude Code", "Copy the Claude Code command"),
            L.T("Si vous préférez la lancer vous-même dans un terminal", "If you prefer to run it yourself in a terminal"),
            L.T("Copier", "Copy"), () => Clipboard.SetText(ClaudeAddCommand())),

        new SettingsForm.Heading(L.T("Apprendre à l'agent à s'en servir", "Teach the agent to use it")),
        new SettingsForm.Button(L.T("Copier la consigne pour l'agent", "Copy the instruction for the agent"),
            L.T("À coller dans CLAUDE.md, AGENTS.md ou GEMINI.md : sinon l'agent n'y pense pas de lui-même", "Paste it into CLAUDE.md, AGENTS.md or GEMINI.md: otherwise the agent will not think of it"),
            L.T("Copier", "Copy"), () => Clipboard.SetText(AgentInstruction())),
        new SettingsForm.Info(L.T("Confidentialité", "Privacy"), () =>
            L.T("Tout reste sur ce PC : le serveur n'ouvre aucune connexion et ne lit rien.", "Everything stays on this PC: the server opens no connection and reads nothing."), () => null),
    ], GroupAgents, L.T("Branchez vos agents sur BgWatch pour qu'ils y annoncent leur travail.", "Connect your agents to BgWatch so they can report their work."));

    void AddToClaudeCode()
    {
        if (MessageBox.Show(L.T("Ajouter BgWatch à Claude Code ?\n\nCela lance la commande :\n", "Add BgWatch to Claude Code?\n\nThis runs the command:\n") + ClaudeAddCommand(),
                "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        string cmd = ClaudeAddCommand();
        Task.Run(() =>
        {
            string msg;
            try
            {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /s /c \"" + cmd + "\"")
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                });
                string output = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } throw new TimeoutException(); }
                msg = p.ExitCode == 0
                    ? L.T("BgWatch est ajouté à Claude Code. Redémarrez Claude Code pour qu'il le voie.", "BgWatch is added to Claude Code. Restart Claude Code so it sees it.")
                    : L.T("Claude Code a refusé la commande :\n", "Claude Code refused the command:\n") + output.Trim();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException or InvalidOperationException)
            {
                msg = L.T("Impossible de lancer « claude ». La commande est copiée : collez-la dans un terminal.", "Could not run “claude”. The command is copied: paste it into a terminal.");
                _popup.BeginInvoke(() => Clipboard.SetText(cmd));
            }
            _popup.BeginInvoke(() => MessageBox.Show(msg, "BgWatch"));
        });
    }

    System.Windows.Forms.Timer? _demoTimer;

    /// <summary>Une tâche de démonstration (5 étapes) : montre l'effet des annonces sans avoir à brancher d'agent.</summary>
    void RunAgentDemo()
    {
        _demoTimer?.Dispose();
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
