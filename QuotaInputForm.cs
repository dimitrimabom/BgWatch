namespace BgWatch;

/// <summary>
/// Saisie du vrai quota affiché par Claude (Réglages → Utilisation) : sert de point de départ et de calibrage à l'estimation.
/// </summary>
internal sealed class QuotaInputForm : Form
{
    public QuotaSnapshot? Result { get; private set; }

    readonly NumericUpDown _five = Num(), _week = Num();
    readonly DateTimePicker _fiveReset = Picker(), _weekReset = Picker();
    readonly ComboBox _plan = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat };

    static NumericUpDown Num() => new() { Minimum = 0, Maximum = 100, DecimalPlaces = 0, Width = 70, TextAlign = HorizontalAlignment.Right };
    static DateTimePicker Picker() => new() { Format = DateTimePickerFormat.Custom, CustomFormat = L.Fr ? "ddd dd/MM  HH:mm" : "ddd MM/dd  HH:mm", Width = 150 };

    public QuotaInputForm(QuotaReport? current)
    {
        Text = L.T("Quota Claude", "Claude quota");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = new Font("Segoe UI", 9.75f);
        Icon = AppIcon.Get();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var now = DateTime.Now;
        _five.Value = (decimal)Math.Clamp(Math.Round(current?.FiveHour.Percent ?? 0), 0, 100);
        _week.Value = (decimal)Math.Clamp(Math.Round(current?.SevenDay.Percent ?? 0), 0, 100);
        _fiveReset.Value = current?.FiveHour.ResetsAt?.ToLocalTime() is DateTime f && f > now ? f : RoundUp(now.AddHours(5));
        _weekReset.Value = current?.SevenDay.ResetsAt?.ToLocalTime() is DateTime w && w > now ? w : RoundUp(now.AddDays(7));
        string[] plans = ["Pro", "Max 5x", "Max 20x", "Team", "Enterprise", "Free"];
        _plan.Items.AddRange(plans);
        _plan.SelectedIndex = Math.Max(0, Array.IndexOf(plans, current?.Plan ?? "Pro"));

        var help = new Label
        {
            AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Theme.Sub, Margin = new Padding(0, 0, 0, 12),
            Text = L.T("Recopiez les chiffres de l'application Claude (Réglages → Utilisation). BgWatch s'en sert pour convertir la consommation lue sur ce PC en pourcentage.",
                "Copy the figures from the Claude app (Settings → Usage). BgWatch uses them to turn this PC's usage into a percentage."),
        };

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
        void Row(string label, Control a, Control? b)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 12, 6) });
            grid.Controls.Add(a);
            if (b != null) grid.Controls.Add(b); else grid.Controls.Add(new Label { AutoSize = true });
        }
        Row(L.T("Session (5 h) — % utilisé", "Session (5 h) — % used"), _five, Labeled(L.T("remise à zéro", "resets"), _fiveReset));
        Row(L.T("Semaine — % utilisé", "Week — % used"), _week, Labeled(L.T("remise à zéro", "resets"), _weekReset));
        Row(L.T("Abonnement", "Plan"), _plan, null);

        var ok = new Button { Text = L.T("Enregistrer", "Save"), DialogResult = DialogResult.OK, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Theme.Accent, ForeColor = Theme.Bg };
        var cancel = new Button { Text = L.T("Annuler", "Cancel"), DialogResult = DialogResult.Cancel, AutoSize = true, FlatStyle = FlatStyle.Flat };
        ok.Click += (_, _) => Result = Build();
        AcceptButton = ok;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);

        var root = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        root.Controls.Add(help);
        root.Controls.Add(grid);
        root.Controls.Add(buttons);
        Controls.Add(root);
    }

    static Control Labeled(string text, Control c)
    {
        var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(12, 0, 0, 0) };
        p.Controls.Add(new Label { Text = text, AutoSize = true, ForeColor = Theme.Sub, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 0) });
        p.Controls.Add(c);
        return p;
    }

    static DateTime RoundUp(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind).AddHours(t.Minute > 0 ? 1 : 0);

    QuotaSnapshot Build() => new("claude", DateTime.UtcNow, (string?)_plan.SelectedItem, "manual",
    [
        new QuotaReading(QuotaEstimator.Key(QuotaKind.FiveHour), (double)_five.Value, _fiveReset.Value.ToUniversalTime()),
        new QuotaReading(QuotaEstimator.Key(QuotaKind.SevenDay), (double)_week.Value, _weekReset.Value.ToUniversalTime()),
    ]);
}
