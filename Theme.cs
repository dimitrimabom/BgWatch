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

    public static Color Bg => C(0x1f1f1f, 0xf3f3f3);
    public static Color Card => C(0x2b2b2b, 0xffffff);
    public static Color CardHover => C(0x333333, 0xeaeaea);
    public static Color Row => C(0x262626, 0xfafafa);
    public static Color Border => C(0x3a3a3a, 0xd6d6d6);
    public static Color MenuHover => C(0x3a3a3a, 0xe5e5e5);
    public static Color Text => C(0xf3f3f3, 0x1b1b1b);
    public static Color Sub => C(0xb8b8b8, 0x4a4a4a);
    public static Color Dim => C(0x8a8a8a, 0x767676);
    public static Color Accent => C(0x4cc2ff, 0x005fb8);
    public static Color OnAccent => C(0x001a2e, 0xffffff);
    public static Color Track => C(0x454545, 0xd9d9d9);
    public static Color Ok => C(0x6ccb5f, 0x0f7b0f);
    public static Color Err => C(0xff6b7a, 0xc42b1c);
    public static Color Warn => C(0xfcc83c, 0x9d5d00);
    public static Color WarnBg => C(0x3a2c10, 0xfff4ce);
    public static Color OnWarn => C(0x2a1e00, 0xffffff);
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

        if (count == 0)
        {
            using var idle = new Pen(Color.FromArgb(light ? 140 : 170, fg), 3.2f);
            g.DrawEllipse(idle, rect);
            using var dot = new SolidBrush(Color.FromArgb(light ? 140 : 170, fg));
            g.FillEllipse(dot, 13, 13, 6, 6);
            return bmp;
        }

        using (var track = new Pen(Color.FromArgb(70, fg), 4f)) g.DrawEllipse(track, rect);
        var accent = light ? Color.FromArgb(0x00, 0x67, 0xc0) : Theme.Accent;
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

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim;
        base.OnRenderItemText(e);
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
        e.ArrowColor = Theme.Text;
        base.OnRenderArrow(e);
    }
}
