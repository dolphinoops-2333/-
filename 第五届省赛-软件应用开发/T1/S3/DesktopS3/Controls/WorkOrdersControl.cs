using System.Globalization;
using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.6 Work Orders & Scheduling — 4 full-scope KPIs, finite-capacity swimlane plan board, filters/sort, and work order list.
/// </summary>
public sealed class WorkOrdersControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openWorkOrder;

    private List<WorkOrderSummaryItem> _fullScopeOrders = new();
    private SchedulePlan? _filteredPlan;

    // Top 4 KPI labels (full scope, unaffected by filters)
    private readonly Label _kpiActiveVal;
    private readonly Label _kpiInProdVal;
    private readonly Label _kpiQcVal;
    private readonly Label _kpiPlanVal;

    // Planning board summary + lanes
    private readonly Label _lblPlanSummary;
    private readonly Panel _lanesContainer;

    // Filters
    private readonly TextBox _txtSearch;
    private readonly ComboBox _cmbStatus;
    private readonly ComboBox _cmbLine;
    private readonly ComboBox _cmbCustomer;
    private readonly ComboBox _cmbSort;
    private readonly Label _lblRowCount;
    private bool _suppressFilterEvents;

    // Grid
    private readonly DataGridView _grid;

    public WorkOrdersControl(CurrentUser user, Action<int> openWorkOrder)
    {
        _user = user;
        _openWorkOrder = openWorkOrder;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Font = Theme.Body();
        Theme.EnableDoubleBuffer(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.PageBg
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));  // 4 KPIs
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 276)); // Finite-capacity plan board
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));  // Filter bar + Legend
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // Work order table

        // ---- Row 0: 4 KPI Cards (full scope) ----
        var kpiRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        for (var i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        kpiRow.Controls.Add(MakeKpiCard("Active orders", "RELEASED / STARTED / PAUSED / QC_PENDING", Theme.MainBlue, out _kpiActiveVal, 0), 0, 0);
        kpiRow.Controls.Add(MakeKpiCard("In Production", "STARTED / PAUSED", Theme.DarkBlue, out _kpiInProdVal, 4), 1, 0);
        kpiRow.Controls.Add(MakeKpiCard("QC Pending", "Awaiting batch release", Theme.MainOrange, out _kpiQcVal, 4), 2, 0);
        kpiRow.Controls.Add(MakeKpiCard("Planned / blocked", "Finite-capacity schedule (full scope)", Theme.DarkGreen, out _kpiPlanVal, 4, true), 3, 0);

        // ---- Row 1: Finite-Capacity Plan Board ----
        var planCard = Theme.MakeCard(new Padding(10));
        planCard.Dock = DockStyle.Fill;
        planCard.Margin = new Padding(0, 0, 0, 8);

        var planHeader = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Color.White };
        var lblPlanTitle = new Label
        {
            Text = "Finite-capacity plan board",
            Font = Theme.Title(10.5f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(2, 4)
        };
        _lblPlanSummary = new Label
        {
            Text = "0 scheduled · 0 blocked · 0 at risk · 0m changeover · 0.0% avg. utilization",
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.MainBlue,
            AutoSize = true,
            Location = new Point(220, 6)
        };
        planHeader.Controls.AddRange(new Control[] { lblPlanTitle, _lblPlanSummary });

        _lanesContainer = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Theme.SubtleBg,
            Padding = new Padding(6)
        };
        Theme.EnableDoubleBuffer(_lanesContainer);

        planCard.Controls.Add(_lanesContainer);
        planCard.Controls.Add(planHeader);

        // ---- Row 2: Filters & Visible Color Legend ----
        var filterWrap = Theme.MakeCard(new Padding(10, 6, 10, 6));
        filterWrap.Dock = DockStyle.Fill;
        filterWrap.Margin = new Padding(0, 0, 0, 6);

        var filterControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };

        filterControls.Controls.Add(MakeFilterLabel("Search:"));
        _txtSearch = new TextBox { Width = 200, Font = Theme.Body(9f), BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 3, 12, 0), PlaceholderText = "Order / SO / Product..." };
        _txtSearch.TextChanged += (_, _) => ApplyFiltersAndRender();
        filterControls.Controls.Add(_txtSearch);

        filterControls.Controls.Add(MakeFilterLabel("Status:"));
        _cmbStatus = new ComboBox { Width = 122, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body(8.8f), Margin = new Padding(0, 2, 12, 0) };
        _cmbStatus.Items.AddRange(new object[] { "All", "RELEASED", "STARTED", "PAUSED", "QC_PENDING", "COMPLETED", "CLOSED", "CANCELLED" });
        _cmbStatus.SelectedIndex = 0;
        _cmbStatus.SelectedIndexChanged += (_, _) => ApplyFiltersAndRender();
        filterControls.Controls.Add(_cmbStatus);

        filterControls.Controls.Add(MakeFilterLabel("Line:"));
        _cmbLine = new ComboBox { Width = 104, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body(8.8f), Margin = new Padding(0, 2, 12, 0) };
        _cmbLine.SelectedIndexChanged += (_, _) => ApplyFiltersAndRender();
        filterControls.Controls.Add(_cmbLine);

        filterControls.Controls.Add(MakeFilterLabel("Customer:"));
        _cmbCustomer = new ComboBox { Width = 78, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body(8.8f), Margin = new Padding(0, 2, 12, 0) };
        _cmbCustomer.Items.AddRange(new object[] { "All", "A", "B", "C" });
        _cmbCustomer.SelectedIndex = 0;
        _cmbCustomer.SelectedIndexChanged += (_, _) => ApplyFiltersAndRender();
        filterControls.Controls.Add(_cmbCustomer);

        filterControls.Controls.Add(MakeFilterLabel("Sort:"));
        _cmbSort = new ComboBox { Width = 126, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body(8.8f), Margin = new Padding(0, 2, 12, 0) };
        _cmbSort.Items.AddRange(new object[] { "Suggestion", "Due date", "Priority", "Order number" });
        _cmbSort.SelectedIndex = 0;
        _cmbSort.SelectedIndexChanged += (_, _) => ApplyFiltersAndRender();
        filterControls.Controls.Add(_cmbSort);

        _lblRowCount = new Label
        {
            Text = "0 orders",
            AutoSize = true,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(8, 6, 0, 0)
        };
        filterControls.Controls.Add(_lblRowCount);

        var legendPanel = new Panel { Dock = DockStyle.Bottom, Height = 22, BackColor = Color.White };
        var legend = Theme.MakeLegendBar(
            (Theme.DangerRed, "Overdue open order / Blocked"),
            (Theme.MainOrange, "Due within 2h / WIP paused"),
            (Theme.MainBlue, "Scheduled / In Production"),
            (Theme.SuccessGreen, "Completed / Closed"));
        legend.Location = new Point(0, 1);
        legendPanel.Controls.Add(legend);

        filterWrap.Controls.Add(legendPanel);
        filterWrap.Controls.Add(filterControls);

        // ---- Row 3: Work Order List Grid ----
        var gridCard = Theme.MakeCard(new Padding(8));
        gridCard.Dock = DockStyle.Fill;

        _grid = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_grid);
        _grid.AutoGenerateColumns = false;
        _grid.RowTemplate.Height = 36;
        _grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "Order", HeaderText = "Work Order / Source", Width = 156 },
            new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product (Code · Unit)", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 170 },
            new DataGridViewTextBoxColumn { Name = "Line", HeaderText = "Line", Width = 54 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 96 },
            new DataGridViewTextBoxColumn { Name = "Plan", HeaderText = "Plan", Width = 165 },
            new DataGridViewTextBoxColumn { Name = "Planned", HeaderText = "Planned", Width = 72 },
            new DataGridViewTextBoxColumn { Name = "Reported", HeaderText = "Reported (G/R/S)", Width = 114 },
            new DataGridViewTextBoxColumn { Name = "Remaining", HeaderText = "Remaining", Width = 78 },
            new DataGridViewTextBoxColumn { Name = "Due", HeaderText = "Due Time", Width = 122 },
            new DataGridViewTextBoxColumn { Name = "PrioCust", HeaderText = "Priority / Level", Width = 104 },
            new DataGridViewButtonColumn { Name = "Open", HeaderText = "", Text = "Open", UseColumnTextForButtonValue = true, Width = 62, FlatStyle = FlatStyle.Flat }
        );
        _grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is WorkOrderSummaryItem item)
            {
                if (_grid.Columns[e.ColumnIndex].Name == "Open")
                    _openWorkOrder(item.Id);
            }
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is WorkOrderSummaryItem item)
                _openWorkOrder(item.Id);
        };

        gridCard.Controls.Add(_grid);

        root.Controls.Add(kpiRow, 0, 0);
        root.Controls.Add(planCard, 0, 1);
        root.Controls.Add(filterWrap, 0, 2);
        root.Controls.Add(gridCard, 0, 3);
        Controls.Add(root);
    }

    private static Label MakeFilterLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Theme.Secondary(8.5f, FontStyle.Bold),
        ForeColor = Theme.TextMuted,
        Margin = new Padding(0, 6, 4, 0)
    };

    private static Panel MakeKpiCard(string title, string sub, Color accent, out Label valueLabel, int leftMargin, bool isLast = false)
    {
        var card = Theme.MakeCard(new Padding(12, 8, 12, 8));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(leftMargin, 0, isLast ? 0 : 6, 0);

        var bar = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
        var lblTitle = new Label { Text = title, Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(14, 8) };
        valueLabel = new Label { Text = "0", Font = Theme.Title(18f, FontStyle.Bold), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(14, 26) };
        var lblSub = new Label { Text = sub, Font = Theme.Secondary(7.5f), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(14, 56) };

        card.Controls.AddRange(new Control[] { lblTitle, valueLabel, lblSub, bar });
        return card;
    }

    public void RefreshData()
    {
        try
        {
            var now = DateTime.Now;
            _fullScopeOrders = SchedulingEngine.LoadWorkOrdersInScope(_user);

            // Populate Line filter dropdown preserving selection
            _suppressFilterEvents = true;
            var prevLine = _cmbLine.SelectedItem?.ToString() ?? "All";
            _cmbLine.Items.Clear();
            _cmbLine.Items.Add("All");
            foreach (var lc in _fullScopeOrders.Select(o => o.LineCode).Distinct().OrderBy(x => x))
                _cmbLine.Items.Add(lc);
            _cmbLine.SelectedItem = _cmbLine.Items.Contains(prevLine) ? prevLine : "All";
            _suppressFilterEvents = false;

            // Compute top 4 KPIs on FULL data scope (unaffected by filters!)
            var fullPlan = SchedulingEngine.Generate(_user, _fullScopeOrders, now);
            var kpi = SchedulingEngine.ComputeKpis(_fullScopeOrders, fullPlan);
            _kpiActiveVal.Text = kpi.ActiveOrders.ToString(CultureInfo.InvariantCulture);
            _kpiInProdVal.Text = kpi.InProduction.ToString(CultureInfo.InvariantCulture);
            _kpiQcVal.Text = kpi.QcPending.ToString(CultureInfo.InvariantCulture);
            _kpiPlanVal.Text = $"{kpi.PlannedCount} / {kpi.BlockedCount}";

            ApplyFiltersAndRender(fullPlan, now);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to load work orders: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ApplyFiltersAndRender(SchedulePlan? precomputedFullPlan = null, DateTime? fixedNow = null)
    {
        if (_suppressFilterEvents) return;

        var now = fixedNow ?? DateTime.Now;
        var q = (_txtSearch.Text ?? "").Trim();
        var status = _cmbStatus.SelectedItem?.ToString() ?? "All";
        var line = _cmbLine.SelectedItem?.ToString() ?? "All";
        var cust = _cmbCustomer.SelectedItem?.ToString() ?? "All";
        var sort = _cmbSort.SelectedItem?.ToString() ?? "Suggestion";

        var isFiltered = !string.IsNullOrEmpty(q) || status != "All" || line != "All" || cust != "All";

        IEnumerable<WorkOrderSummaryItem> filtered = _fullScopeOrders;
        if (!string.IsNullOrEmpty(q))
        {
            filtered = filtered.Where(o =>
                o.OrderNo.Contains(q, StringComparison.OrdinalIgnoreCase)
                || o.SourceOrderNo.Contains(q, StringComparison.OrdinalIgnoreCase)
                || o.ProductCode.Contains(q, StringComparison.OrdinalIgnoreCase)
                || o.ProductName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        if (status != "All")
            filtered = filtered.Where(o => o.StatusCode.Equals(status, StringComparison.OrdinalIgnoreCase));
        if (line != "All")
            filtered = filtered.Where(o => o.LineCode.Equals(line, StringComparison.OrdinalIgnoreCase));
        if (cust != "All")
            filtered = filtered.Where(o => o.CustomerLevelCode.Equals(cust, StringComparison.OrdinalIgnoreCase));

        var filteredList = filtered.ToList();

        // Changing any filter recalculates BOTH the list and the schedule (1.6 spec P11)
        _filteredPlan = (!isFiltered && precomputedFullPlan != null)
            ? precomputedFullPlan
            : SchedulingEngine.Generate(_user, filteredList, now);

        // Sort per spec
        var planMap = _filteredPlan.ByWorkOrderId;
        List<WorkOrderSummaryItem> sorted = sort switch
        {
            "Due date" => filteredList.OrderBy(o => o.PlannedEnd).ThenBy(o => o.Id).ToList(),
            "Priority" => filteredList.OrderByDescending(o => o.PriorityWeight).ThenBy(o => o.Id).ToList(),
            "Order number" => filteredList.OrderBy(o => o.Id).ToList(),
            _ => filteredList
                .OrderBy(o =>
                {
                    if (o.StatusCode == "RELEASED" && planMap.TryGetValue(o.Id, out var p))
                        return p.Kind == PlanCardKind.Placed ? 0 : 1;
                    return 2;
                })
                .ThenByDescending(o => planMap.TryGetValue(o.Id, out var p) && p.Kind == PlanCardKind.Placed ? p.Score : -1.0)
                .ThenBy(o => o.Id)
                .ToList()
        };

        RenderPlanBoard(_filteredPlan);
        RenderGrid(sorted, planMap, now);
    }

    private void RenderPlanBoard(SchedulePlan plan)
    {
        _lblPlanSummary.Text =
            $"{plan.ScheduledCount} scheduled  ·  {plan.BlockedCount} blocked  ·  {plan.AtRiskCount} at risk  ·  {plan.TotalChangeoverMinutes:0}m changeover  ·  {plan.AvgUtilizationPct:0.0}% avg. utilization";

        _lanesContainer.SuspendLayout();
        try
        {
            foreach (Control c in _lanesContainer.Controls) c.Dispose();
            _lanesContainer.Controls.Clear();

            var y = 4;
            var laneWidth = Math.Max(760, _lanesContainer.ClientSize.Width - 24);
            foreach (var lane in plan.Lanes)
            {
                var lanePanel = BuildLaneControl(lane, laneWidth);
                lanePanel.Location = new Point(4, y);
                lanePanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                _lanesContainer.Controls.Add(lanePanel);
                y += lanePanel.Height + 6;
            }
        }
        finally
        {
            _lanesContainer.ResumeLayout(true);
        }
    }

    private Control BuildLaneControl(LineLanePlan lane, int width)
    {
        var panel = Theme.MakeCard(new Padding(8, 6, 8, 6));
        panel.Size = new Size(width, 114);

        // Header line
        var hdr = new Panel { Dock = DockStyle.Top, Height = 24, BackColor = Color.White };
        var lblLine = new Label
        {
            Text = $"{lane.LineCode} · {lane.LineName} ({lane.WorkshopCode})   |   Crew: Day {lane.DayCrewCount} / Night {lane.NightCrewCount}",
            Font = Theme.Body(8.8f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(2, 3)
        };
        var (stBg, stFg) = Theme.StatusColors(lane.State);
        var lblState = new Label
        {
            Text = $"{lane.State}  ·  Utilization {lane.UtilizationPct:0.0}%",
            Font = Theme.Secondary(8f, FontStyle.Bold),
            BackColor = stBg,
            ForeColor = stFg,
            AutoSize = true,
            Padding = new Padding(6, 2, 6, 2),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        hdr.Controls.AddRange(new Control[] { lblLine, lblState });
        hdr.Resize += (_, _) => lblState.Location = new Point(Math.Max(360, hdr.Width - lblState.Width - 4), 2);
        lblState.Location = new Point(Math.Max(360, width - 220), 2);

        // Horizontal card strip: WIP -> Placed (ascending rank) -> Blocked (ascending id)
        var strip = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.SubtleBg,
            Padding = new Padding(4, 4, 4, 2)
        };

        var totalCards = lane.WipCards.Count + lane.PlacedCards.Count + lane.BlockedCards.Count;
        if (totalCards == 0)
        {
            strip.Controls.Add(new Label
            {
                Text = "No WIP, scheduled, or blocked work orders on this line.",
                Font = Theme.Secondary(8.5f),
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Margin = new Padding(8, 24, 8, 8)
            });
        }
        else
        {
            foreach (var (wo, p) in lane.WipCards)
                strip.Controls.Add(BuildPlanCard(wo, p));
            foreach (var (wo, p) in lane.PlacedCards)
                strip.Controls.Add(BuildPlanCard(wo, p));
            foreach (var (wo, p) in lane.BlockedCards)
                strip.Controls.Add(BuildPlanCard(wo, p));
        }

        panel.Controls.Add(strip);
        panel.Controls.Add(hdr);
        return panel;
    }

    private Control BuildPlanCard(WorkOrderSummaryItem wo, WorkOrderPlanResult plan)
    {
        Color border, bg, titleFg;
        string headerText, line2, line3;

        if (plan.Kind == PlanCardKind.Wip)
        {
            var isPaused = wo.StatusCode == "PAUSED";
            border = isPaused ? Theme.MainOrange : Theme.MainBlue;
            bg = isPaused ? Theme.AmberSoftBg : Theme.InfoSoftBg;
            titleFg = isPaused ? Theme.AmberText : Theme.MainBlue;
            headerText = $"{wo.OrderNo} · {wo.StatusName}";
            line2 = $"{wo.ProductCode} {wo.ProductName} · Rem {Theme.FormatQty(wo.RemainingQty)}";
            line3 = isPaused
                ? $"Line frozen · est. {plan.EstimatedDurationMin:0}m"
                : $"est. {plan.EstimatedDurationMin:0}m · free {Theme.FormatShortDateTime(plan.EndTime)}";
        }
        else if (plan.Kind == PlanCardKind.Placed)
        {
            border = plan.IsAtRisk ? Theme.MainOrange : Theme.DarkGreen;
            bg = plan.IsAtRisk ? Theme.AmberSoftBg : Theme.SuccessSoftBg;
            titleFg = plan.IsAtRisk ? Theme.AmberText : Theme.DarkGreen;
            headerText = $"#{plan.Rank} {wo.OrderNo} · Score {plan.Score:0.0}";
            line2 = $"{wo.ProductCode} {wo.ProductName} · Rem {Theme.FormatQty(wo.RemainingQty)} · {wo.PriorityCode}";
            var lateTxt = plan.IsAtRisk ? $" (+{plan.LateHours:0.0}h late)" : "";
            line3 = $"{Theme.FormatShortDateTime(plan.StartTime)} → {Theme.FormatShortDateTime(plan.EndTime)}{lateTxt}";
        }
        else
        {
            border = Theme.DangerRed;
            bg = Theme.DangerSoftBg;
            titleFg = Theme.DangerRed;
            headerText = $"Blocked · {wo.OrderNo}";
            line2 = $"{wo.ProductCode} {wo.ProductName} · Rem {Theme.FormatQty(wo.RemainingQty)}";
            line3 = $"Due {Theme.FormatDateTime(wo.PlannedEnd)} · {plan.BlockReason}";
        }

        var card = new Panel
        {
            Size = new Size(256, 66),
            BackColor = bg,
            Margin = new Padding(0, 0, 8, 0),
            Padding = new Padding(8, 5, 8, 5),
            Cursor = Cursors.Hand
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(border, 1.5f);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        var l1 = new Label { Text = headerText, Font = Theme.Secondary(8f, FontStyle.Bold), ForeColor = titleFg, AutoSize = false, Size = new Size(240, 16), Location = new Point(8, 5), AutoEllipsis = true };
        var l2 = new Label { Text = line2, Font = Theme.Secondary(7.6f), ForeColor = Theme.TextPrimary, AutoSize = false, Size = new Size(240, 16), Location = new Point(8, 24), AutoEllipsis = true };
        var l3 = new Label { Text = line3, Font = Theme.Secondary(7.4f), ForeColor = Theme.TextMuted, AutoSize = false, Size = new Size(240, 16), Location = new Point(8, 43), AutoEllipsis = true };

        void Open(object? _, EventArgs __) => _openWorkOrder(wo.Id);
        card.Click += Open;
        l1.Click += Open;
        l2.Click += Open;
        l3.Click += Open;

        card.Controls.AddRange(new Control[] { l1, l2, l3 });
        return card;
    }

    private void RenderGrid(List<WorkOrderSummaryItem> list, Dictionary<int, WorkOrderPlanResult> planMap, DateTime now)
    {
        _lblRowCount.Text = $"{list.Count} orders";
        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            var rows = new DataGridViewRow[list.Count];
            for (var i = 0; i < list.Count; i++)
            {
                var o = list[i];
                var planText = "—";
                if (o.StatusCode == "STARTED")
                {
                    planText = "WIP";
                }
                else if (o.StatusCode == "PAUSED")
                {
                    planText = "WIP paused (line frozen)";
                }
                else if (planMap.TryGetValue(o.Id, out var pr))
                {
                    if (pr.Kind == PlanCardKind.Placed)
                    {
                        var lateStr = pr.IsAtRisk ? $" (+{pr.LateHours:0.0}h)" : "";
                        planText = $"#{pr.Rank} - {pr.LineCode} · {Theme.FormatShortDateTime(pr.EndTime)}{lateStr}";
                    }
                    else if (pr.Kind == PlanCardKind.Blocked)
                    {
                        planText = "Blocked";
                    }
                }

                var reported = o.GoodQty + o.ReworkQty + o.ScrapQty;
                var reportedText = $"{Theme.FormatQty(reported)} ({Theme.FormatQty(o.GoodQty)}/{Theme.FormatQty(o.ReworkQty)}/{Theme.FormatQty(o.ScrapQty)})";

                var row = new DataGridViewRow { Tag = o };
                row.CreateCells(_grid,
                    $"{o.OrderNo}\n{o.SourceOrderNo}",
                    $"{o.ProductName} ({o.ProductCode} · {o.UnitCode})",
                    o.LineCode,
                    o.StatusName,
                    planText,
                    Theme.FormatQty(o.PlannedQty),
                    reportedText,
                    Theme.FormatQty(o.RemainingQty),
                    Theme.FormatDateTime(o.PlannedEnd),
                    $"{o.PriorityName} / {o.CustomerLevelCode}",
                    "Open");

                // Status styling
                var (_, stFg) = Theme.StatusColors(o.StatusCode);
                row.Cells[3].Style.ForeColor = stFg;
                row.Cells[3].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);

                // Plan styling
                if (planText == "Blocked")
                {
                    row.Cells[4].Style.ForeColor = Theme.DangerRed;
                    row.Cells[4].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                }
                else if (planText.StartsWith("#"))
                {
                    row.Cells[4].Style.ForeColor = Theme.DarkGreen;
                    row.Cells[4].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                }

                // Due time overdue (red) / due within 2h (amber) for open orders
                if (o.IsOpen)
                {
                    var hrsToDue = (o.PlannedEnd - now).TotalHours;
                    if (hrsToDue < 0)
                    {
                        row.Cells[8].Style.BackColor = Theme.DangerSoftBg;
                        row.Cells[8].Style.ForeColor = Theme.DangerRed;
                        row.Cells[8].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                    }
                    else if (hrsToDue <= 2.0)
                    {
                        row.Cells[8].Style.BackColor = Theme.AmberSoftBg;
                        row.Cells[8].Style.ForeColor = Theme.AmberText;
                        row.Cells[8].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
                    }
                }

                rows[i] = row;
            }
            if (rows.Length > 0)
                _grid.Rows.AddRange(rows);
        }
        finally
        {
            _grid.ResumeLayout(true);
        }
    }
}
