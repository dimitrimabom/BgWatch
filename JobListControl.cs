using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>Liste dessinée à la main : cartes des tâches en cours + lignes des tâches terminées.</summary>
internal sealed partial class JobListControl : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Running { get; set; } = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Finished { get; set; } = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Phase { get; set; }

    /// <summary>Bandeau orange (Claude a changé) ; null = pas de bandeau.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Warning { get; set; }
    public event Action? ReportClicked;
    Rectangle _reportButton;

    /// <summary>Tâches terminées aujourd'hui (la plus récente d'abord).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Today { get; set; } = [];
    /// <summary>Tâches pour lesquelles l'utilisateur a demandé « préviens-moi quand elle finit ».</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlySet<string> Watched { get; set; } = new HashSet<string>();
    /// <summary>Les trois onglets du panneau.</summary>
    internal enum PanelTab { Tasks, Quotas, History }
    PanelTab _tab;
    /// <summary>Onglet affiché (aussi utilisé par le rendu de test).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal PanelTab Tab { get => _tab; set => _tab = value; }
    readonly Rectangle[] _tabRects = new Rectangle[3];
    /// <summary>L'historique du jour est ouvert quand l'onglet Historique est affiché.</summary>
    bool _todayExpanded => _tab == PanelTab.History;
    /// <summary>Au-delà de ce nombre de tâches (sans regroupement par projet), la liste est coupée : « Voir les N autres ».</summary>
    const int MaxShown = 5;
    bool _showAllRunning;
    int _shown;
    /// <summary>Historique du jour déplié (utilisé aussi par le rendu de test).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool TodayExpanded { get => _todayExpanded; set => _tab = value ? PanelTab.History : PanelTab.Tasks; }
    public event Action<JobSnapshot>? WatchToggled;
    /// <summary>Tâches en cours qui ont une commande enchaînée : clé, texte de la commande (2.19).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyDictionary<string, string> Chained { get; set; } = new Dictionary<string, string>();
    /// <summary>« Enchaîner une commande » (ou annuler l'enchaînement) demandé depuis le menu d'une tâche.</summary>
    public event Action<JobSnapshot>? ChainRequested;
    /// <summary>Règles de notification en vigueur (pour cocher le bon choix dans le menu d'une tâche).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<NotifyRule> NotifyRules { get; set; } = [];
    /// <summary>Choix d'une règle depuis le menu d'une tâche : type, clé, mode (null = retirer la règle).</summary>
    public event Action<string, string, NotifyMode?>? NotifyRuleChosen;
    public event Action? ClearTodayRequested;
    /// <summary>Le contenu a changé de hauteur (historique déplié/replié) : le panneau doit se redimensionner.</summary>
    public event Action? LayoutChanged;

    /// <summary>État de la mise à jour en cours (null = rien à montrer).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public UpdateStatus? UpdateState { get; set; }
    public event Action? UpdateDismissed;

    /// <summary>Version disponible mais pas encore installée (null = aucune) : le bouton de l'en-tête la signale.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? UpdateAvailable { get; set; }
    /// <summary>Clic sur le bouton de mise à jour de l'en-tête : rechercher, ou installer la version disponible.</summary>
    public event Action? UpdateClicked;

    /// <summary>Panneau épinglé : il reste affiché même quand on clique ailleurs.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pinned { get; set; }
    public event Action? PinToggled;
    Rectangle _pinButton, _gearButton, _phoneButton, _themeButton, _updateButton;
    public event Action? PhoneClicked;
    public event Action? ThemeClicked;
    /// <summary>Thème choisi (Comme Windows, Clair, Sombre) : l'icône du thème en haut du panneau le montre.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ThemeMode ThemeChoice { get; set; } = ThemeMode.Auto;
    Point _mouse = new(-1, -1);
    int _hoverSub;
    public event Action? SettingsClicked;

    /// <summary>Tâches rangées par projet (quand au moins deux projets tournent).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool GroupByProject { get; set; } = true;
    /// <summary>CPU, mémoire et programme sous chaque tâche (sinon : dans l'infobulle seulement).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool CardDetails { get; set; }
    /// <summary>Minutes sans activité avant « peut-être bloquée » ; 0 = jamais.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int StuckMinutes { get; set; } = 10;
    List<ProjectGroup> _groups = new();

    // Historique rangé (voir HistoryView) : plié/déplié en cliquant ; « flipped » inverse l'état par défaut d'une clé.
    List<HistEntry> _hist = new();
    readonly HashSet<string> _histFlipped = new();
    HistFilter _filter = new();
    /// <summary>Puces de filtre (coordonnées dessinées) : Claude, Terminal, Échecs.</summary>
    Rectangle _chipClaude, _chipTerminal, _chipFailed, _searchBox;
    /// <summary>Vrai champ de saisie (collage, sélection, IME), posé sur la ligne de filtres dessinée.</summary>
    readonly TextBox _search = new() { BorderStyle = BorderStyle.None, Visible = false, TabStop = false };

    enum Kind { Header, Tabs, TabEmpty, Waiting, Quota, Advice, Update, Warning, Empty, Card, Group, Section, Row, TodayHeader, HistFilter, HistDay, HistProject, HistMerged, HistEmpty, TodayRow, RunHead, More }
    readonly record struct Item(Kind Kind, Rectangle Rect, JobSnapshot? Job, int Index = 0);

    readonly List<Item> _items = new();
    readonly ToolTip _tip = new() { InitialDelay = 600, ReshowDelay = 200, AutoPopDelay = 15000, OwnerDraw = true };
    static readonly Font TipFont = new("Segoe UI", 8.25f);
    int _hover = -1;
    int _scrollY, _contentH;
    /// <summary>Hauteur de l'en-tête et des onglets, fixes en haut du panneau.</summary>
    int FixedTop => S(78) + S(44);
    /// <summary>Rendu de test : défile tout de suite de ce nombre de pixels.</summary>
    internal void ScrollNow(int y) { _scrollY = Math.Clamp(y, 0, MaxScroll); }
    Font? _fHeader, _fTitle, _fText, _fSmall, _fGroup, _fCard, _fPct, _fSub, _fRow;
    /// <summary>Hauteur fixe du panneau (420 x 640 du design) : le pied de page se colle en bas. 0 = hauteur du contenu.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int ViewportH { get; set; }
    int _fontDpi;

    public JobListControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        _search.PlaceholderText = L.T("Rechercher", "Search");
        _search.TextChanged += (_, _) => { _filter = _filter with { Query = _search.Text }; _scrollY = Math.Min(_scrollY, FilterTop); LayoutChanged?.Invoke(); };
        _search.GotFocus += (_, _) => Invalidate();
        _search.LostFocus += (_, _) => Invalidate();
        Controls.Add(_search);
        _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); ShowTipNow(); };
        // Infobulle sombre et compacte, assortie au panneau (au lieu du grand rectangle blanc de Windows).
        _tip.Popup += (_, e) =>
        {
            e.ToolTipSize = TipSize(_tipText ?? "");
        };
        _tip.Draw += (_, e) =>
        {
            using (var bg = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(bg, e.Bounds);
            using (var pen = new Pen(Theme.Faint(70))) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, TipFont, new Rectangle(S(8), S(5), e.Bounds.Width - S(16), e.Bounds.Height - S(10)),
                Theme.Sub, TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
        };
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    void EnsureFonts()
    {
        if (_fontDpi == DeviceDpi && _fHeader != null) return;
        _fontDpi = DeviceDpi;
        _fHeader?.Dispose(); _fTitle?.Dispose(); _fText?.Dispose(); _fSmall?.Dispose(); _fGroup?.Dispose();
        _fCard?.Dispose(); _fPct?.Dispose(); _fSub?.Dispose(); _fRow?.Dispose();
        // Polices en points : TextRenderer les met à l'échelle selon le DPI du contexte (tailles du design : 21, 14.5, 12.5 px).
        _fHeader = new Font("Segoe UI Semibold", 15f);
        _fCard = new Font("Segoe UI Semibold", 12f);      // 16 px : titre de carte
        _fPct = new Font("Segoe UI Semibold", 10.5f);     // 14 px : chiffre à droite
        _fSub = new Font("Segoe UI", 9.75f);              // 13 px : ligne de détail
        _fRow = new Font("Segoe UI Semibold", 11.25f);    // 15 px : titre de ligne d'historique
        _fTitle = new Font("Segoe UI Semibold", 10.75f);
        _fGroup = new Font("Segoe UI Semibold", 9.5f);
        _fText = new Font("Segoe UI", 9.5f);
        _fSmall = new Font("Segoe UI", 8.75f);
    }

    /// <summary>Une barre sous la tâche, sauf pour un serveur qui écoute : il tourne jusqu'à ce qu'on l'arrête.</summary>
    static bool HasBar(JobSnapshot j) => !(j.ServerUrl != null && j.Progress?.Percent == null);

    /// <summary>« Lancé par Claude » : une commande que Claude Code a démarrée (pas une tâche annoncée par un agent, qui a déjà son nom).</summary>
    static bool LaunchedByClaude(JobSnapshot j) => j.FromClaude && !j.FromAgent;

    // Carte du design : 16 px de marge, titre, barre de 6 px, ligne de détail ; 10 px d'écart avec la suivante.
    int CardHeight(JobSnapshot j) => S(HasBar(j) ? 98 : 78) + (CardDetails ? S(18) : 0) + (LaunchedByClaude(j) ? S(18) : 0) + S(10);

    public int LayoutItems(int width)
    {
        EnsureFonts();
        _items.Clear();
        // Panneau du design : lignes pleine largeur séparées par des filets, pas de cartes. Marges intérieures de 20 px.
        int w = width, y = 0;
        _items.Add(new Item(Kind.Header, new Rectangle(0, 0, w, S(78)), null));
        y += S(78);
        _items.Add(new Item(Kind.Tabs, new Rectangle(0, y, w, S(44)), null));
        y += S(44);
        bool tasks = _tab == PanelTab.Tasks;
        for (int i = 0; tasks && i < Waiting.Count; i++)
        {
            int wh = WaitingHeight(Waiting[i], w);
            _items.Add(new Item(Kind.Waiting, new Rectangle(0, y, w, wh), null, i));
            y += wh;
        }
        if (tasks && Warning != null)
        {
            int th = TextRenderer.MeasureText(Warning, _fText, new Size(w - S(48), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            int h = S(14) + th + S(10) + S(30) + S(14);
            _items.Add(new Item(Kind.Warning, new Rectangle(0, y, w, h), null));
            y += h;
        }
        if (tasks && Running.Count > 0) y += S(16);
        if (tasks && Running.Count == 0)
        {
            _items.Add(new Item(Kind.Empty, new Rectangle(0, y, w, S(132)), null));
            y += S(132);
        }
        _groups = ProjectGroups.Build(Running, Finished, StuckMinutes, DateTime.Now);
        bool grouped = GroupByProject && ProjectGroups.Worthwhile(_groups);
        bool cut = tasks && !grouped && Running.Count > MaxShown;
        _shown = Running.Count;
        if (cut)
        {
            _items.Add(new Item(Kind.RunHead, new Rectangle(0, y, w, S(38)), null));
            y += S(38);
            var flat = _groups.SelectMany(gr => gr.Jobs).OrderBy(j => j.StartedAt).ToList();
            if (!_showAllRunning) { _shown = MaxShown; flat = flat.Take(MaxShown).ToList(); }
            foreach (var j in flat)
            {
                int ch = CardHeight(j);
                _items.Add(new Item(Kind.Card, new Rectangle(0, y, w, ch), j));
                y += ch;
            }
            _items.Add(new Item(Kind.More, new Rectangle(0, y, w, S(50)), null));
            y += S(50);
        }
        for (int gi = 0; gi < (cut || !tasks ? 0 : _groups.Count); gi++)
        {
            if (grouped)
            {
                _items.Add(new Item(Kind.Group, new Rectangle(0, y, w, S(46)), null, gi)); // 8 px de plus : la carte ne colle plus au filet
                y += S(46);
            }
            foreach (var j in _groups[gi].Jobs)
            {
                int ch = CardHeight(j);
                _items.Add(new Item(Kind.Card, new Rectangle(0, y, w, ch), j));
                y += ch;
            }
        }
        if (tasks && Finished.Count > 0)
        {
            _items.Add(new Item(Kind.Section, new Rectangle(0, y, w, S(38)), null));
            y += S(38);
            foreach (var j in Finished)
            {
                _items.Add(new Item(Kind.Row, new Rectangle(0, y, w, S(65)), j));
                y += S(65);
            }
        }
        if (_tab == PanelTab.Quotas && Quotas.Count == 0)
        {
            _items.Add(new Item(Kind.TabEmpty, new Rectangle(0, y, w, S(132)), null));
            y += S(132);
        }
        if (_tab == PanelTab.Quotas && Quotas.Count > 0)
        {
            y += S(16);
            for (int qi = 0; qi < Quotas.Count; qi++)
            {
                int qh = QuotaHeight(Quotas[qi]);
                _items.Add(new Item(Kind.Quota, new Rectangle(0, y, w, qh), null, qi));
                y += qh + S(10);
            }
        }
        if (_tab == PanelTab.Quotas && ShowAdvice && QuotaAdvice.Compute(Quotas, DateTime.Now) is Advice adv)
        {
            _advice = adv;
            _items.Add(new Item(Kind.Advice, new Rectangle(0, y, w, S(52)), null));
            y += S(52);
        }
        else _advice = null;
        // Historique (design) : « Aujourd'hui », puis une ligne-carte par tâche.
        bool pill = UpdatePill() != null;
        if (_todayExpanded && Today.Count > 0)
        {
            int pad = S(20), hw = w - 2 * pad;
            y += S(14);
            _items.Add(new Item(Kind.HistFilter, new Rectangle(pad, y, hw, S(32)), null));
            y += S(32) + S(12);
            _hist = HistoryView.Build(Today, _filter, _histFlipped, DateTime.Now);
            if (_hist.Count == 0)
            {
                _items.Add(new Item(Kind.HistEmpty, new Rectangle(pad, y, hw, S(36)), null));
                y += S(36) + S(4);
            }
            for (int hi = 0; hi < _hist.Count; hi++)
            {
                var e = _hist[hi];
                switch (e.Kind)
                {
                    case HistKind.Day:
                        y += hi > 0 ? S(6) : 0;
                        _items.Add(new Item(Kind.HistDay, new Rectangle(pad, y, hw, S(22)), null, hi));
                        y += S(22) + S(8);
                        break;
                    case HistKind.Project:
                        _items.Add(new Item(Kind.HistProject, new Rectangle(pad, y, hw, S(28)), null, hi));
                        y += S(28) + S(6);
                        break;
                    default:
                        int indent = e.Child ? S(16) : 0;
                        _items.Add(new Item(e.Kind == HistKind.Merged ? Kind.HistMerged : Kind.TodayRow,
                            new Rectangle(pad + indent, y, hw - indent, S(64)), e.Job, hi));
                        y += S(64) + S(10);
                        break;
                }
            }
        }
        if (_tab == PanelTab.History && Today.Count == 0)
        {
            _items.Add(new Item(Kind.TabEmpty, new Rectangle(0, y, w, S(132)), null));
            y += S(132);
        }
        // Pied du design : une phrase sous un filet, collée en bas du panneau (et la pastille de mise à jour à droite).
        if (_tab != PanelTab.History || pill)
        {
            int fh = S(54);
            if (ViewportH > 0) y = Math.Max(y, ViewportH - fh);
            _items.Add(new Item(Kind.TodayHeader, new Rectangle(0, y, w, fh), null));
            y += fh;
        }
        _contentH = y + S(8);
        ClampScroll();
        return _contentH;
    }

    int MaxScroll => Math.Max(0, _contentH - Height);

    /// <summary>Haut de la ligne de filtres : en tapant, la liste ne défile pas plus bas (le champ reste visible).</summary>
    int FilterTop => _items.FirstOrDefault(i => i.Kind == Kind.HistFilter).Rect.Y is int y and > 0 ? Math.Max(0, y - S(8)) : int.MaxValue;

    /// <summary>Texte de la recherche (rendu de test).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string SearchText { get => _search.Text; set => _search.Text = value; }

    /// <summary>Met le curseur dans la recherche (rendu de test).</summary>
    internal void FocusSearch() => _search.Focus();

    /// <summary>Échap dans la recherche : efface d'abord la recherche, sans fermer le panneau.</summary>
    public bool ConsumeEscape()
    {
        if (!_search.Focused || _search.TextLength == 0) return false;
        _search.Clear();
        return true;
    }

    public void ClampScroll() => _scrollY = Math.Clamp(_scrollY, 0, MaxScroll);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _search.Dispose();
            _tipTimer.Dispose();
            _fHeader?.Dispose(); _fTitle?.Dispose(); _fText?.Dispose(); _fSmall?.Dispose(); _fGroup?.Dispose(); _fCard?.Dispose(); _fPct?.Dispose(); _fSub?.Dispose(); _fRow?.Dispose();
        }
        base.Dispose(disposing);
    }
}