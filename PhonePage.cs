using QRCoder;

namespace BgWatch;

/// <summary>
/// Page « Téléphone » du panneau : un seul QR code. Le lien https mène à la page de jumelage ; l'appareil photo du
/// téléphone ouvre l'appli si elle est installée (elle se jumelle toute seule), sinon la page propose de la télécharger.
/// Le code contient l'adresse du PC et la clé : il ne doit être montré qu'à soi. Affiche le téléphone dès qu'il se connecte.
/// </summary>
internal sealed class PhonePage : PanelPage
{
    readonly bool[,] _qr;
    readonly Func<IReadOnlyList<string>> _connected;
    readonly Func<string?> _error;

    public PhonePage(string pairLink, Func<IReadOnlyList<string>> connected, Func<string?> error)
    {
        _qr = Matrix(pairLink);
        _connected = connected;
        _error = error;
    }

    public override string Title => L.T("Téléphone", "Phone");
    public override string Subtitle => L.T("Voir BgWatch sur ton téléphone", "See BgWatch on your phone");

    static bool[,] Matrix(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix;
        var r = new bool[m.Count, m.Count];
        for (int y = 0; y < m.Count; y++)
            for (int x = 0; x < m.Count; x++) r[y, x] = m[y][x];
        return r;
    }

    public override void PaintBody(Graphics g, Rectangle body, JobListControl host)
    {
        int S(int px) => host.PS(px);
        using var fHead = new Font("Segoe UI Semibold", 12f);
        using var fText = new Font("Segoe UI", 10.5f);
        using var fSmall = new Font("Segoe UI", 9.75f);
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top | TextFormatFlags.HorizontalCenter;
        var phones = _connected();

        // Carte : le QR code sur fond blanc (lisible aussi en thème sombre), puis la consigne, centrées.
        int inner = body.Width - S(40);
        int size = S(220);
        string head = L.T("Scanne avec l'appareil photo de ton téléphone", "Scan with your phone's camera");
        string text = L.T("Si tu as déjà l'application, elle s'ouvre et se jumelle toute seule. Sinon, le même code te mène au téléchargement.",
                          "If you already have the app, it opens and pairs by itself. Otherwise the same code takes you to the download.");
        int hh = TextRenderer.MeasureText(g, head, fHead, new Size(inner, int.MaxValue), Wrap).Height;
        int bh = TextRenderer.MeasureText(g, text, fText, new Size(inner, int.MaxValue), Wrap).Height;
        var card = new Rectangle(body.X, body.Y, body.Width, S(24) + size + S(14) + hh + S(14) + bh + S(24));
        using (var path = Theme.RoundRect(card, S(14)))
        {
            using var fill = new SolidBrush(Theme.Card);
            g.FillPath(fill, path);
            using var pen = new Pen(Theme.Border);
            g.DrawPath(pen, path);
        }
        var qrBox = new Rectangle(card.X + (card.Width - size) / 2, card.Y + S(24), size, size);
        using (var path = Theme.RoundRect(qrBox, S(10)))
        using (var white = new SolidBrush(Color.White))
            g.FillPath(white, path);
        var smooth = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        int n = _qr.GetLength(0);
        float cell = (float)(size - S(16)) / n;
        using (var black = new SolidBrush(Color.Black))
            for (int yy = 0; yy < n; yy++)
                for (int xx = 0; xx < n; xx++)
                    if (_qr[yy, xx]) g.FillRectangle(black, qrBox.X + S(8) + xx * cell, qrBox.Y + S(8) + yy * cell, cell + 0.5f, cell + 0.5f);
        g.SmoothingMode = smooth;
        int ty = qrBox.Bottom + S(14), tx = card.X + S(20);
        TextRenderer.DrawText(g, head, fHead, new Rectangle(tx, ty, inner, hh), Theme.Text, Wrap);
        TextRenderer.DrawText(g, text, fText, new Rectangle(tx, ty + hh + S(14), inner, bh), Theme.Sub, Wrap);

        // État : un point et une phrase.
        string status; Color color;
        if (_error() is string err) { status = err; color = Theme.Err; }
        else if (phones.Count > 0) { status = L.T("Connecté : ", "Connected: ") + string.Join(", ", phones); color = Theme.Ok; }
        else { status = L.T("En attente du téléphone", "Waiting for the phone"); color = Theme.Accent; }
        int sy = card.Bottom + S(16);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, body.X, sy + S(6), S(8), S(8));
        TextRenderer.DrawText(g, status, fSmall, new Rectangle(body.X + S(18), sy, body.Width - S(18), S(20)),
            phones.Count > 0 || _error() != null ? color : Theme.Sub,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Pied, collé en bas, sous un trait.
        string foot = L.T("Tout passe par ton Wi-Fi, rien par un serveur. Tu peux aussi ouvrir l'application et appuyer sur Jumeler.",
                          "Everything goes through your Wi-Fi, nothing through a server. You can also open the app and tap Pair.");
        int fh = TextRenderer.MeasureText(g, foot, fSmall, new Size(body.Width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height;
        int fy = body.Bottom - fh - S(14);
        using (var pen = new Pen(Theme.Border, 1)) g.DrawLine(pen, body.X, fy, body.Right, fy);
        TextRenderer.DrawText(g, foot, fSmall, new Rectangle(body.X, fy + S(14), body.Width, fh), Theme.Sub,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top);
    }
}
