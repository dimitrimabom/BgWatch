using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>
/// Fenêtre « Mise à jour disponible » : la version, ce qu'elle change (les notes de la Release), et le choix
/// entre installer maintenant ou plus tard. Le texte vient de la Release GitHub, jamais d'ailleurs.
/// </summary>
internal sealed class UpdateDialog : Form
{
    readonly CheckBox _auto;

    /// <summary>Le réglage « installer sans me demander » tel que coché dans la fenêtre.</summary>
    public bool AutoInstall => _auto.Checked;

    public UpdateDialog(Version version, DateTime? published, string current, string notes, bool autoInstall)
    {
        Text = L.T("Mise à jour de BgWatch", "BgWatch update");
        Icon = AppIcon.Get();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(560, 410);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9.5f);

        string when = published is DateTime d ? L.T($" (publiée le {d.ToLocalTime():yyyy-MM-dd})", $" (released {d.ToLocalTime():yyyy-MM-dd})") : "";
        var title = new Label
        {
            Text = L.T($"BgWatch {version.ToString(3)} est disponible{when}.", $"BgWatch {version.ToString(3)} is available{when}."),
            Left = 20, Top = 18, Width = 520, Height = 24, AutoEllipsis = true, ForeColor = Theme.Text,
            Font = new Font("Segoe UI Semibold", 10.5f),
        };
        var sub = new Label
        {
            Text = L.T($"Vous avez la version {current}.", $"You have version {current}."),
            Left = 20, Top = 44, Width = 520, Height = 20, ForeColor = Theme.Dim,
        };
        var head = new Label { Text = L.T("Nouveautés :", "What's new:"), Left = 20, Top = 78, Width = 300, Height = 20, ForeColor = Theme.Sub };
        var box = new TextBox
        {
            Left = 20, Top = 102, Width = 520, Height = 220, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Card, ForeColor = Theme.Text, TabStop = false,
            Text = notes.Length > 0 ? notes : L.T("Aucune note pour cette version.", "No notes for this version."),
        };
        box.Select(0, 0);
        _auto = new CheckBox
        {
            Text = L.T("Installer les prochaines mises à jour sans me demander", "Install future updates without asking"),
            Left = 20, Top = 338, Width = 520, Height = 24, Checked = autoInstall, ForeColor = Theme.Text,
        };
        var now = new Button
        {
            Text = L.T("Mettre à jour maintenant", "Update now"), Left = 220, Top = 366, Width = 200, Height = 32,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Theme.OnAccent, UseVisualStyleBackColor = false,
        };
        now.FlatAppearance.BorderSize = 0;
        var later = new Button
        {
            Text = L.T("Plus tard", "Later"), Left = 430, Top = 366, Width = 110, Height = 32,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Bg, ForeColor = Theme.Text, UseVisualStyleBackColor = false,
        };
        later.FlatAppearance.BorderColor = Theme.Border;
        // Fenêtre non bloquante : on ferme nous-mêmes, en gardant la réponse pour l'appelant.
        now.Click += (_, _) => { DialogResult = DialogResult.Yes; Close(); };
        later.Click += (_, _) => { DialogResult = DialogResult.No; Close(); };
        Controls.AddRange([title, sub, head, box, _auto, now, later]);
        AcceptButton = now;
        CancelButton = later;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.IsLight ? 0 : 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    /// <summary>
    /// Les notes d'une Release GitHub en texte simple : sans marques Markdown, avec des puces lisibles, bornées en longueur.
    /// </summary>
    internal static string CleanNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var t = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        t = Regex.Replace(t, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline);          // titres
        t = Regex.Replace(t, @"^\s*[-*+]\s+", "· ", RegexOptions.Multiline);               // puces
        t = Regex.Replace(t, @"\[([^\]]+)\]\([^)]*\)", "$1");                              // [texte](lien) → texte
        t = t.Replace("**", "").Replace("__", "").Replace("`", "");
        t = Regex.Replace(t, @"\n{3,}", "\n\n").Trim();
        if (t.Length > 4000) t = t[..4000].TrimEnd() + "…";
        return t.Replace("\n", "\r\n");
    }
}
