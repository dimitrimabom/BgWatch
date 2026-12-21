using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BgWatch;

internal sealed partial class JobListControl : Control
{
    /// <summary>
    /// Infobulle courte : une commande de Claude peut faire des dizaines de lignes et couvrirait l'écran.
    /// Au plus 4 lignes de 100 caractères ; la commande complète se copie par clic droit.
    /// </summary>
    internal static string TipText(string command)
    {
        const int MaxLines = 3, Width = 60;
        // Coupe entre les mots, à environ 60 caractères ; au plus 3 lignes.
        var wrapped = new List<string>();
        foreach (var raw in command.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            while (line.Length > Width)
            {
                int cut = line.LastIndexOf(' ', Width);
                if (cut < Width / 2) cut = Width;
                wrapped.Add(line[..cut].TrimEnd());
                line = line[cut..].TrimStart();
            }
            if (line.Length > 0) wrapped.Add(line);
        }
        if (wrapped.Count <= MaxLines) return string.Join("\n", wrapped);
        var shown = wrapped.Take(MaxLines).ToList();
        shown[^1] = (shown[^1].Length > Width - 2 ? shown[^1][..(Width - 2)] : shown[^1]) + " …";
        shown.Add(L.T("Clic droit → Copier la ligne de commande", "Right-click → Copy command line"));
        return string.Join("\n", shown);
    }

    /// <summary>La commande, puis ce que la tâche a consommé (courbes si elle tourne, chiffres si elle est finie).</summary>
    internal static string WithResources(string command, JobSnapshot j)
    {
        var res = ResourceTrack.Tip(j);
        return res.Length == 0 ? command : command + "\n\n" + res;
    }

    // ── Infobulle ────────────────────────────────────────────────────────────────────────────────────
    // Affichée À CÔTÉ du panneau (à gauche), alignée sur l'élément survolé, jamais sous le curseur :
    // une infobulle sous la souris lui « vole » le survol, disparaît, réapparaît… et clignote.
    readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 450 };
    string? _tipText;
    int _tipItem = -1;

    Size TipSize(string text)
    {
        var sz = TextRenderer.MeasureText(text, TipFont, Size.Empty, TextFormatFlags.NoPrefix);
        return new Size(sz.Width + S(16), sz.Height + S(10));
    }

    void ScheduleTip(int item, string? text)
    {
        HideTip();
        if (item < 0 || string.IsNullOrEmpty(text)) return;
        _tipItem = item;
        _tipText = text;
        _tipTimer.Start();
    }

    void ShowTipNow()
    {
        if (_tipText == null || _tipItem < 0 || _tipItem >= _items.Count || !Visible) return;
        var r = _items[_tipItem].Rect;
        r.Offset(0, -_scrollY);
        var size = TipSize(_tipText);
        var screenLeft = PointToScreen(Point.Empty).X;
        var area = Screen.FromControl(this).WorkingArea;
        // À gauche du panneau ; s'il n'y a pas la place, au-dessus de l'élément (toujours hors du curseur).
        var pos = screenLeft - size.Width - S(10) >= area.Left
            ? new Point(-size.Width - S(10), Math.Max(0, r.Top))
            : new Point(r.Left, r.Top - size.Height - S(4));
        _tip.Show(_tipText, this, pos, 15000);
    }

    void HideTip()
    {
        _tipTimer.Stop();
        _tipItem = -1;
        _tipText = null;
        _tip.Hide(this);
    }
}
