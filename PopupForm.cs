namespace BgWatch;

/// <summary>Panneau qui s'ouvre au-dessus de la zone de notification, façon flyout Windows 11.</summary>
internal sealed class PopupForm : Form
{
    public readonly JobListControl List;
    public DateTime LastHidden { get; private set; }
    /// <summary>Épinglé : le panneau ne se ferme plus quand il perd le focus (seulement par l'icône ou l'épingle).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pinned
    {
        get => _pinned;
        set { _pinned = value; ApplyZOrder(); }
    }
    bool _pinned;

    /// <summary>Épinglé, le panneau reste au-dessus de toutes les fenêtres (réglage, activé par défaut).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool PinnedOnTop
    {
        get => _pinnedOnTop;
        set { _pinnedOnTop = value; ApplyZOrder(); }
    }
    bool _pinnedOnTop = true;

    Screen? _screen;
    public event Action? HotkeyPressed;
    const int HotkeyId = 0xB6;
    public bool HotkeyRegistered { get; private set; }

    /// <summary>Raccourci global Ctrl+Alt+B ; false s'il est déjà pris par une autre application.</summary>
    public bool SetHotkey(bool on)
    {
        if (HotkeyRegistered) { Native.UnregisterHotKey(Handle, HotkeyId); HotkeyRegistered = false; }
        if (on) HotkeyRegistered = Native.RegisterHotKey(Handle, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, (uint)Keys.B);
        return !on || HotkeyRegistered;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == HotkeyId) { HotkeyPressed?.Invoke(); return; }
        base.WndProc(ref m);
    }

    /// <summary>Sombre ou clair : réapplique les couleurs et la bordure de fenêtre.</summary>
    public void ApplyTheme()
    {
        BackColor = List.BackColor = Theme.Bg;
        if (IsHandleCreated)
        {
            int dark = Theme.IsLight ? 0 : 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }
        List.Invalidate();
    }
    readonly System.Windows.Forms.Timer _onTop = new() { Interval = 1500 };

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
        List.PageChanged += () => { if (List.Page != null) CloseSettings(); Relayout(); };

        // Une autre appli « toujours au premier plan » peut passer devant : on reprend la première place.
        _onTop.Tick += (_, _) => { if (Visible && Pinned && PinnedOnTop) ApplyZOrder(); };
        _onTop.Start();
    }

    /// <summary>
    /// Au-dessus de toutes les fenêtres quand il s'ouvre, et tant qu'il est épinglé (sauf si l'utilisateur a choisi
    /// que le panneau épinglé puisse passer derrière). Windows peut perdre l'attribut « premier plan » d'une fenêtre
    /// cachée puis réaffichée : on le réapplique explicitement.
    /// </summary>
    void ApplyZOrder()
    {
        if (!IsHandleCreated || !Visible) return;
        bool top = !Pinned || PinnedOnTop;
        Native.SetWindowPos(Handle, top ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>Diagnostic : la fenêtre est-elle vraiment marquée « premier plan » pour Windows ?</summary>
    public bool IsTopMostNow => IsHandleCreated && (Native.GetWindowLong(Handle, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0;

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            cp.ExStyle |= 0x00000080;    // WS_EX_TOOLWINDOW : pas dans Alt+Tab
            cp.ExStyle |= 0x00000008;    // WS_EX_TOPMOST dès la création
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2, dark = Theme.IsLight ? 0 : 1;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); // coins arrondis
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));  // mode sombre
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // Une boîte de dialogue ou la fenêtre de mise à jour de BgWatch passe devant : le panneau reste.
        var fg = Native.GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != Handle && Native.GetWindowThreadProcessId(fg, out uint pid) != 0 && pid == (uint)Environment.ProcessId) return;
        if (!Pinned) HidePopup();
    }

    SettingsForm? _settings;

    /// <summary>Les réglages prennent la place de la liste, dans le même panneau.</summary>
    public void ShowSettings(SettingsForm s)
    {
        CloseSettings();
        List.ShowPage(null);
        _settings = s;
        s.BackRequested += CloseSettings;
        List.Visible = false;
        Controls.Add(s);
        s.BringToFront();
        Relayout();
        s.Focus();
    }

    public void CloseSettings()
    {
        if (_settings is not { } s) return;
        _settings = null;
        Controls.Remove(s);
        s.Dispose();
        List.Visible = true;
        Relayout();
        List.Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_settings is { } st) { st.KeyDownFromHost(e); if (e.Handled) return; }
        if (e.KeyCode == Keys.Escape && _settings == null && List.Page != null) { List.ShowPage(null); e.Handled = e.SuppressKeyPress = true; return; }
        if (e.KeyCode == Keys.Escape && List.ConsumeEscape()) { e.Handled = e.SuppressKeyPress = true; return; }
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
        List.ShowPage(null); // à la prochaine ouverture : le panneau, pas la page
        CloseSettings();
    }

    public void Relayout()
    {
        int w = S(420);
        int maxH = Math.Min(S(640), (_screen ?? Screen.PrimaryScreen!).WorkingArea.Height - S(40));
        List.ViewportH = Math.Min(S(640), maxH);   // le panneau a la taille fixe du design : 420 x 640
        if (List.Page == null && _settings == null) List.LayoutItems(w);
        var size = new Size(w, List.ViewportH);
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
        // Toujours devant, quelle que soit la fenêtre derrière, et avec le focus (le clic sur l'icône nous y autorise).
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_SHOWWINDOW);
        Activate();
        Native.SetForegroundWindow(Handle);
        if (Pinned && !PinnedOnTop) ApplyZOrder(); // il s'ouvre devant, puis redevient une fenêtre normale
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _onTop.Dispose();
        base.Dispose(disposing);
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
