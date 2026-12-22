using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.5 Real-time Board — read-only dashboard refreshing every 2 seconds.
/// Shows 4 KPI cards, per-oven live cards, business-date task table, attention list (max 5),
/// and daily output comparison strip.
/// </summary>
public sealed class ProductionBoardControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openTaskDetail;
    private readonly Action<int> _openExceptionDetail;
    private readonly Action _openFreshness;
    private readonly Action<DateTime> _onRefreshed;

    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly Label _lblStatusBanner;

    // 4 KPI Labels
    private readonly Label _kpiActiveVal;
    private readonly Label _kpiShiftVal;
    private readonly Label _kpiOvensVal;
    private readonly Label _kpiBehindVal;
    private readonly Label _kpiBehindHint;

    // Oven cards container
    private readonly TableLayoutPanel _ovenGrid;

    // Bottom left task table
    private readonly DataGridView _dgvTasks;
    private readonly Label _lblTaskEmpty;

    // Bottom right attention list & daily comparison
    private readonly Panel _attentionPanel;
    private readonly Label _lblLiveSummary;
    private readonly Label _lblRecordedSummary;
    private readonly Label _lblDiffValue;

    private bool _isLoading;
    private int? _selectedTaskId;

    public ProductionBoardControl(
        CurrentUser user,
        Action<int> openTaskDetail,
        Action<int> openExceptionDetail,
        Action openFreshness,
        Action<DateTime> onRefreshed)
    {
        _user = user;
        _openTaskDetail = openTaskDetail;
        _openExceptionDetail = openExceptionDetail;
        _openFreshness = openFreshness;
        _onRefreshed = onRefreshed;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Theme.EnableDoubleBuffer(this);

        // Error/Notice banner (hidden unless error)
        _lblStatusBanner = new Label
        {
            Dock = DockStyle.Top,
            Height = 28,
            Visible = false,
            BackColor = Theme.DangerSoftBg,
            ForeColor = Theme.DangerRed,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 10, 0)
        };

        // ---- 1. Top 4 Info Cards ----
        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 86,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.PageBg,
            Padding = new Padding(0, 0, 0, 10)
        };
        for (int i = 0; i < 4; i++)
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        (_kpiActiveVal, _) = AddKpiCard(kpiRow, 0, "Active tasks", "0", "Approved or Baking", Theme.MainBlue);
        (_kpiShiftVal, _) = AddKpiCard(kpiRow, 1, "Shift progress", "0.0%", "Reported good / Planned", Theme.SuccessGreen);
        (_kpiOvensVal, _) = AddKpiCard(kpiRow, 2, "Ovens in use", "0 / 0", "Running Baking task / Active", Theme.MainOrange);
        (_kpiBehindVal, _kpiBehindHint) = AddKpiCard(kpiRow, 3, "Behind plan", "0", "Longest delay: 0 m", Theme.DangerRed);

        // ---- 2. Active Oven Cards Row ----
        var ovenWrapper = new Panel
        {
            Dock = DockStyle.Top,
            Height = 152,
            BackColor = Theme.PageBg,
            Padding = new Padding(0, 0, 0, 10)
        };
        _ovenGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 3,
            BackColor = Theme.PageBg
        };
        ovenWrapper.Controls.Add(_ovenGrid);

        // ---- 3. Main Split Bottom Area: Left Task Table | Right Attention List + Daily Comparison ----
        var bottomSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.PageBg
        };
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65f));
        bottomSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));

        // Left: Task Table Card
        var taskCard = Theme.MakeCard(new Padding(12));
        taskCard.Dock = DockStyle.Fill;
        taskCard.Margin = new Padding(0, 0, 10, 0);

        var taskHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.White };
        var lblTaskTitle = new Label
        {
            Text = "Bake Tasks (Business Date)",
            Font = Theme.Title(11f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 4)
        };
        var legend = Theme.MakeLegendBar(
            (Theme.SuccessGreen, "Completed"),
            (Theme.MainOrange, "Baking"),
            (Theme.MainBlue, "Approved"),
            (Theme.DangerRed, "Behind plan"));
        legend.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        legend.Location = new Point(250, 5);
        taskHeader.Resize += (_, _) => legend.Location = new Point(Math.Max(200, taskHeader.Width - legend.Width), 5);
        taskHeader.Controls.AddRange(new Control[] { lblTaskTitle, legend });

        _dgvTasks = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_dgvTasks);
        _dgvTasks.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "TaskNo", HeaderText = "Task No", Width = 148 },
            new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product Name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 130 },
            new DataGridViewTextBoxColumn { Name = "Window", HeaderText = "Planned Window", Width = 112 },
            new DataGridViewTextBoxColumn { Name = "Oven", HeaderText = "Oven Code / Name", Width = 155 },
            new DataGridViewTextBoxColumn { Name = "Planned", HeaderText = "Planned Qty", Width = 86, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Good", HeaderText = "Reported Good", Width = 96, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Remaining", HeaderText = "Remaining Qty", Width = 94, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 104 });

        _dgvTasks.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_dgvTasks.Rows[e.RowIndex].Tag is not BoardTaskRow row) return;
            if (_dgvTasks.Columns[e.ColumnIndex].Name == "Status")
            {
                var (bg, fg) = Theme.StatusColors(row.IsBehindPlan ? "BEHIND PLAN" : row.StatusName);
                e.CellStyle!.BackColor = bg;
                e.CellStyle.ForeColor = fg;
                e.CellStyle.Font = Theme.Secondary(8.5f, FontStyle.Bold);
            }
        };
        _dgvTasks.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (_dgvTasks.Rows[e.RowIndex].Tag is BoardTaskRow row)
            {
                _selectedTaskId = row.TaskId;
                _openTaskDetail(row.TaskId);
            }
        };

        _lblTaskEmpty = new Label
        {
            Text = "No bake tasks scheduled for the active store on this business date.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.TextMuted,
            Font = Theme.Body(10f),
            Visible = false
        };

        var taskBody = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        taskBody.Controls.Add(_dgvTasks);
        taskBody.Controls.Add(_lblTaskEmpty);

        taskCard.Controls.Add(taskBody);
        taskCard.Controls.Add(taskHeader);

        // Right Column: Top Attention List + Bottom Daily Output Comparison
        var rightStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.PageBg,
            Margin = new Padding(0)
        };
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 62f));
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 38f));

        // Attention List Card
        var attCard = Theme.MakeCard(new Padding(12));
        attCard.Dock = DockStyle.Fill;
        attCard.Margin = new Padding(0, 0, 0, 10);

        var lblAttTitle = new Label
        {
            Text = "Attention List (Top 5 Priority)",
            Dock = DockStyle.Top,
            Height = 26,
            Font = Theme.Title(11f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };
        _attentionPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Color.White
        };
        attCard.Controls.Add(_attentionPanel);
        attCard.Controls.Add(lblAttTitle);

        // Daily Output Comparison Card
        var cmpCard = Theme.MakeCard(new Padding(12));
        cmpCard.Dock = DockStyle.Fill;

        var lblCmpTitle = new Label
        {
            Text = "Daily Output Comparison (Business Date)",
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        var cmpBody = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 0)
        };
        cmpBody.RowStyles.Add(new RowStyle(SizeType.Percent, 35f));
        cmpBody.RowStyles.Add(new RowStyle(SizeType.Percent, 35f));
        cmpBody.RowStyles.Add(new RowStyle(SizeType.Percent, 30f));

        _lblLiveSummary = MakeComparisonBox(cmpBody, 0, "Live (Non-reversed bake reports)", Theme.InfoSoftBg, Theme.DarkPurple);
        _lblRecordedSummary = MakeComparisonBox(cmpBody, 1, "Daily production summary (recorded)", Theme.SubtleBg, Theme.TextPrimary);
        _lblDiffValue = MakeComparisonBox(cmpBody, 2, "Difference (live good - summary good)", Theme.MainYellow, Theme.AmberText);

        cmpCard.Controls.Add(cmpBody);
        cmpCard.Controls.Add(lblCmpTitle);

        rightStack.Controls.Add(attCard, 0, 0);
        rightStack.Controls.Add(cmpCard, 0, 1);

        bottomSplit.Controls.Add(taskCard, 0, 0);
        bottomSplit.Controls.Add(rightStack, 1, 0);

        Controls.Add(bottomSplit);
        Controls.Add(ovenWrapper);
        Controls.Add(kpiRow);
        Controls.Add(_lblStatusBanner);

        // Auto-refresh every 2 seconds (spec 1.5)
        _refreshTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _refreshTimer.Tick += (_, _) =>
        {
            if (Visible && !_isLoading) RefreshData();
        };
        _refreshTimer.Start();

        Disposed += (_, _) => _refreshTimer.Stop();
    }

    private static (Label ValLabel, Label HintLabel) AddKpiCard(
        TableLayoutPanel parent, int col, string title, string value, string hint, Color accent)
    {
        var card = Theme.MakeCard(new Padding(12, 8, 12, 8));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(col == 0 ? 0 : 8, 0, 0, 0);

        var accentBar = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
        var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0), BackColor = Color.White };

        var lblTitle = new Label
        {
            Text = title,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(8, 2)
        };
        var lblVal = new Label
        {
            Text = value,
            Font = Theme.Title(17f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(8, 20)
        };
        var lblHint = new Label
        {
            Text = hint,
            Font = Theme.Secondary(7.8f),
            ForeColor = accent,
            AutoSize = true,
            Location = new Point(8, 52)
        };

        content.Controls.AddRange(new Control[] { lblTitle, lblVal, lblHint });
        card.Controls.Add(content);
        card.Controls.Add(accentBar);
        parent.Controls.Add(card, col, 0);
        return (lblVal, lblHint);
    }

    private static Label MakeComparisonBox(TableLayoutPanel parent, int row, string caption, Color bg, Color fg)
    {
        var p = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = bg,
            Padding = new Padding(8, 4, 8, 4),
            Margin = new Padding(0, row == 0 ? 0 : 4, 0, 0)
        };
        var cap = new Label
        {
            Text = caption,
            Dock = DockStyle.Top,
            Height = 16,
            Font = Theme.Secondary(7.8f, FontStyle.Bold),
            ForeColor = Theme.TextMuted
        };
        var val = new Label
        {
            Text = "Good: 0   Rework: 0   Waste: 0",
            Dock = DockStyle.Fill,
            Font = Theme.Body(9.2f, FontStyle.Bold),
            ForeColor = fg,
            TextAlign = ContentAlignment.MiddleLeft
        };
        p.Controls.Add(val);
        p.Controls.Add(cap);
        parent.Controls.Add(p, 0, row);
        return val;
    }

    public void RefreshData()
    {
        if (_isLoading || _user.ActiveStoreId <= 0) return;
        _isLoading = true;
        try
        {
            var now = BizClock.ReferenceTime();
            var snap = BoardService.GetBoardSnapshot(_user.ActiveStoreId, now);

            _lblStatusBanner.Visible = false;

            // 1. Update 4 KPI cards
            _kpiActiveVal.Text = snap.ActiveTasksCount.ToString();
            _kpiShiftVal.Text = $"{snap.ShiftProgressPct:0.0}%";
            _kpiOvensVal.Text = $"{snap.OvensInUse} / {snap.ActiveOvensCount}";
            _kpiBehindVal.Text = snap.BehindPlanCount.ToString();
            _kpiBehindHint.Text = snap.BehindPlanCount > 0
                ? $"Longest delay: {snap.LongestDelayMinutes} m"
                : "All tasks on schedule";
            _kpiBehindHint.ForeColor = snap.BehindPlanCount > 0 ? Theme.DangerRed : Theme.SuccessGreen;

            // 2. Render active oven cards
            RenderOvenCards(snap.OvenCards);

            // 3. Render business-date task table (preserving scroll & selection)
            RenderTaskTable(snap.Tasks);

            // 4. Render attention list
            RenderAttentionList(snap.AttentionItems);

            // 5. Render daily output comparison
            var c = snap.DailyComparison;
            _lblLiveSummary.Text =
                $"Good: {Theme.FormatQty(c.LiveGood)}    Rework: {Theme.FormatQty(c.LiveRework)}    Waste: {Theme.FormatQty(c.LiveWaste)}";
            _lblRecordedSummary.Text = c.HasSummaryRecord
                ? $"Good: {Theme.FormatQty(c.SummaryGood)}    Rework: {Theme.FormatQty(c.SummaryRework)}    Waste: {Theme.FormatQty(c.SummaryWaste)}"
                : "No summary record for today (Good: 0   Rework: 0   Waste: 0)";
            var diffSign = c.GoodDifference > 0 ? "+" : "";
            _lblDiffValue.Text = $"{diffSign}{Theme.FormatQty(c.GoodDifference)} pcs";
            _lblDiffValue.ForeColor = c.GoodDifference == 0 ? Theme.SuccessGreen : Theme.DangerRed;

            _onRefreshed(snap.ReferenceTime);
        }
        catch (Exception ex)
        {
            _lblStatusBanner.Text = $"Database refresh error: {ex.Message}";
            _lblStatusBanner.Visible = true;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RenderOvenCards(List<OvenCardData> cards)
    {
        _ovenGrid.SuspendLayout();
        foreach (Control c in _ovenGrid.Controls) c.Dispose();
        _ovenGrid.Controls.Clear();
        _ovenGrid.ColumnStyles.Clear();

        if (cards.Count == 0)
        {
            _ovenGrid.ColumnCount = 1;
            _ovenGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            var empty = Theme.MakeCard();
            empty.Dock = DockStyle.Fill;
            empty.Controls.Add(new Label
            {
                Text = "No active ovens configured for this store.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.TextMuted
            });
            _ovenGrid.Controls.Add(empty, 0, 0);
            _ovenGrid.ResumeLayout();
            return;
        }

        _ovenGrid.ColumnCount = cards.Count;
        var pct = 100f / cards.Count;
        for (int i = 0; i < cards.Count; i++)
        {
            _ovenGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, pct));
            var card = BuildOvenCard(cards[i], i);
            _ovenGrid.Controls.Add(card, i, 0);
        }
        _ovenGrid.ResumeLayout();
    }

    private Panel BuildOvenCard(OvenCardData oven, int index)
    {
        var card = Theme.MakeCard(new Padding(12, 8, 12, 8));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(index == 0 ? 0 : 8, 0, 0, 0);
        card.Cursor = oven.TaskId.HasValue ? Cursors.Hand : Cursors.Default;

        void OnCardClick(object? _, EventArgs __)
        {
            if (oven.TaskId.HasValue) _openTaskDetail(oven.TaskId.Value);
        }
        card.Click += OnCardClick;

        var topRow = new Panel { Dock = DockStyle.Top, Height = 24, BackColor = Color.White };
        var lblOven = new Label
        {
            Text = $"{oven.OvenCode} · {oven.OvenName}",
            Font = Theme.Title(9.8f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 2)
        };
        var (stBg, stFg) = Theme.StatusColors(oven.StatusName);
        var badgeSt = Theme.MakeBadge(oven.StatusName, stBg, stFg);
        badgeSt.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        topRow.Controls.Add(lblOven);
        topRow.Controls.Add(badgeSt);

        Label? badgeBehind = null;
        if (oven.IsBehindPlan)
        {
            badgeBehind = Theme.MakeBadge($"Behind plan · {oven.BehindMinutes}m", Theme.DangerSoftBg, Theme.DangerRed);
            badgeBehind.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            topRow.Controls.Add(badgeBehind);
        }

        topRow.Resize += (_, _) =>
        {
            var right = topRow.Width;
            if (badgeBehind != null)
            {
                badgeBehind.Location = new Point(right - badgeBehind.Width, 2);
                right -= badgeBehind.Width + 6;
            }
            badgeSt.Location = new Point(right - badgeSt.Width, 2);
        };

        var lblTask = new Label
        {
            Text = oven.TaskId.HasValue ? $"{oven.TaskNo} — {oven.ProductName}" : "Idle (no Baking or Approved tasks)",
            Dock = DockStyle.Top,
            Height = 22,
            Font = Theme.Body(9f, oven.TaskId.HasValue ? FontStyle.Bold : FontStyle.Italic),
            ForeColor = oven.TaskId.HasValue ? Theme.TextPrimary : Theme.TextMuted,
            AutoEllipsis = true
        };

        // Metrics row
        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 2)
        };
        for (int c = 0; c < 4; c++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        AddMiniStat(metrics, 0, "Planned", oven.TaskId.HasValue ? Theme.FormatQty(oven.PlannedQty) : "—");
        AddMiniStat(metrics, 1, "Good", oven.TaskId.HasValue ? Theme.FormatQty(oven.ReportedGoodQty) : "—");
        AddMiniStat(metrics, 2, "Remaining", oven.TaskId.HasValue ? Theme.FormatQty(oven.RemainingQty) : "—");
        AddMiniStat(metrics, 3, "Elapsed", Theme.FormatElapsed(oven.ElapsedMinutes));

        // Custom Progress Bar
        var barHost = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 14,
            BackColor = Theme.GraySoftBg
        };
        var fillPct = Math.Clamp(oven.ProgressPct / 100.0, 0.0, 1.0);
        barHost.Paint += (_, e) =>
        {
            var fillW = (int)Math.Round(barHost.Width * fillPct);
            if (fillW > 0)
            {
                var fillColor = oven.IsBehindPlan ? Theme.DangerRed : (oven.StatusName == "Baking" ? Theme.MainOrange : Theme.MainBlue);
                using var br = new SolidBrush(fillColor);
                e.Graphics.FillRectangle(br, 0, 0, fillW, barHost.Height);
            }
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, barHost.Width - 1, barHost.Height - 1);
        };

        card.Controls.Add(barHost);
        card.Controls.Add(metrics);
        card.Controls.Add(lblTask);
        card.Controls.Add(topRow);

        foreach (Control child in card.Controls)
        {
            child.Click += OnCardClick;
            foreach (Control grand in child.Controls) grand.Click += OnCardClick;
        }

        return card;
    }

    private static void AddMiniStat(TableLayoutPanel parent, int col, string caption, string val)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var l1 = new Label { Text = caption, Dock = DockStyle.Top, Height = 15, Font = Theme.Secondary(7.5f), ForeColor = Theme.TextMuted };
        var l2 = new Label { Text = val, Dock = DockStyle.Fill, Font = Theme.Body(9.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
        p.Controls.Add(l2);
        p.Controls.Add(l1);
        parent.Controls.Add(p, col, 0);
    }

    private void RenderTaskTable(List<BoardTaskRow> rows)
    {
        var firstDisplayed = _dgvTasks.FirstDisplayedScrollingRowIndex;
        _dgvTasks.SuspendLayout();
        _dgvTasks.Rows.Clear();

        _lblTaskEmpty.Visible = rows.Count == 0;
        _dgvTasks.Visible = rows.Count > 0;

        int? selIndex = null;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var idx = _dgvTasks.Rows.Add(
                r.TaskNo,
                r.ProductName,
                Theme.FormatWindow(r.PlannedStart, r.PlannedEnd),
                $"{r.OvenCode} · {r.OvenName}",
                Theme.FormatQty(r.PlannedQty),
                Theme.FormatQty(r.ReportedGoodQty),
                Theme.FormatQty(r.RemainingQty),
                r.IsBehindPlan ? $"{r.StatusName} (Late {r.BehindMinutes}m)" : r.StatusName);
            _dgvTasks.Rows[idx].Tag = r;
            if (_selectedTaskId.HasValue && r.TaskId == _selectedTaskId.Value)
                selIndex = idx;
        }

        if (selIndex.HasValue)
        {
            _dgvTasks.ClearSelection();
            _dgvTasks.Rows[selIndex.Value].Selected = true;
        }
        if (firstDisplayed >= 0 && firstDisplayed < _dgvTasks.Rows.Count)
        {
            try { _dgvTasks.FirstDisplayedScrollingRowIndex = firstDisplayed; } catch { }
        }
        _dgvTasks.ResumeLayout();
    }

    private void RenderAttentionList(List<AttentionItem> items)
    {
        _attentionPanel.SuspendLayout();
        foreach (Control c in _attentionPanel.Controls) c.Dispose();
        _attentionPanel.Controls.Clear();

        if (items.Count == 0)
        {
            _attentionPanel.Controls.Add(new Label
            {
                Text = "No urgent items requiring attention.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.SuccessGreen,
                Font = Theme.Body(9.5f)
            });
            _attentionPanel.ResumeLayout();
            return;
        }

        // Add in reverse because DockStyle.Top stacks upward
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            var rowPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                BackColor = item.IsUrgent ? Theme.DangerSoftBg : Theme.AmberSoftBg,
                Padding = new Padding(10, 6, 10, 6),
                Cursor = Cursors.Hand
            };
            rowPanel.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderGray, 1);
                e.Graphics.DrawRectangle(pen, 0, 0, rowPanel.Width - 1, rowPanel.Height - 1);
            };

            var lblRef = new Label
            {
                Text = $"#{item.Rank}  {item.ReferenceNo} — {item.Reason}",
                Dock = DockStyle.Top,
                Height = 20,
                Font = Theme.Body(8.8f, FontStyle.Bold),
                ForeColor = item.IsUrgent ? Theme.DangerRed : Theme.AmberText,
                AutoEllipsis = true
            };
            var lblDetail = new Label
            {
                Text = item.DetailText,
                Dock = DockStyle.Fill,
                Font = Theme.Secondary(8f),
                ForeColor = Theme.TextPrimary,
                AutoEllipsis = true
            };

            void OnClick(object? _, EventArgs __)
            {
                if (item.TargetKind == AttentionTargetKind.Task) _openTaskDetail(item.TargetId);
                else if (item.TargetKind == AttentionTargetKind.Exception) _openExceptionDetail(item.TargetId);
                else _openFreshness();
            }

            rowPanel.Click += OnClick;
            lblRef.Click += OnClick;
            lblDetail.Click += OnClick;

            rowPanel.Controls.Add(lblDetail);
            rowPanel.Controls.Add(lblRef);

            var spacer = new Panel { Dock = DockStyle.Top, Height = 6, BackColor = Color.White };
            _attentionPanel.Controls.Add(spacer);
            _attentionPanel.Controls.Add(rowPanel);
        }

        _attentionPanel.ResumeLayout();
    }
}
