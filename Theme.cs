using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Microsoft.Win32;

namespace BgWatch;

public enum ThemeMode { Auto, Dark, Light }

/// <summary>Couleurs de l'interface, sombres ou claires. « Auto » suit le thème des applications de Windows.</summary>
internal static class Theme
{
    public static bool IsLight { get; private set; }

    /// <summary>Applique le mode choisi ; renvoie vrai si l'apparence a changé (il faut redessiner).</summary>
    public static bool Apply(ThemeMode mode)
    {
        bool light = mode switch { ThemeMode.Light => true, ThemeMode.Dark => false, _ => AppsUseLight() };
        if (light == IsLight) return false;
        IsLight = light;
        return true;
    }

    static Color C(int dark, int light) => Color.FromArgb(IsLight ? light >> 16 & 255 : dark >> 16 & 255,
        IsLight ? light >> 8 & 255 : dark >> 8 & 255, IsLight ? light & 255 : dark & 255);

    public static Color Bg => C(0x0c1015, 0xf4f6f9);
    public static Color Card => C(0x141a22, 0xffffff);
    public static Color CardHover => C(0x1b232d, 0xe8edf4);
    public static Color Row => C(0x10161d, 0xfafbfd);
    public static Color Border => C(0x263040, 0xd9e0ea);
    public static Color MenuHover => C(0x1b232d, 0xe8edf4);
    public static Color Text => C(0xedf1f7, 0x121821);
    public static Color Sub => C(0xa3afbf, 0x4b5767);
    public static Color Dim => C(0x7c8898, 0x5f6b7b);
    public static Color Accent => C(0x7aa7ff, 0x2f5fd0);
    public static Color OnAccent => C(0x08121f, 0xffffff);
    public static Color Track => C(0x2a3442, 0xdde3ec);
    public static Color Ok => C(0x46d39a, 0x0e7a52);
    public static Color Err => C(0xff7a85, 0xc23a47);
    public static Color Warn => C(0xf4b740, 0x8a5a00);
    public static Color WarnBg => C(0x2e2410, 0xfff1cc);
    public static Color OnWarn => C(0x2a1e00, 0xffffff);
    /// <summary>Mélange de deux couleurs : <paramref name="t"/> de <paramref name="a"/> sur le reste de <paramref name="b"/>.</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (int)Math.Round(a.R * t + b.R * (1 - t)), (int)Math.Round(a.G * t + b.G * (1 - t)), (int)Math.Round(a.B * t + b.B * (1 - t)));
    /// <summary>Fond des bandeaux d'attention (réponse attendue, conseil) : l'accent, très dilué dans le fond.</summary>
    public static Color Banner => Mix(Accent, Bg, 0.12);
    /// <summary>Contour discret (infobulle, indicateur de défilement).</summary>
    public static Color Faint(int alpha) => IsLight ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255);

    public static bool AppsUseLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static bool LightTaskbar()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }
}

/// <summary>Icône de la barre des tâches : anneau de progression, rotation si pourcentage inconnu.</summary>
internal static class IconRenderer
{
    public static Bitmap Render(int count, double? pct, int phase, bool light)
    {
        var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);
        var rect = new RectangleF(4, 4, 24, 24);
        var fg = light ? Color.FromArgb(0x1f, 0x1f, 0x1f) : Color.White;

        var accent = light ? Color.FromArgb(0x2f, 0x5f, 0xd0) : Color.FromArgb(0x7a, 0xa7, 0xff);
        var trackColor = light ? Color.FromArgb(0xb4, 0xbe, 0xcc) : Color.FromArgb(0x5a, 0x65, 0x78);
        using (var track = new Pen(trackColor, 4f)) g.DrawEllipse(track, rect);

        if (count == 0)
        {
            // Rien en cours : le logo de l'appli (anneau bleu ouvert et point au centre).
            using var arc = new Pen(accent, 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, rect, -90, 250);
            using var dot = new SolidBrush(accent);
            g.FillEllipse(dot, 12, 12, 8, 8);
            return bmp;
        }

