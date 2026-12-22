using System.Globalization;
using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.5 Real-time Production Board — read-only live dashboard with 2-second auto-refresh.
/// </summary>
public sealed class ProductionBoardControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openWorkOrder;
    private readonly Action<int> _openException;
    private readonly Action _goWorkOrders;
    private readonly Action _goExceptions;
    private readonly Action _onRefreshTick;

    private readonly System.Windows.Forms.Timer _timer;
    private bool _isRefreshing;
    private int _refreshCount;
    private int? _selectedLineId;
    private BoardSnapshot? _lastSnapshot;

    // Top 3 info card labels
    private readonly Label _lblLastRefresh;
    private readonly Label _lblRefreshCount;
    private readonly Label _lblNextRefresh;

    private readonly Label _lblRtGood;
    private readonly Label _lblDailySummary;
    private readonly Label _lblGoodDiff;

    private readonly Label _lblBizDate;
    private readonly Label _lblShiftInfo;
    private readonly Label _lblRtTotals;

    // Line cards strip
    private readonly TableLayoutPanel _lineCardsTable;

    // Bottom detail controls
    private readonly Label _lblSelectedLineTitle;
    private readonly DataGridView _gridReports;
    private readonly Label _lblReportFooter;
    private readonly DataGridView _gridQueue;
    private readonly DataGridView _gridExceptions;

    public ProductionBoardControl(
        CurrentUser user,
        Action<int> openWorkOrder,
        Action<int> openException,
        Action goWorkOrders,
        Action goExceptions,
        Action onRefreshTick)
    {
        _user = user;
        _openWorkOrder = openWorkOrder;
        _openException = openException;
        _goWorkOrders = goWorkOrders;
        _goExceptions = goExceptions;
        _onRefreshTick = onRefreshTick;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Font = Theme.Body();
        Theme.EnableDoubleBuffer(this);

        // Main vertical container with auto-scroll only if needed
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.PageBg
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 102)); // Top 3 cards
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));  // Visible color legend
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 224)); // Line cards
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // Detail split

        // ---- Row 0: Top 3 Information Cards ----
        var topCards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 6)
        };
        topCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        topCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34f));
        topCards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

        // Card 1: Data refresh
        var cRefresh = Theme.MakeCard(new Padding(12, 10, 12, 10));
        cRefresh.Dock = DockStyle.Fill;
        cRefresh.Margin = new Padding(0, 0, 8, 0);
        var h1 = new Label { Text = "Data refresh", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        _lblRefreshCount = new Label { Text = "Refresh #0", Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.MainBlue, AutoSize = true, Location = new Point(160, 10) };
        _lblLastRefresh = new Label { Text = "Last refresh: —", Font = Theme.Body(9f), ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(12, 38) };
        _lblNextRefresh = new Label { Text = "Next refresh: in 2s", Font = Theme.Secondary(8.5f), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(12, 62) };
        cRefresh.Controls.AddRange(new Control[] { h1, _lblRefreshCount, _lblLastRefresh, _lblNextRefresh });
        cRefresh.Resize += (_, _) => _lblRefreshCount.Location = new Point(Math.Max(120, cRefresh.Width - _lblRefreshCount.Width - 14), 10);

        // Card 2: Two output streams
        var cStreams = Theme.MakeCard(new Padding(12, 10, 12, 10));
        cStreams.Dock = DockStyle.Fill;
        cStreams.Margin = new Padding(4, 0, 4, 0);
        var h2 = new Label { Text = "Two output streams", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        _lblGoodDiff = new Label { Text = "Diff: 0", Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.MainOrange, AutoSize = true, Location = new Point(180, 10) };
        _lblRtGood = new Label { Text = "Real-time good: 0", Font = Theme.Body(9.5f, FontStyle.Bold), ForeColor = Theme.MainBlue, AutoSize = true, Location = new Point(12, 36) };
        _lblDailySummary = new Label { Text = "Daily summary G/R/S: 0 / 0 / 0", Font = Theme.Secondary(8.5f), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(12, 62) };
        cStreams.Controls.AddRange(new Control[] { h2, _lblGoodDiff, _lblRtGood, _lblDailySummary });
        cStreams.Resize += (_, _) => _lblGoodDiff.Location = new Point(Math.Max(160, cStreams.Width - _lblGoodDiff.Width - 14), 10);

        // Card 3: Shift & scope
        var cShift = Theme.MakeCard(new Padding(12, 10, 12, 10));
        cShift.Dock = DockStyle.Fill;
        cShift.Margin = new Padding(8, 0, 0, 0);
        var h3 = new Label { Text = "Shift & scope", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        _lblBizDate = new Label { Text = "—", Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.DarkGreen, AutoSize = true, Location = new Point(170, 10) };
        _lblShiftInfo = new Label { Text = "—", Font = Theme.Body(9.5f, FontStyle.Bold), ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(12, 36) };
        _lblRtTotals = new Label { Text = "Reported: 0  |  Rework: 0  |  Scrap: 0", Font = Theme.Secondary(8.5f), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(12, 62) };
        cShift.Controls.AddRange(new Control[] { h3, _lblBizDate, _lblShiftInfo, _lblRtTotals });
        cShift.Resize += (_, _) => _lblBizDate.Location = new Point(Math.Max(130, cShift.Width - _lblBizDate.Width - 14), 10);

        topCards.Controls.Add(cRefresh, 0, 0);
        topCards.Controls.Add(cStreams, 1, 0);
        topCards.Controls.Add(cShift, 2, 0);

        // ---- Row 1: Visible Color Legend ----
        var legendHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        var legend = Theme.MakeLegendBar(
            (Theme.MainBlue, "Selected line / In Production"),
            (Theme.MainOrange, "Paused / QC Pending"),
            (Theme.DangerRed, "OPEN > 120m overdue (display-only)"),
            (Theme.TextMuted, "Reversed report (excluded from totals)"));
        legend.Location = new Point(2, 2);
        legendHost.Controls.Add(legend);

        // ---- Row 2: Line Cards (L1/L2/L3 scoped) ----
        _lineCardsTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 1,
            ColumnCount = 1,
            Margin = new Padding(0, 2, 0, 8),
            BackColor = Color.Transparent
        };
        Theme.EnableDoubleBuffer(_lineCardsTable);

        // ---- Row 3: Detail Area (Left: Reports, Right: Open Queue + Line Exceptions) ----
        var detailSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        detailSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));
        detailSplit.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));

        // Left: Line Detail Reports Card
        var repCard = Theme.MakeCard(new Padding(10));
        repCard.Dock = DockStyle.Fill;
        repCard.Margin = new Padding(0, 0, 6, 0);

        var repHeader = new Panel { Dock = DockStyle.Top, Height = 32, BackColor = Color.White };
        _lblSelectedLineTitle = new Label
        {
            Text = "Line detail — Real-time reports",
            Font = Theme.Title(10.5f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(2, 5)
        };
        var btnAllWo = Theme.MakeSecondaryButton("All work orders", 122, 26);
        btnAllWo.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnAllWo.Location = new Point(repHeader.Width - 124, 2);
        btnAllWo.Click += (_, _) => _goWorkOrders();
        repHeader.Controls.AddRange(new Control[] { _lblSelectedLineTitle, btnAllWo });

        _lblReportFooter = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Text = "Real-time total: 0   Good: 0   Rework: 0   Scrap: 0",
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.DarkBlue,
            BackColor = Theme.SubtleBg,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 8, 0)
        };

        _gridReports = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_gridReports);
        _gridReports.AutoGenerateColumns = false;
        _gridReports.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Time", HeaderText = "Time", Width = 112 },
            new DataGridViewTextBoxColumn { Name = "ReportNo", HeaderText = "Report No", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "WorkOrder", HeaderText = "Work Order", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "Process", HeaderText = "Process", Width = 110 },
            new DataGridViewTextBoxColumn { Name = "Station", HeaderText = "Station", Width = 68 },
            new DataGridViewTextBoxColumn { Name = "Employee", HeaderText = "Employee", Width = 86 },
            new DataGridViewTextBoxColumn { Name = "Shift", HeaderText = "Shift", Width = 54 },
            new DataGridViewTextBoxColumn { Name = "Good", HeaderText = "Good", Width = 62 },
            new DataGridViewTextBoxColumn { Name = "Rework", HeaderText = "Rework", Width = 62 },
            new DataGridViewTextBoxColumn { Name = "Scrap", HeaderText = "Scrap", Width = 58 },
            new DataGridViewTextBoxColumn { Name = "Mark", HeaderText = "Mark", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 110 }
        );
        _gridReports.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridReports.Rows[e.RowIndex].Tag is BoardReportRow rr)
                _openWorkOrder(rr.WorkOrderId);
        };

        repCard.Controls.Add(_gridReports);
        repCard.Controls.Add(_lblReportFooter);
        repCard.Controls.Add(repHeader);

        // Right Column: Top = Open Queue, Bottom = Line Exceptions
        var rightStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(6, 0, 0, 0)
        };
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 55f));
        rightStack.RowStyles.Add(new RowStyle(SizeType.Percent, 45f));

        // Open Queue Card
        var queueCard = Theme.MakeCard(new Padding(10));
        queueCard.Dock = DockStyle.Fill;
        queueCard.Margin = new Padding(0, 0, 0, 6);
        var qHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.White };
        var lblQ = new Label { Text = "Open queue", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(2, 4) };
        qHeader.Controls.Add(lblQ);

        _gridQueue = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_gridQueue);
        _gridQueue.AutoGenerateColumns = false;
        _gridQueue.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Pos", HeaderText = "#", Width = 36 },
            new DataGridViewTextBoxColumn { Name = "OrderNo", HeaderText = "Work Order", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 92 },
            new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 100 },
            new DataGridViewTextBoxColumn { Name = "Remaining", HeaderText = "Remaining", Width = 90 }
        );
        _gridQueue.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridQueue.Rows[e.RowIndex].Tag is BoardQueueItem qi)
                _openWorkOrder(qi.WorkOrderId);
        };

        queueCard.Controls.Add(_gridQueue);
        queueCard.Controls.Add(qHeader);

        // Line Exceptions Card
        var exCard = Theme.MakeCard(new Padding(10));
        exCard.Dock = DockStyle.Fill;
        exCard.Margin = new Padding(0, 6, 0, 0);
        var exHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.White };
        var lblEx = new Label { Text = "Line exceptions", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(2, 4) };
        var btnOpenMod = Theme.MakeSecondaryButton("Open module", 108, 26);
        btnOpenMod.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnOpenMod.Location = new Point(exHeader.Width - 110, 1);
        btnOpenMod.Click += (_, _) => _goExceptions();
        exHeader.Controls.AddRange(new Control[] { lblEx, btnOpenMod });

        _gridExceptions = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_gridExceptions);
        _gridExceptions.AutoGenerateColumns = false;
        _gridExceptions.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "ExNo", HeaderText = "Exception No", Width = 114 },
            new DataGridViewTextBoxColumn { Name = "Cat", HeaderText = "Category", Width = 78 },
            new DataGridViewTextBoxColumn { Name = "Desc", HeaderText = "Description", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 90 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 88 },
            new DataGridViewTextBoxColumn { Name = "Age", HeaderText = "Age", Width = 104 }
        );
        _gridExceptions.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _gridExceptions.Rows[e.RowIndex].Tag is BoardExceptionTag tag)
                _openException(tag.ExceptionId);
        };

        exCard.Controls.Add(_gridExceptions);
        exCard.Controls.Add(exHeader);

        rightStack.Controls.Add(queueCard, 0, 0);
        rightStack.Controls.Add(exCard, 0, 1);

        detailSplit.Controls.Add(repCard, 0, 0);
        detailSplit.Controls.Add(rightStack, 1, 0);

        root.Controls.Add(topCards, 0, 0);
        root.Controls.Add(legendHost, 0, 1);
        root.Controls.Add(_lineCardsTable, 0, 2);
        root.Controls.Add(detailSplit, 0, 3);
        Controls.Add(root);

        // 2-second auto-refresh timer
        _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        _timer.Tick += (_, _) => RefreshData();

        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                RefreshData();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }

    public void PauseAutoRefresh() => _timer.Stop();
    public void ResumeAutoRefresh()
    {
        if (Visible && !IsDisposed) _timer.Start();
    }

    public void RefreshData()
    {
        if (_isRefreshing || IsDisposed) return;
        _isRefreshing = true;
        try
        {
            var now = DateTime.Now;
            var snap = BoardService.LoadBoard(_user, _selectedLineId, now);
            _lastSnapshot = snap;
            _selectedLineId = snap.SelectedLineId;
            _refreshCount++;

            RenderSnapshot(snap);
            _onRefreshTick();
        }
        catch (Exception ex)
        {
            _lblNextRefresh.Text = $"Refresh error: {ex.Message}";
            _lblNextRefresh.ForeColor = Theme.DangerRed;
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void RenderSnapshot(BoardSnapshot snap)
    {
        SuspendLayout();
        try
        {
            // Top 3 Cards
            _lblRefreshCount.Text = $"Refresh #{_refreshCount}";
            _lblLastRefresh.Text = $"Last refresh: {snap.RefreshedAt:yyyy-MM-dd HH:mm:ss}";
            _lblNextRefresh.ForeColor = Theme.TextMuted;
            _lblNextRefresh.Text = $"Next refresh: {snap.RefreshedAt.AddSeconds(2):HH:mm:ss} (every 2s)";

            _lblRtGood.Text = $"Real-time good: {Theme.FormatQty(snap.TotalRealTimeGood)}";
            _lblDailySummary.Text = $"Daily summary G/R/S: {Theme.FormatQty(snap.TotalDailyGood)} / {Theme.FormatQty(snap.TotalDailyRework)} / {Theme.FormatQty(snap.TotalDailyScrap)}";
            var diffSign = snap.GoodDifference >= 0 ? "+" : "";
            _lblGoodDiff.Text = $"Diff: {diffSign}{Theme.FormatQty(snap.GoodDifference)}";
            _lblGoodDiff.ForeColor = snap.GoodDifference == 0 ? Theme.SuccessGreen : Theme.MainOrange;

            _lblBizDate.Text = $"Biz date: {snap.BusinessDate:yyyy-MM-dd}";
            _lblShiftInfo.Text = $"{snap.CurrentShift.Name} ({snap.CurrentShift.HoursText})";
            _lblRtTotals.Text = $"Reported: {Theme.FormatQty(snap.TotalRealTimeReported)}  |  Rework: {Theme.FormatQty(snap.TotalRealTimeRework)}  |  Scrap: {Theme.FormatQty(snap.TotalRealTimeScrap)}";

            // Render Line Cards
            RenderLineCards(snap);

            // Render Selected Line Details
            var selLine = snap.Lines.FirstOrDefault(l => l.LineId == snap.SelectedLineId);
            _lblSelectedLineTitle.Text = selLine != null
                ? $"Line detail — {selLine.LineCode} {selLine.LineName} ({snap.BusinessDate:yyyy-MM-dd})"
                : "Line detail — Real-time reports";

            // Reports Grid
            var firstDisplayedReport = _gridReports.FirstDisplayedScrollingRowIndex;
            _gridReports.Rows.Clear();
            decimal selGood = 0m, selRework = 0m, selScrap = 0m;
            foreach (var r in snap.SelectedLineReports)
            {
                var idx = _gridReports.Rows.Add(
                    r.ReportTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    r.ReportNo,
                    r.OrderNo,
                    r.ProcessName,
                    r.StationCode,
                    r.EmployeeName,
                    r.ShiftCode,
                    Theme.FormatQty(r.GoodQty),
                    Theme.FormatQty(r.ReworkQty),
                    Theme.FormatQty(r.ScrapQty),
                    r.MarkText);
                var row = _gridReports.Rows[idx];
                row.Tag = r;
                if (r.IsReversed)
                {
                    row.DefaultCellStyle.ForeColor = Theme.TextMuted;
                    row.DefaultCellStyle.BackColor = Theme.GraySoftBg;
                }
                else
                {
                    selGood += r.GoodQty;
                    selRework += r.ReworkQty;
                    selScrap += r.ScrapQty;
                    if (r.IsCrossDay)
                    {
                        row.Cells["Mark"].Style.ForeColor = Theme.DarkBlue;
                        row.Cells["Mark"].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                    }
                }
            }
            if (firstDisplayedReport >= 0 && firstDisplayedReport < _gridReports.Rows.Count)
                _gridReports.FirstDisplayedScrollingRowIndex = firstDisplayedReport;

            _lblReportFooter.Text = $"Real-time total: {Theme.FormatQty(selGood + selRework + selScrap)}   |   Good: {Theme.FormatQty(selGood)}   |   Rework: {Theme.FormatQty(selRework)}   |   Scrap: {Theme.FormatQty(selScrap)}";

            // Queue Grid
            var firstDisplayedQueue = _gridQueue.FirstDisplayedScrollingRowIndex;
            _gridQueue.Rows.Clear();
            foreach (var q in snap.SelectedLineQueue)
            {
                var idx = _gridQueue.Rows.Add(
                    q.Position,
                    q.OrderNo,
                    q.StatusName,
                    q.ProductName,
                    $"{Theme.FormatQty(q.RemainingQty)} {q.UnitCode}");
                var row = _gridQueue.Rows[idx];
                row.Tag = q;
                var (_, fg) = Theme.StatusColors(q.StatusCode);
                row.Cells["Status"].Style.ForeColor = fg;
                row.Cells["Status"].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
            }
            if (firstDisplayedQueue >= 0 && firstDisplayedQueue < _gridQueue.Rows.Count)
                _gridQueue.FirstDisplayedScrollingRowIndex = firstDisplayedQueue;

            // Line Exceptions Grid
            var firstDisplayedEx = _gridExceptions.FirstDisplayedScrollingRowIndex;
            _gridExceptions.Rows.Clear();
            foreach (var ex in snap.SelectedLineExceptions)
            {
                var ageStr = Theme.FormatAge(ex.CreatedAt, snap.RefreshedAt);
                if (ex.IsOverdueOpen) ageStr += " · overdue";
                var idx = _gridExceptions.Rows.Add(
                    ex.ExceptionNo,
                    ex.CategoryName,
                    ex.Description,
                    ex.StatusName,
                    ageStr);
                var row = _gridExceptions.Rows[idx];
                row.Tag = ex;
                if (ex.IsOverdueOpen)
                {
                    row.DefaultCellStyle.BackColor = Theme.DangerSoftBg;
                    row.Cells["Age"].Style.ForeColor = Theme.DangerRed;
                    row.Cells["Age"].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                }
            }
            if (firstDisplayedEx >= 0 && firstDisplayedEx < _gridExceptions.Rows.Count)
                _gridExceptions.FirstDisplayedScrollingRowIndex = firstDisplayedEx;
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private void RenderLineCards(BoardSnapshot snap)
    {
        _lineCardsTable.SuspendLayout();
        try
        {
            _lineCardsTable.Controls.Clear();
            _lineCardsTable.ColumnStyles.Clear();

            var count = Math.Max(1, snap.Lines.Count);
            _lineCardsTable.ColumnCount = count;
            for (var i = 0; i < count; i++)
                _lineCardsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / count));

            for (var i = 0; i < snap.Lines.Count; i++)
            {
                var lc = snap.Lines[i];
                var isSelected = lc.LineId == snap.SelectedLineId;
                var card = BuildLineCard(lc, isSelected);
                card.Margin = new Padding(i == 0 ? 0 : 4, 0, i == snap.Lines.Count - 1 ? 0 : 4, 0);
                _lineCardsTable.Controls.Add(card, i, 0);
            }
        }
        finally
        {
            _lineCardsTable.ResumeLayout(true);
        }
    }

    private Control BuildLineCard(BoardLineCard lc, bool isSelected)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = isSelected ? Theme.InfoSoftBg : Color.White,
            Padding = new Padding(10, 8, 10, 8),
            Cursor = Cursors.Hand
        };
        Theme.EnableDoubleBuffer(card);
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(isSelected ? Theme.MainBlue : Theme.BorderGray, isSelected ? 2 : 1);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        void SelectLine(object? s, EventArgs e)
        {
            if (_selectedLineId != lc.LineId)
            {
                _selectedLineId = lc.LineId;
                RefreshData();
            }
        }
        card.Click += SelectLine;

        // Top line: Line Name + Code
        var lblName = new Label
        {
            Text = $"{lc.LineName} ({lc.LineCode})",
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(10, 7)
        };
        lblName.Click += SelectLine;

        var lblWs = new Label
        {
            Text = $"{lc.WorkshopCode} · {lc.WorkshopName} · {lc.ActiveBatchesCount} active batches",
            Font = Theme.Secondary(8f),
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(10, 27)
        };
        lblWs.Click += SelectLine;

        // Focus Work Order box (clickable -> 1.7 Work Order Detail)
        var focusBox = new Panel
        {
            Location = new Point(10, 46),
            Height = 42,
            Width = 340,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = isSelected ? Color.White : Theme.SubtleBg,
            Cursor = lc.FocusOrder != null ? Cursors.Hand : Cursors.Default
        };
        focusBox.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, focusBox.Width - 1, focusBox.Height - 1);
        };
        if (lc.FocusOrder != null)
        {
            var fo = lc.FocusOrder;
            var (sBg, sFg) = Theme.StatusColors(fo.StatusCode);
            var lblFoNo = new Label
            {
                Text = $"Focus: {fo.OrderNo}",
                Font = Theme.Body(8.5f, FontStyle.Bold),
                ForeColor = Theme.MainBlue,
                AutoSize = true,
                Location = new Point(6, 4)
            };
            var lblFoStatus = new Label
            {
                Text = fo.StatusName,
                Font = Theme.Secondary(7.5f, FontStyle.Bold),
                BackColor = sBg,
                ForeColor = sFg,
                AutoSize = true,
                Padding = new Padding(4, 1, 4, 1),
                Location = new Point(210, 4)
            };
            var lblFoProd = new Label
            {
                Text = $"{fo.ProductName} · Plan {Theme.FormatQty(fo.PlannedQty)} {fo.UnitCode}",
                Font = Theme.Secondary(8f),
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Location = new Point(6, 22)
            };
            void OpenFocus(object? _, EventArgs __) => _openWorkOrder(fo.WorkOrderId);
            focusBox.Click += OpenFocus;
            lblFoNo.Click += OpenFocus;
            lblFoStatus.Click += OpenFocus;
            lblFoProd.Click += OpenFocus;
            focusBox.Controls.AddRange(new Control[] { lblFoNo, lblFoStatus, lblFoProd });
        }
        else
        {
            var lblNone = new Label
            {
                Text = "No active focus work order",
                Font = Theme.Secondary(8f),
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Location = new Point(8, 13)
            };
            lblNone.Click += SelectLine;
            focusBox.Controls.Add(lblNone);
        }

        // Metrics row 1: Open plan | Good | Rework | Scrap | Exceptions
        var lblMetrics = new Label
        {
            Text = $"Open plan: {Theme.FormatQty(lc.OpenPlanQty)}  |  G: {Theme.FormatQty(lc.RealTimeGood)}  R: {Theme.FormatQty(lc.RealTimeRework)}  S: {Theme.FormatQty(lc.RealTimeScrap)}  |  Ex: {lc.OpenExceptionCount}",
            Font = Theme.Secondary(8f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(10, 94)
        };
        lblMetrics.Click += SelectLine;

        // Metrics row 2: Pass rate | Scrap rate | Report lines
        var lblRates = new Label
        {
            Text = $"Pass: {lc.PassRatePct:0.0}%   Scrap: {lc.ScrapRatePct:0.0}%   Report lines: {lc.ReportLineCount}",
            Font = Theme.Secondary(8f),
            ForeColor = Theme.DarkBlue,
            AutoSize = true,
            Location = new Point(10, 114)
        };
        lblRates.Click += SelectLine;

        // Metrics row 3: Daily output summary + last aggregation time
        var aggTime = lc.DailyRefreshedAt.HasValue
            ? lc.DailyRefreshedAt.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "—";
        var lblDaily = new Label
        {
            Text = $"Daily G/R/S: {Theme.FormatQty(lc.DailySummaryGood)}/{Theme.FormatQty(lc.DailySummaryRework)}/{Theme.FormatQty(lc.DailySummaryScrap)}  (Agg: {aggTime})",
            Font = Theme.Secondary(7.8f),
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(10, 134)
        };
        lblDaily.Click += SelectLine;

        // Up to 3 active exception tags
        var tagsPanel = new FlowLayoutPanel
        {
            Location = new Point(8, 155),
            Size = new Size(340, 52),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent
        };
        tagsPanel.Click += SelectLine;

        if (lc.TopExceptions.Count == 0)
        {
            var ok = Theme.MakeBadge("No active exceptions", Theme.SuccessSoftBg, Theme.SuccessGreen);
            ok.Click += SelectLine;
            tagsPanel.Controls.Add(ok);
        }
        else
        {
            foreach (var ex in lc.TopExceptions)
            {
                var txt = ex.IsOverdueOpen
                    ? $"{ex.CategoryName} · {ex.ExceptionNo} · overdue"
                    : $"{ex.CategoryName} · {ex.ExceptionNo}";
                var bg = ex.IsOverdueOpen ? Theme.DangerSoftBg : Theme.AmberSoftBg;
                var fg = ex.IsOverdueOpen ? Theme.DangerRed : Theme.AmberText;
                var pill = Theme.MakeBadge(txt, bg, fg);
                pill.Cursor = Cursors.Hand;
                var exId = ex.ExceptionId;
                pill.Click += (_, _) => _openException(exId);
                tagsPanel.Controls.Add(pill);
            }
        }

        card.Resize += (_, _) =>
        {
            var innerW = Math.Max(180, card.Width - 20);
            focusBox.Width = innerW;
            tagsPanel.Width = innerW;
        };

        card.Controls.AddRange(new Control[] { lblName, lblWs, focusBox, lblMetrics, lblRates, lblDaily, tagsPanel });
        return card;
    }
}
