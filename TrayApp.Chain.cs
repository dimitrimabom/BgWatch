namespace BgWatch;

/// <summary>Enchaîner : « quand ce build finit, lance ça » (2.19). Gardé en mémoire : fermer BgWatch annule les enchaînements.</summary>
internal sealed partial class TrayApp
{
    readonly Dictionary<string, ChainLink> _chains = new();

    /// <summary>Clic sur « Enchaîner une commande… » ou « Annuler l'enchaînement » dans le menu d'une tâche en cours.</summary>
    void ChainRequested(JobSnapshot job)
    {
        if (_chains.Remove(job.Key)) { PushToList(); return; }

        var form = new ChainForm(job.DisplayTitle, job.Cwd ?? "");
        if (form.ShowDialog() != DialogResult.OK) return;
        var plan = JobChain.Plan(job, form.Command, JobActions.FindGitBash());
        if (plan == null)
        {
            MessageBox.Show(L.T("Impossible d'enchaîner ici : le dossier ou le shell de cette tâche n'est pas géré.",
                "Cannot chain here: this task's folder or shell is not supported."), "BgWatch");
            return;
        }
        // La tâche a pu se terminer pendant que la fenêtre était ouverte.
        if (!_running.Any(j => j.Key == job.Key))
        {
            MessageBox.Show(L.T("Cette tâche est déjà terminée : rien n'a été enchaîné.", "This task has already finished: nothing was chained."), "BgWatch");
            return;
        }
        _chains[job.Key] = new ChainLink(plan.Command, form.When, plan);
        PushToList();
    }

    /// <summary>Une tâche vient de se terminer : lance la suite si elle était demandée et si les conditions sont réunies.</summary>
    void RunChain(JobSnapshot f)
    {
        if (!_chains.Remove(f.Key, out var c)) return;
        if (JobChain.ShouldRun(c.When, f))
        {
            JobActions.Start(c.Plan);
            Balloon(L.T("Commande enchaînée lancée", "Chained command started"), c.Command, ToolTipIcon.Info, ShowPopup);
        }
        else
            Balloon(L.T("Enchaînement annulé", "Chain cancelled"),
                (Fmt.IsInterrupted(f) ? L.T("La tâche a été interrompue : ", "The task was interrupted: ") : L.T("La tâche a échoué : ", "The task failed: ")) + c.Command + L.T(" n'a pas été lancée", " was not started"),
                ToolTipIcon.Warning, ShowPopup);
    }

    /// <summary>Une tâche a disparu sans qu'on l'ait vue finir (BgWatch relancé, processus perdu) : on oublie sa suite.</summary>
    void DropVanishedChains()
    {
        if (_chains.Count == 0) return;
        foreach (var k in _chains.Keys.Where(k => _running.All(j => j.Key != k)).ToList()) _chains.Remove(k);
    }
}

/// <summary>Fenêtre « Enchaîner une commande » : la commande à lancer et à quelle condition.</summary>
internal sealed class ChainForm : Form
{
    readonly TextBox _cmd = new();
    readonly RadioButton _ok = new(), _always = new();

    public string Command => _cmd.Text.Trim();
    public ChainWhen When => _always.Checked ? ChainWhen.Always : ChainWhen.OnSuccess;

    public ChainForm(string taskTitle, string folder)
    {
        Text = L.T("Enchaîner une commande", "Run a command next");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Bg; ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(520, 250);
        TopMost = true;

        Controls.Add(new Label
        {
            Left = 16, Top = 14, Width = 488, Height = 44, AutoSize = false,
            Text = L.T($"Quand « {taskTitle} » se termine, lancer cette commande dans le même dossier ({folder}), avec le même shell :",
                       $"When \"{taskTitle}\" finishes, run this command in the same folder ({folder}), with the same shell:"),
        });
        _cmd.SetBounds(16, 64, 488, 27);
        _cmd.BackColor = Theme.Card; _cmd.ForeColor = Theme.Text; _cmd.BorderStyle = BorderStyle.FixedSingle;
        Controls.Add(_cmd);

        _ok.Text = L.T("Seulement si elle réussit", "Only if it succeeds");
        _ok.Checked = true;
        _always.Text = L.T("Dans tous les cas (sauf si je l'arrête)", "Always (unless I stop it)");
        _ok.SetBounds(16, 100, 488, 24); _always.SetBounds(16, 126, 488, 24);
        Controls.AddRange([_ok, _always]);

        Controls.Add(new Label
        {
            Left = 16, Top = 158, Width = 488, Height = 40, AutoSize = false, ForeColor = Theme.Dim,
            Text = L.T("La commande se lance toute seule, sans nouvelle confirmation. L'enchaînement est oublié si vous fermez BgWatch.",
                       "The command starts by itself, with no further confirmation. The chain is forgotten if you close BgWatch."),
        });

        var go = new Button { Text = L.T("Enchaîner", "Chain it"), DialogResult = DialogResult.OK, Left = 300, Top = 206, Width = 100, Height = 30, FlatStyle = FlatStyle.System };
        var no = new Button { Text = L.T("Annuler", "Cancel"), DialogResult = DialogResult.Cancel, Left = 410, Top = 206, Width = 94, Height = 30, FlatStyle = FlatStyle.System };
        Controls.AddRange([go, no]);
        AcceptButton = go; CancelButton = no;
        go.Click += (_, _) => { if (Command.Length == 0) DialogResult = DialogResult.None; };
        Shown += (_, _) => _cmd.Focus();
    }
}
