using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.8 Freshness & Markdown — grades on-shelf batches (A/B/C/D), applies markdown labels (B/C),
/// and withdraws unsellable Grade D stock in single database transactions.
/// </summary>
public sealed class FreshnessMarkdownControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action _onDataMutated;
    private readonly Action<DateTime> _onRefreshed;

    private readonly Label _kpiOnShelf;
    private readonly Label _kpiGradeA;
    private readonly Label _kpiActiveLabel;
    private readonly Label _kpiGradeD;

    private readonly Label _lblFeedback;
    private readonly Label _lblRoleNote;
    private readonly DataGridView _dgv;
    private readonly Label _lblEmpty;

    public FreshnessMarkdownControl(
        CurrentUser user,
        Action onDataMutated,
        Action<DateTime> onRefreshed)
    {
        _user = user;
        _onDataMutated = onDataMutated;
        _onRefreshed = onRefreshed;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Theme.EnableDoubleBuffer(this);

        // Feedback banner (confirmation / validation / error)
        _lblFeedback = new Label
        {
            Dock = DockStyle.Top,
            Height = 32,
            Visible = false,
            Font = Theme.Secondary(8.6f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 12, 0)
        };

        // 1. Top 4 KPIs
        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 82,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.PageBg,
            Padding = new Padding(0, 0, 0, 10)
        };
        for (int i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        _kpiOnShelf = AddKpi(kpiRow, 0, "On-shelf batches", "Active batches on shelf", Theme.MainBlue);
        _kpiGradeA = AddKpi(kpiRow, 1, "Grade A batches", "Remaining share >= 60%", Theme.SuccessGreen);
        _kpiActiveLabel = AddKpi(kpiRow, 2, "Batches with active label", "Effective at reference time", Theme.MainOrange);
        _kpiGradeD = AddKpi(kpiRow, 3, "Grade D batches", "Remaining share < 10% (Withdraw)", Theme.DangerRed);

        // 2. Main Table Card
        var tableCard = Theme.MakeCard(new Padding(12));
        tableCard.Dock = DockStyle.Fill;

        var headerBar = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = Color.White };
        var lblTitle = new Label
        {
            Text = "On-shelf Batches (Ordered by Expiry Time Ascending)",
            Font = Theme.Title(11f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 2)
        };
        var btnRefresh = Theme.MakeSecondaryButton("Refresh", 86, 26);
        btnRefresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnRefresh.Click += (_, _) => RefreshData();

        var legend = Theme.MakeLegendBar(
            (Theme.SuccessGreen, "Grade A (>=60%, full price)"),
            (Theme.DarkGold, "Grade B (30–60%, L1 20% off)"),
            (Theme.MainOrange, "Grade C (10–30%, L2 40% off)"),
            (Theme.DangerRed, "Grade D (<10%, withdraw only)"));
        legend.Location = new Point(0, 27);

        _lblRoleNote = new Label
        {
            Text = "",
            AutoSize = true,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            ForeColor = Theme.AmberText,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };

        headerBar.Resize += (_, _) =>
        {
            btnRefresh.Location = new Point(headerBar.Width - btnRefresh.Width, 0);
            _lblRoleNote.Location = new Point(Math.Max(420, headerBar.Width - _lblRoleNote.Width - 4), 30);
        };
        headerBar.Controls.AddRange(new Control[] { lblTitle, btnRefresh, legend, _lblRoleNote });

        _dgv = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_dgv);
        _dgv.RowTemplate.Height = 36;
        _dgv.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "BatchNo", HeaderText = "Batch No", Width = 142 },
            new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product Name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 126 },
            new DataGridViewTextBoxColumn { Name = "BakeTime", HeaderText = "Bake Time", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "ExpiryTime", HeaderText = "Expiry Time", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "RemHours", HeaderText = "Remaining Hours", Width = 104 },
            new DataGridViewTextBoxColumn { Name = "RemShare", HeaderText = "Remaining Share", Width = 96, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Grade", HeaderText = "Grade", Width = 78 },
            new DataGridViewTextBoxColumn { Name = "OrigPrice", HeaderText = "Original Price", Width = 86, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "MdPrice", HeaderText = "Markdown Price", Width = 94, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Label", HeaderText = "Current Label", Width = 104 },
            new DataGridViewTextBoxColumn { Name = "AvailQty", HeaderText = "Available Qty", Width = 84, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewButtonColumn { Name = "ApplyMd", HeaderText = "Markdown", Width = 114, UseColumnTextForButtonValue = false, FlatStyle = FlatStyle.Flat },
            new DataGridViewButtonColumn { Name = "Withdraw", HeaderText = "Withdraw", Width = 90, UseColumnTextForButtonValue = false, FlatStyle = FlatStyle.Flat });

        _dgv.CellFormatting += OnCellFormatting;
        _dgv.CellClick += OnCellClick;

        _lblEmpty = new Label
        {
            Text = "No on-shelf batches found for the active store.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.TextMuted,
            Font = Theme.Body(10f),
            Visible = false
        };

        var bodyHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        bodyHost.Controls.Add(_dgv);
        bodyHost.Controls.Add(_lblEmpty);

        tableCard.Controls.Add(bodyHost);
        tableCard.Controls.Add(headerBar);

        Controls.Add(tableCard);
        Controls.Add(kpiRow);
        Controls.Add(_lblFeedback);
    }

    private static Label AddKpi(TableLayoutPanel parent, int col, string title, string sub, Color accent)
    {
        var card = Theme.MakeCard(new Padding(12, 8, 12, 8));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(col == 0 ? 0 : 8, 0, 0, 0);

        var bar = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0), BackColor = Color.White };

        var lblT = new Label { Text = title, Font = Theme.Secondary(8.2f, FontStyle.Bold), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(8, 2) };
        var lblV = new Label { Text = "0", Font = Theme.Title(16.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(8, 20) };
        var lblS = new Label { Text = sub, Font = Theme.Secondary(7.5f), ForeColor = accent, AutoSize = true, Location = new Point(8, 50) };

        body.Controls.AddRange(new Control[] { lblT, lblV, lblS });
        card.Controls.Add(body);
        card.Controls.Add(bar);
        parent.Controls.Add(card, col, 0);
        return lblV;
    }

    public void RefreshData()
    {
        if (_user.ActiveStoreId <= 0) return;
        try
        {
            var canAct = _user.CanApplyMarkdownOrWithdraw(_user.ActiveStoreId);
            _lblRoleNote.Text = canAct
                ? ""
                : "Read-only role: Store Manager, QC Inspector, or global role required for actions.";
            _dgv.Columns["ApplyMd"]!.Visible = canAct;
            _dgv.Columns["Withdraw"]!.Visible = canAct;

            var now = BizClock.ReferenceTime();
            var snap = FreshnessMarkdownService.GetSnapshot(_user, _user.ActiveStoreId, now);

            _kpiOnShelf.Text = snap.OnShelfCount.ToString();
            _kpiGradeA.Text = snap.GradeACount.ToString();
            _kpiActiveLabel.Text = snap.ActiveLabelCount.ToString();
            _kpiGradeD.Text = snap.GradeDCount.ToString();

            _dgv.SuspendLayout();
            _dgv.Rows.Clear();
            _lblEmpty.Visible = snap.Rows.Count == 0;
            _dgv.Visible = snap.Rows.Count > 0;

            foreach (var r in snap.Rows)
            {
                var applyText = r.CanApplyMarkdown ? "Apply markdown" : "—";
                var withdrawText = r.CanWithdraw ? "Withdraw" : "—";

                var idx = _dgv.Rows.Add(
                    r.BatchNo,
                    r.ProductName,
                    Theme.FormatDateTime(r.BakedAt),
                    Theme.FormatDateTime(r.ExpiryAt),
                    Theme.FormatHoursMinutes(r.RemainingMinutes),
                    $"{r.RemainingSharePct:0.0}%",
                    $"Grade {r.Grade}",
                    Theme.FormatPrice(r.OriginalPrice),
                    Theme.FormatPrice(r.MarkdownPrice),
                    r.CurrentLabel?.DisplayText ?? "None",
                    Theme.FormatQty(r.AvailableQty),
                    applyText,
                    withdrawText);
                _dgv.Rows[idx].Tag = r;
            }
            _dgv.ResumeLayout();

            _onRefreshed(snap.ReferenceTime);
        }
        catch (Exception ex)
        {
            ShowFeedback($"Failed to load freshness batches: {ex.Message}", isError: true);
        }
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (_dgv.Rows[e.RowIndex].Tag is not FreshnessBatchRow r) return;

        var col = _dgv.Columns[e.ColumnIndex].Name;
        if (col == "Grade")
        {
            var (bg, fg) = Theme.StatusColors(r.Grade);
            e.CellStyle!.BackColor = bg;
            e.CellStyle.ForeColor = fg;
            e.CellStyle.Font = Theme.Secondary(8.5f, FontStyle.Bold);
        }
        else if (col == "AvailQty" && r.AvailableQty <= 0m)
        {
            e.CellStyle!.BackColor = Theme.DangerSoftBg;
            e.CellStyle.ForeColor = Theme.DangerRed;
            e.CellStyle.Font = Theme.Secondary(8.5f, FontStyle.Bold);
        }
        else if (col == "Label" && r.CurrentLabel != null)
        {
            e.CellStyle!.BackColor = Theme.InfoSoftBg;
            e.CellStyle.ForeColor = Theme.MainBlue;
            e.CellStyle.Font = Theme.Secondary(8.3f, FontStyle.Bold);
        }
        else if (col == "ApplyMd")
        {
            if (r.CanApplyMarkdown)
            {
                e.CellStyle!.BackColor = Theme.MainOrange;
                e.CellStyle.ForeColor = Color.White;
                e.CellStyle.Font = Theme.Secondary(8f, FontStyle.Bold);
            }
            else
            {
                e.CellStyle!.BackColor = Theme.GraySoftBg;
                e.CellStyle.ForeColor = Theme.TextMuted;
            }
        }
        else if (col == "Withdraw")
        {
            if (r.CanWithdraw)
            {
                e.CellStyle!.BackColor = Theme.DangerRed;
                e.CellStyle.ForeColor = Color.White;
                e.CellStyle.Font = Theme.Secondary(8f, FontStyle.Bold);
            }
            else
            {
                e.CellStyle!.BackColor = Theme.GraySoftBg;
                e.CellStyle.ForeColor = Theme.TextMuted;
            }
        }
    }

    private void OnCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (_dgv.Rows[e.RowIndex].Tag is not FreshnessBatchRow row) return;

        var col = _dgv.Columns[e.ColumnIndex].Name;
        if (col == "ApplyMd")
        {
            if (!row.CanApplyMarkdown)
            {
                if (row.AvailableQty <= 0m)
                    ShowFeedback($"Batch {row.BatchNo}: Available quantity is {Theme.FormatQty(row.AvailableQty)} (zero or negative); actions are disabled.", isError: true);
                else if (row.CurrentLabel != null)
                    ShowFeedback($"Batch {row.BatchNo}: Already has an active markdown label ({row.CurrentLabel.MarkdownNo}); a second active label is not allowed.", isError: true);
                else if (row.Grade == "A")
                    ShowFeedback($"Batch {row.BatchNo}: Grade A batches are sold at full price and offer no markdown action.", isError: true);
                else if (row.Grade == "D")
                    ShowFeedback($"Batch {row.BatchNo}: Grade D batches must be withdrawn and may not be marked down.", isError: true);
                return;
            }

            try
            {
                var msg = FreshnessMarkdownService.ApplyMarkdown(_user, _user.ActiveStoreId, row.BatchId);
                ShowFeedback(msg, isError: false);
                _onDataMutated();
            }
            catch (Exception ex)
            {
                ShowFeedback(ex.Message, isError: true);
                RefreshData();
            }
        }
        else if (col == "Withdraw")
        {
            if (!row.CanWithdraw)
            {
                if (row.AvailableQty <= 0m)
                    ShowFeedback($"Batch {row.BatchNo}: Available quantity is {Theme.FormatQty(row.AvailableQty)} (zero or negative); withdrawal is disabled.", isError: true);
                else
                    ShowFeedback($"Batch {row.BatchNo}: Only Grade D batches may be withdrawn (current grade: {row.Grade}).", isError: true);
                return;
            }

            try
            {
                var msg = FreshnessMarkdownService.WithdrawBatch(_user, _user.ActiveStoreId, row.BatchId);
                ShowFeedback(msg, isError: false);
                _onDataMutated();
            }
            catch (Exception ex)
            {
                ShowFeedback(ex.Message, isError: true);
                RefreshData();
            }
        }
    }

    private void ShowFeedback(string message, bool isError)
    {
        _lblFeedback.Text = message;
        _lblFeedback.BackColor = isError ? Theme.DangerSoftBg : Theme.SuccessSoftBg;
        _lblFeedback.ForeColor = isError ? Theme.DangerRed : Theme.SuccessGreen;
        _lblFeedback.Visible = true;
    }
}
