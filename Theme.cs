using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Microsoft.Win32;

namespace BgWatch;

internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x1f, 0x1f, 0x1f);
    public static readonly Color Card = Color.FromArgb(0x2b, 0x2b, 0x2b);
    public static readonly Color CardHover = Color.FromArgb(0x33, 0x33, 0x33);
    public static readonly Color Border = Color.FromArgb(0x3a, 0x3a, 0x3a);
    public static readonly Color Text = Color.FromArgb(0xf3, 0xf3, 0xf3);
    public static readonly Color Sub = Color.FromArgb(0xb8, 0xb8, 0xb8);
    public static readonly Color Dim = Color.FromArgb(0x8a, 0x8a, 0x8a);
    public static readonly Color Accent = Color.FromArgb(0x4c, 0xc2, 0xff);
    public static readonly Color Track = Color.FromArgb(0x45, 0x45, 0x45);
    public static readonly Color Ok = Color.FromArgb(0x6c, 0xcb, 0x5f);
    public static readonly Color Err = Color.FromArgb(0xff, 0x6b, 0x7a);
    public static readonly Color Warn = Color.FromArgb(0xfc, 0xc8, 0x3c);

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
    public override Color MenuItemSelected => Color.FromArgb(0x3a, 0x3a, 0x3a);
    public override Color MenuItemSelectedGradientBegin => Color.FromArgb(0x3a, 0x3a, 0x3a);
    public override Color MenuItemSelectedGradientEnd => Color.FromArgb(0x3a, 0x3a, 0x3a);
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Card;
    public override Color CheckBackground => Theme.Card;
    public override Color CheckSelectedBackground => Color.FromArgb(0x3a, 0x3a, 0x3a);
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
