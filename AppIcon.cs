using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BgWatch;

/// <summary>Icône de l'appli (exe, installateur, raccourcis, fenêtres) : anneau de progression bleu du design sur carré sombre.</summary>
internal static class AppIcon
{
    static Icon? _icon;
    /// <summary>Bleu du design (thème sombre), fixe : l'icône ne change pas avec le thème Windows.</summary>
    static readonly Color Blue = Color.FromArgb(0x7a, 0xa7, 0xff);

    public static Icon Get()
    {
        if (_icon != null) return _icon;
        try
        {
            if (Environment.ProcessPath is string p && Icon.ExtractAssociatedIcon(p) is Icon i) return _icon = i;
        }
        catch { }
        using var bmp = RenderMark(32);
        return _icon = Icon.FromHandle(bmp.GetHicon());
    }

    public static Bitmap RenderMark(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        float s = size;

        // Carré arrondi sombre avec léger dégradé
        var bg = new RectangleF(s * 0.03f, s * 0.03f, s * 0.94f, s * 0.94f);
        using (var path = Theme.RoundRect(bg, s * 0.22f))
        using (var brush = new LinearGradientBrush(bg, Color.FromArgb(0x1b, 0x23, 0x2d), Color.FromArgb(0x0c, 0x10, 0x15), 90f))
            g.FillPath(brush, path);

        float w = Math.Max(1.6f, s * 0.11f);
        var ring = new RectangleF(s * 0.24f, s * 0.24f, s * 0.52f, s * 0.52f);
        using (var track = new Pen(Color.FromArgb(0x3a, 0x46, 0x58), w)) g.DrawEllipse(track, ring);
        using (var arc = new Pen(Blue, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, ring, -90, 250);
        float d = s * 0.14f;
        using (var dot = new SolidBrush(Blue))
            g.FillEllipse(dot, s / 2 - d / 2, s / 2 - d / 2, d, d);
        return bmp;
    }

    /// <summary>Écrit un .ico multi-tailles (PNG intégrés, format accepté depuis Windows Vista).</summary>
    public static void ExportIco(string path)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var pngs = sizes.Select(sz =>
        {
            using var b = RenderMark(sz);
            using var ms = new MemoryStream();
            b.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }).ToList();

        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((ushort)1); w.Write((ushort)32);
            w.Write(pngs[i].Length);
            w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
