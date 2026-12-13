namespace BgWatch;

/// <summary>Panneau qui s'ouvre au-dessus de la zone de notification, façon flyout Windows 11.</summary>
internal sealed class PopupForm : Form
{
    public readonly JobListControl List;
    public DateTime LastHidden { get; private set; }
    /// <summary>Épinglé : le panneau ne se ferme plus quand il perd le focus (seulement par l'icône ou l'épingle).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pinned { get; set; }
    Screen? _screen;

    public PopupForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        KeyPreview = true;
        BackColor = Theme.Bg;
        Text = "BgWatch";
        AutoScaleMode = AutoScaleMode.None;

        // Pas de Panel AutoScroll : la liste gère son défilement elle-même, sans barres classiques.
        List = new JobListControl { Dock = DockStyle.Fill };
        Controls.Add(List);
        ClientSize = new Size(S(420), S(200));
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            cp.ExStyle |= 0x00000080;    // WS_EX_TOOLWINDOW : pas dans Alt+Tab
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2, dark = 1;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); // coins arrondis
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));  // mode sombre
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!Pinned) HidePopup();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape && !Pinned) HidePopup();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    void HidePopup()
    {
        if (!Visible) return;
        Hide();
        LastHidden = DateTime.Now;
    }

    public void Relayout()
    {
        int w = S(420);
        int maxH = Math.Min(S(640), (_screen ?? Screen.PrimaryScreen!).WorkingArea.Height - S(40));
        int h = List.LayoutItems(w);
        var size = new Size(w, Math.Min(h, maxH));
        if (ClientSize != size)
        {
            ClientSize = size;
            if (Visible) Position();
        }
        List.ClampScroll();
        List.Invalidate();
    }

    public void ShowNearTray()
    {
        _screen = Screen.FromPoint(Cursor.Position);
        Relayout();
        Position();
        Show();
        Activate();
    }

    void Position()
    {
        var scr = _screen ?? Screen.PrimaryScreen!;
        var wa = scr.WorkingArea;
        var b = scr.Bounds;
        int m = S(12);
        int x = wa.Right - Width - m, y = wa.Bottom - Height - m;
        if (wa.Top > b.Top) y = wa.Top + m;          // barre des tâches en haut
        else if (wa.Left > b.Left) x = wa.Left + m;  // à gauche
        Location = new Point(x, y);
    }
}