        using (var pen = new Pen(accent, 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            if (pct is double p) g.DrawArc(pen, rect, -90, (float)Math.Max(10, p * 3.6));
            else g.DrawArc(pen, rect, phase * 40 % 360, 110);
        }

        if (count > 1)
        {
            using var f = new Font("Segoe UI", count > 9 ? 11f : 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var b = new SolidBrush(fg);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(count > 9 ? "9+" : count.ToString(), f, b, new RectangleF(0, 1, 32, 32), sf);
        }
        else
        {
            using var b = new SolidBrush(accent);
            g.FillEllipse(b, 12.5f, 12.5f, 7, 7);
        }
        return bmp;
    }
}

internal sealed class DarkMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Card;
    public override Color ImageMarginGradientBegin => Theme.Card;
    public override Color ImageMarginGradientMiddle => Theme.Card;
    public override Color ImageMarginGradientEnd => Theme.Card;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Color.Transparent;
    public override Color MenuItemSelected => Theme.MenuHover;
    public override Color MenuItemSelectedGradientBegin => Theme.MenuHover;
    public override Color MenuItemSelectedGradientEnd => Theme.MenuHover;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Card;
    public override Color CheckBackground => Theme.Card;
    public override Color CheckSelectedBackground => Theme.MenuHover;
    public override Color CheckPressedBackground => Theme.Card;
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

    /// <summary>Menu au style du design : fond de carte, coins arrondis, lignes aérées, survol arrondi, séparateurs en retrait, sous-menus collés.</summary>
    public static void Style(ToolStripDropDown menu)
    {
        menu.Renderer = new DarkMenuRenderer();
        menu.Font = new Font("Segoe UI", 10f);
        menu.Padding = new Padding(6);
        if (menu is ToolStripDropDownMenu dm) { dm.ShowImageMargin = false; dm.ShowCheckMargin = dm.ShowCheckMargin; }
        Round(menu);
        StyleItems(menu.Items);
    }

    /// <summary>DWMWCP_ROUND : coins arrondis de Windows 11 (ignoré ailleurs), posés à chaque ouverture.</summary>
    static void Round(ToolStripDropDown dd)
    {
        void Apply() { int round = 2; Native.DwmSetWindowAttribute(dd.Handle, 33, ref round, sizeof(int)); }
        dd.Opened += (_, _) => Apply();
    }

    static void StyleItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem i in items)
        {
            if (i is not ToolStripMenuItem mi) continue;
            mi.ForeColor = Theme.Text;
            mi.Padding = new Padding(10, 6, 14, 6);
            if (mi.HasDropDownItems)
            {
                mi.DropDown.Renderer = new DarkMenuRenderer();
                mi.DropDown.Font = new Font("Segoe UI", 10f);
                mi.DropDown.Padding = new Padding(6);
                if (mi.DropDown is ToolStripDropDownMenu sd) sd.ShowImageMargin = false;
                Round(mi.DropDown);
                // Le sous-menu s'ouvrait loin du menu : on le recolle à son bord droit, aligné sur la ligne.
                mi.DropDownOpened += (_, _) =>
                {
                    if (mi.Owner is not ToolStripDropDown parent) return;
                    var r = mi.Bounds;
                    var dd = mi.DropDown;
                    var wa = Screen.FromControl(parent).WorkingArea;
                    var origin = parent.PointToScreen(new Point(parent.ClientRectangle.Right - 2, r.Top - dd.Padding.Top));
                    if (origin.X + dd.Width > wa.Right) origin.X = parent.Left - dd.Width + 2;   // pas la place à droite : collé à gauche
                    if (origin.Y + dd.Height > wa.Bottom) origin.Y = Math.Max(wa.Top, wa.Bottom - dd.Height);
                    dd.Location = origin;
                };
                StyleItems(mi.DropDownItems);
            }
        }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(Theme.Card);
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Border);
        using var path = Theme.RoundRect(r, 8);
        e.Graphics.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected && !e.Item.Pressed || !e.Item.Enabled) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        using var b = new SolidBrush(Theme.MenuHover);
        using var path = Theme.RoundRect(r, 6);
        e.Graphics.FillPath(b, path);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        int y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    /// <summary>Texte dessiné ici pour qu'il soit vraiment centré dans la ligne (le rendu de base le laisse trop haut).</summary>
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var item = e.Item;
        var color = item.Enabled ? Theme.Text : Theme.Dim;
        float k = item.Owner?.DeviceDpi / 96f ?? 1f;
        var rect = new Rectangle(e.TextRectangle.X, (int)Math.Round(k), e.TextRectangle.Width, item.Height);   // 1 px de plus vers le bas : les lettres de Segoe UI montent
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, rect, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Accent, Math.Max(2f, r.Height / 8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        e.Graphics.DrawLines(pen, new[]
        {
            new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
            new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
            new PointF(r.Left + r.Width * 0.80f, r.Top + r.Height * 0.30f),
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Sub;
        base.OnRenderArrow(e);
    }
}
