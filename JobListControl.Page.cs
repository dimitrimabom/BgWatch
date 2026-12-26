using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>
/// Une page qui prend la place de la liste dans le panneau (Téléphone, Réglages…) : même taille fixe, même en-tête
/// (flèche de retour, titre, épingle, réglages). Elle dessine seulement son corps, sous l'en-tête.
/// </summary>
internal abstract class PanelPage
{
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    /// <summary>Dessine le corps de la page ; les zones cliquables se déclarent avec host.AddPageHit.</summary>
    public abstract void PaintBody(Graphics g, Rectangle body, JobListControl host);
    /// <summary>Appelé quand la page se ferme (retour au panneau).</summary>
    public virtual void Closed() { }
    /// <summary>Molette (delta positif = vers le haut) : pour les pages qui défilent.</summary>
    public virtual void Wheel(int delta) { }
}

internal sealed partial class JobListControl
{
    PanelPage? _page;
    readonly List<(Rectangle Rect, Action Click)> _pageHits = new();
    Rectangle _backButton;

    /// <summary>Page affichée à la place de la liste (null = la liste).</summary>
    internal PanelPage? Page => _page;

    /// <summary>Le panneau a changé de contenu : il doit reprendre sa taille.</summary>
    public event Action? PageChanged;

    public void ShowPage(PanelPage? page)
    {
        if (_page == page) return;
        var old = _page;
        _page = page;
        _pageHits.Clear();
        _search.Visible = false;
        old?.Closed();
        PageChanged?.Invoke();
        Invalidate();
    }

    /// <summary>Déclare une zone cliquable de la page en cours de dessin.</summary>
    internal bool AddPageHit(Rectangle r, Action click)
    {
        _pageHits.Add((r, click));
        return r.Contains(_mouse);
    }

    internal int PS(int px) => S(px);

    void PaintPage(Graphics g, PanelPage page)
    {
        _pageHits.Clear();
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        int pad = S(20), bs = S(36), top = S(22);

        // En-tête : flèche, titre + sous-titre, épingle, réglages.
        _backButton = new Rectangle(pad, top, bs, bs);
        bool hb = AddPageHit(_backButton, () => ShowPage(null));
        if (hb) { using var p = Theme.RoundRect(_backButton, S(9)); using var b = new SolidBrush(Theme.CardHover); g.FillPath(b, p); }
        using (var pen = new Pen(Theme.Text, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            int ax = _backButton.X + bs / 2, ay = _backButton.Y + bs / 2;
            g.DrawLines(pen, new[] { new Point(ax + S(3), ay - S(7)), new Point(ax - S(4), ay), new Point(ax + S(3), ay + S(7)) });
        }
        _gearButton = new Rectangle(Width - pad - bs, top, bs, bs);
        _pinButton = new Rectangle(_gearButton.X - bs, top, bs, bs);
        AddPageHit(_gearButton, () => SettingsClicked?.Invoke());
        AddPageHit(_pinButton, () => PinToggled?.Invoke());
        DrawPin(g, _pinButton, _pinButton.Contains(_mouse));
        DrawGear(g, _gearButton, _gearButton.Contains(_mouse));
        int tx = _backButton.Right + S(12), tw = _pinButton.X - tx - S(4);
        using var fTitle = new Font("Segoe UI Semibold", 15f);
        TextRenderer.DrawText(g, page.Title, fTitle, new Rectangle(tx, top - S(2), tw, S(26)), Theme.Text, One);
        using var fSub = new Font("Segoe UI", 9.25f);
        TextRenderer.DrawText(g, page.Subtitle, fSub, new Rectangle(tx, top + S(24), tw, S(18)), Theme.Sub, One);

        int bodyTop = top + bs + S(16);
        page.PaintBody(g, new Rectangle(pad, bodyTop, Width - pad * 2, Height - bodyTop - S(22)), this);
    }

    bool PageMouseMove(Point p)
    {
        if (_page == null) return false;
        _mouse = p;
        bool over = _pageHits.Any(h => h.Rect.Contains(p));
        Cursor = over ? Cursors.Hand : Cursors.Default;
        Invalidate();
        return true;
    }

    bool PageClick(Point p)
    {
        if (_page == null) return false;
        foreach (var (rect, click) in _pageHits.ToArray())
            if (rect.Contains(p)) { click(); break; }
        return true;
    }
}
