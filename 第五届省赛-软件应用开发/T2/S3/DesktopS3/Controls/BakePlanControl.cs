using System.Drawing.Drawing2D;
using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.6 Bake Plan & Scheduling — 4 KPIs (filter-independent), search/status/priority filters with counts,
/// task table, finite-capacity oven Gantt lanes, blocked queue, utilisation summary, Auto-schedule & Rebalance.
/// </summary>
public sealed class BakePlanControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openTaskDetail;
    private readonly Action<DateTime> _onRefreshed;

    // Top 4 KPI labels (filter-independent)
    private readonly Label _kpiApproved;
    private readonly Label _kpiBaking;
    private readonly Label _kpiCompleted;
    private readonly Label _kpiBehind;

    // Filter controls
    private readonly TextBox _txtSearch;
    private readonly Dictionary<string, Button> _statusButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _priorityButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Label _lblRowCount;

    // Task table
    private readonly DataGridView _dgvTasks;
    private readonly Label _lblTableEmpty;

    // Gantt & Blocked queue
    private readonly OvenGanttCanvas _gantt;
    private readonly Panel _blockedCard;
    private readonly Label _lblBlockedList;
    private readonly Label _lblSummaryLeft;
    private readonly Label _lblSummaryRight;
    private readonly Label _lblError;

    // Persistent filter & selection state across refreshes (C3 marking scheme)
    private string _selectedStatus = "All";
    private string _selectedPriority = "All";
    private bool _autoScheduleEnabled = true;
    private int? _selectedTaskId;
    private BakePlanSnapshot? _snapshot;

    public BakePlanControl(
        CurrentUser user,
        Action<int> openTaskDetail,
        Action<DateTime> onRefreshed)
    {
        _user = user;
        _openTaskDetail = openTaskDetail;
        _onRefreshed = onRefreshed;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Theme.EnableDoubleBuffer(this);

        _lblError = new Label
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

        // ---- 1. Top 4 KPI Cards ----
        var kpiRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 76,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = Theme.PageBg,
            Padding = new Padding(0, 0, 0, 8)
        };
        for (int i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        _kpiApproved = AddKpi(kpiRow, 0, "Approved", Theme.MainBlue);
        _kpiBaking = AddKpi(kpiRow, 1, "Baking", Theme.MainOrange);
        _kpiCompleted = AddKpi(kpiRow, 2, "Completed", Theme.SuccessGreen);
        _kpiBehind = AddKpi(kpiRow, 3, "Behind plan", Theme.DangerRed);

        // ---- 2. Filter Bar + Action Buttons ----
        var filterCard = Theme.MakeCard(new Padding(10, 8, 10, 8));
        filterCard.Dock = DockStyle.Top;
        filterCard.Height = 78;

        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };

        var lblSearch = new Label
        {
            Text = "Search:",
            AutoSize = true,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        _txtSearch = new TextBox
        {
            Width = 210,
            Font = Theme.Body(9f),
            PlaceholderText = "Task no or product name...",
            Margin = new Padding(0, 2, 12, 0)
        };
        _txtSearch.TextChanged += (_, _) => ApplyFilters();

        var lblStatus = new Label
        {
            Text = "Status:",
            AutoSize = true,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        row1.Controls.AddRange(new Control[] { lblSearch, _txtSearch, lblStatus });

        foreach (var st in new[] { "All", "Approved", "Baking", "Completed", "Cancelled" })
        {
            var btn = CreatePillButton($"{st} 0");
            btn.Click += (_, _) =>
            {
                _selectedStatus = st;
                UpdateFilterStyles();
                ApplyFilters();
            };
            _statusButtons[st] = btn;
            row1.Controls.Add(btn);
        }

        var row2 = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(0, 4, 0, 0) };
        var priFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 520,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };
        var lblPrio = new Label
        {
            Text = "Priority:",
            AutoSize = true,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 6, 0)
        };
        priFlow.Controls.Add(lblPrio);
        foreach (var pr in new[] { "All", "High", "Normal" })
        {
            var btn = CreatePillButton($"{pr} 0");
            btn.Click += (_, _) =>
            {
                _selectedPriority = pr;
                UpdateFilterStyles();
                ApplyFilters();
            };
            _priorityButtons[pr] = btn;
            priFlow.Controls.Add(btn);
        }
        _lblRowCount = new Label
        {
            Text = "Showing 0 tasks",
            AutoSize = true,
            Font = Theme.Secondary(8.3f),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(12, 6, 0, 0)
        };
        priFlow.Controls.Add(_lblRowCount);

        var actionFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };
        var btnRebalance = Theme.MakeSecondaryButton("Rebalance", 104, 28);
        btnRebalance.Margin = new Padding(0, 0, 8, 0);
        btnRebalance.Click += (_, _) =>
        {
            _autoScheduleEnabled = false;
            RefreshData();
        };
        var btnAutoSchedule = Theme.MakePrimaryButton("Auto-schedule", 122, 28);
        btnAutoSchedule.Click += (_, _) =>
        {
            _autoScheduleEnabled = true;
            RefreshData();
        };
        actionFlow.Controls.AddRange(new Control[] { btnRebalance, btnAutoSchedule });

        row2.Controls.Add(priFlow);
        row2.Controls.Add(actionFlow);

        filterCard.Controls.Add(row2);
        filterCard.Controls.Add(row1);

        var filterSpacer = new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Theme.PageBg };

        // ---- 3. Split Main Area: Top Task Table | Bottom Finite-Capacity Plan ----
        var mainSplit = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.PageBg
        };
        mainSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 46f));
        mainSplit.RowStyles.Add(new RowStyle(SizeType.Percent, 54f));

        // Top: Task Table
        var tableCard = Theme.MakeCard(new Padding(10));
        tableCard.Dock = DockStyle.Fill;
        tableCard.Margin = new Padding(0, 0, 0, 8);

        var lblTableTitle = new Label
        {
            Text = "Bake Tasks (Click a row to highlight on plan and open Task Detail)",
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        _dgvTasks = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_dgvTasks);
        _dgvTasks.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "TaskNo", HeaderText = "Task No", Width = 152 },
            new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product Name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 150 },
            new DataGridViewTextBoxColumn { Name = "Oven", HeaderText = "Oven Code / Name", Width = 175 },
            new DataGridViewTextBoxColumn { Name = "Priority", HeaderText = "Priority", Width = 86 },
            new DataGridViewTextBoxColumn { Name = "Window", HeaderText = "Planned Window", Width = 118 },
            new DataGridViewTextBoxColumn { Name = "PlannedQty", HeaderText = "Planned Qty", Width = 96, DefaultCellStyle = { Alignment = DataGridViewContentAlignment.MiddleRight } },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 112 });

        _dgvTasks.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (_dgvTasks.Rows[e.RowIndex].Tag is not PlanTaskRow row) return;
            var col = _dgvTasks.Columns[e.ColumnIndex].Name;
            if (col == "Status")
            {
                var (bg, fg) = Theme.StatusColors(row.IsBehindPlan ? "BEHIND PLAN" : row.StatusName);
                e.CellStyle!.BackColor = bg;
                e.CellStyle.ForeColor = fg;
                e.CellStyle.Font = Theme.Secondary(8.5f, FontStyle.Bold);
            }
            else if (col == "Priority" && row.PriorityName.Equals("High", StringComparison.OrdinalIgnoreCase))
            {
                e.CellStyle!.BackColor = Theme.AmberSoftBg;
                e.CellStyle.ForeColor = Theme.AmberText;
                e.CellStyle.Font = Theme.Secondary(8.5f, FontStyle.Bold);
            }
        };
        _dgvTasks.SelectionChanged += (_, _) =>
        {
            if (_dgvTasks.SelectedRows.Count > 0 && _dgvTasks.SelectedRows[0].Tag is PlanTaskRow row)
            {
                _selectedTaskId = row.TaskId;
                _gantt?.SetSelectedTask(_selectedTaskId);
            }
        };
        _dgvTasks.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (_dgvTasks.Rows[e.RowIndex].Tag is PlanTaskRow row)
            {
                _selectedTaskId = row.TaskId;
                _gantt?.SetSelectedTask(_selectedTaskId);
                _openTaskDetail(row.TaskId);
            }
        };

        _lblTableEmpty = new Label
        {
            Text = "No tasks match the current filter criteria.",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.TextMuted,
            Visible = false
        };

        var tableHost = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        tableHost.Controls.Add(_dgvTasks);
        tableHost.Controls.Add(_lblTableEmpty);

        tableCard.Controls.Add(tableHost);
        tableCard.Controls.Add(lblTableTitle);

        // Bottom: Finite-Capacity Plan Card
        var planCard = Theme.MakeCard(new Padding(10));
        planCard.Dock = DockStyle.Fill;

        var planHeader = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.White };
        var lblPlanTitle = new Label
        {
            Text = "Finite-capacity Oven Plan (Horizon: Reference time → 21:30)",
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 3)
        };
        var legend = Theme.MakeLegendBar(
            (Theme.SuccessGreen, "Completed"),
            (Theme.MainOrange, "Baking"),
            (Theme.MainBlue, "Placed approved"),
            (Theme.DangerRed, "Late placed"),
            (Theme.DarkPurple, "Reference"));
        legend.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        planHeader.Resize += (_, _) => legend.Location = new Point(Math.Max(340, planHeader.Width - legend.Width), 4);
        planHeader.Controls.AddRange(new Control[] { lblPlanTitle, legend });

        _gantt = new OvenGanttCanvas
        {
            Dock = DockStyle.Fill
        };
        _gantt.BlockClicked += taskId =>
        {
            _selectedTaskId = taskId;
            SelectTaskRowInGrid(taskId);
            _openTaskDetail(taskId);
        };

        // Unscheduled / Blocked queue strip (only visible when blocked tasks exist)
        _blockedCard = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 46,
            Visible = false,
            BackColor = Theme.DangerSoftBg,
            Padding = new Padding(8, 4, 8, 4)
        };
        _lblBlockedList = new Label
        {
            Dock = DockStyle.Fill,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            ForeColor = Theme.DangerRed,
            AutoEllipsis = true
        };
        _blockedCard.Controls.Add(_lblBlockedList);

        // Bottom Summary & Oven Utilisation bar
        var summaryBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 28,
            BackColor = Theme.SubtleBg,
            Padding = new Padding(8, 5, 8, 4)
        };
        summaryBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawLine(pen, 0, 0, summaryBar.Width, 0);
        };
        _lblSummaryLeft = new Label
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };
        _lblSummaryRight = new Label
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.MainBlue
        };
        summaryBar.Controls.Add(_lblSummaryLeft);
        summaryBar.Controls.Add(_lblSummaryRight);

        planCard.Controls.Add(_gantt);
        planCard.Controls.Add(_blockedCard);
        planCard.Controls.Add(summaryBar);
        planCard.Controls.Add(planHeader);

        mainSplit.Controls.Add(tableCard, 0, 0);
        mainSplit.Controls.Add(planCard, 0, 1);

        Controls.Add(mainSplit);
        Controls.Add(filterSpacer);
        Controls.Add(filterCard);
        Controls.Add(kpiRow);
        Controls.Add(_lblError);

        UpdateFilterStyles();
    }

    private static Label AddKpi(TableLayoutPanel parent, int col, string title, Color accent)
    {
        var card = Theme.MakeCard(new Padding(10, 6, 10, 6));
        card.Dock = DockStyle.Fill;
        card.Margin = new Padding(col == 0 ? 0 : 8, 0, 0, 0);
        var bar = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = accent };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0), BackColor = Color.White };
        var lblT = new Label { Text = title, Dock = DockStyle.Top, Height = 18, Font = Theme.Secondary(8.2f, FontStyle.Bold), ForeColor = Theme.TextMuted };
        var lblV = new Label { Text = "0", Dock = DockStyle.Fill, Font = Theme.Title(16f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
        body.Controls.Add(lblV);
        body.Controls.Add(lblT);
        card.Controls.Add(body);
        card.Controls.Add(bar);
        parent.Controls.Add(card, col, 0);
        return lblV;
    }

    private static Button CreatePillButton(string text)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(68, 26),
            Height = 26,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 1, 5, 0),
            Padding = new Padding(6, 0, 6, 0)
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = Theme.BorderGray;
        return btn;
    }

    private void UpdateFilterStyles()
    {
        foreach (var (key, btn) in _statusButtons)
        {
            var active = key.Equals(_selectedStatus, StringComparison.OrdinalIgnoreCase);
            btn.BackColor = active ? Theme.MainBlue : Color.White;
            btn.ForeColor = active ? Color.White : Theme.TextPrimary;
        }
        foreach (var (key, btn) in _priorityButtons)
        {
            var active = key.Equals(_selectedPriority, StringComparison.OrdinalIgnoreCase);
            btn.BackColor = active ? Theme.DarkPurple : Color.White;
            btn.ForeColor = active ? Color.White : Theme.TextPrimary;
        }
    }

    public void RefreshData()
    {
        if (_user.ActiveStoreId <= 0) return;
        try
        {
            var now = BizClock.ReferenceTime();
            _snapshot = SchedulingEngine.BuildPlan(_user.ActiveStoreId, now, _autoScheduleEnabled);
            _lblError.Visible = false;

            // Top 4 KPIs (always store/date totals, unaffected by filters)
            _kpiApproved.Text = _snapshot.KpiApproved.ToString();
            _kpiBaking.Text = _snapshot.KpiBaking.ToString();
            _kpiCompleted.Text = _snapshot.KpiCompleted.ToString();
            _kpiBehind.Text = _snapshot.KpiBehindPlan.ToString();

            // Update filter button counts from full business-date list
            var all = _snapshot.AllTasks;
            _statusButtons["All"].Text = $"All {all.Count}";
            _statusButtons["Approved"].Text = $"Approved {all.Count(t => t.StatusId == DictIds.StApproved)}";
            _statusButtons["Baking"].Text = $"Baking {all.Count(t => t.StatusId == DictIds.BatchBaking)}";
            _statusButtons["Completed"].Text = $"Completed {all.Count(t => t.StatusId == DictIds.StCompleted)}";
            _statusButtons["Cancelled"].Text = $"Cancelled {all.Count(t => t.StatusId == DictIds.StCancelled)}";

            _priorityButtons["All"].Text = $"All {all.Count}";
            _priorityButtons["High"].Text = $"High {all.Count(t => t.PriorityName.Equals("High", StringComparison.OrdinalIgnoreCase))}";
            _priorityButtons["Normal"].Text = $"Normal {all.Count(t => t.PriorityName.Equals("Normal", StringComparison.OrdinalIgnoreCase))}";

            ApplyFilters();

            // Update Gantt, Blocked Queue & Summary
            _gantt.SetPlan(_snapshot, _selectedTaskId);

            if (_snapshot.BlockedTasks.Count > 0)
            {
                _blockedCard.Visible = true;
                var items = _snapshot.BlockedTasks.Select(b =>
                    $"{b.TaskNo} ({b.ProductName}, {b.OvenCode}, needs {b.RequiredMinutes}m — {b.Reason})");
                _lblBlockedList.Text = $"Unscheduled / Blocked Queue ({_snapshot.BlockedTasks.Count}): " + string.Join("  |  ", items);
            }
            else
            {
                _blockedCard.Visible = false;
            }

            var modeLabel = _snapshot.IsAutoScheduled ? "Auto-scheduled" : "Rebalanced (planned order, unplaced)";
            _lblSummaryLeft.Text =
                $"Placed {_snapshot.PlacedCount}   ·   Blocked {_snapshot.BlockedCount}   ·   Late {_snapshot.LateCount}   ·   Changeover {_snapshot.TotalChangeoverMinutes} m   [{modeLabel}]";

            _lblSummaryRight.Text = string.Join("   |   ",
                _snapshot.Lanes.Select(l => $"{l.OvenCode} {l.UtilisationPct:0.0}%"));

            _onRefreshed(_snapshot.ReferenceTime);
        }
        catch (Exception ex)
        {
            _lblError.Text = $"Unable to load bake plan: {ex.Message}";
            _lblError.Visible = true;
        }
    }

    private void ApplyFilters()
    {
        if (_snapshot == null) return;
        var q = _txtSearch.Text.Trim();

        var filtered = _snapshot.AllTasks.Where(t =>
        {
            if (!string.IsNullOrEmpty(q)
                && !t.TaskNo.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !t.ProductName.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!_selectedStatus.Equals("All", StringComparison.OrdinalIgnoreCase)
                && !t.StatusName.Equals(_selectedStatus, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!_selectedPriority.Equals("All", StringComparison.OrdinalIgnoreCase)
                && !t.PriorityName.Equals(_selectedPriority, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }).ToList();

        _lblRowCount.Text = $"Showing {filtered.Count} of {_snapshot.AllTasks.Count} tasks";

        _dgvTasks.SuspendLayout();
        _dgvTasks.Rows.Clear();
        _lblTableEmpty.Visible = filtered.Count == 0;
        _dgvTasks.Visible = filtered.Count > 0;

        int? selIdx = null;
        for (int i = 0; i < filtered.Count; i++)
        {
            var r = filtered[i];
            var idx = _dgvTasks.Rows.Add(
                r.TaskNo,
                r.ProductName,
                $"{r.OvenCode} · {r.OvenName}",
                r.PriorityName,
                Theme.FormatWindow(r.PlannedStart, r.PlannedEnd),
                Theme.FormatQty(r.PlannedQty),
                r.IsBehindPlan ? $"{r.StatusName} (Late {r.BehindMinutes}m)" : r.StatusName);
            _dgvTasks.Rows[idx].Tag = r;
            if (_selectedTaskId.HasValue && r.TaskId == _selectedTaskId.Value)
                selIdx = idx;
        }

        if (selIdx.HasValue)
        {
            _dgvTasks.ClearSelection();
            _dgvTasks.Rows[selIdx.Value].Selected = true;
        }
        _dgvTasks.ResumeLayout();
    }

    private void SelectTaskRowInGrid(int taskId)
    {
        for (int i = 0; i < _dgvTasks.Rows.Count; i++)
        {
            if (_dgvTasks.Rows[i].Tag is PlanTaskRow r && r.TaskId == taskId)
            {
                _dgvTasks.ClearSelection();
                _dgvTasks.Rows[i].Selected = true;
                try { _dgvTasks.FirstDisplayedScrollingRowIndex = i; } catch { }
                break;
            }
        }
    }

    /// <summary>
    /// Double-buffered custom Gantt timeline showing one lane per active oven from 05:00 (or earliest block) to 21:30.
    /// </summary>
    private sealed class OvenGanttCanvas : Control
    {
        private BakePlanSnapshot? _plan;
        private int? _selectedTaskId;
        private readonly List<(RectangleF Rect, ScheduleBlock Block)> _hitRects = new();
        private readonly ToolTip _toolTip = new() { AutoPopDelay = 8000, InitialDelay = 120, ReshowDelay = 100 };
        private int? _hoveredTaskId;

        public event Action<int>? BlockClicked;

        public OvenGanttCanvas()
        {
            DoubleBuffered = true;
            BackColor = Color.White;
            Resize += (_, _) => Invalidate();
        }

        public void SetPlan(BakePlanSnapshot plan, int? selectedTaskId)
        {
            _plan = plan;
            _selectedTaskId = selectedTaskId;
            Invalidate();
        }

        public void SetSelectedTask(int? selectedTaskId)
        {
            _selectedTaskId = selectedTaskId;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var hit = _hitRects.FirstOrDefault(h => h.Rect.Contains(e.Location));
            if (hit.Block != null)
            {
                Cursor = Cursors.Hand;
                if (_hoveredTaskId != hit.Block.TaskId)
                {
                    _hoveredTaskId = hit.Block.TaskId;
                    var b = hit.Block;
                    var tip = $"{b.TaskNo} — {b.ProductName}\n" +
                              $"Status: {b.StatusName}\n" +
                              $"Scheduled: {SchedulingEngine.FormatMinutesOfDay(b.StartMin)} – {SchedulingEngine.FormatMinutesOfDay(b.EndMin)} " +
                              $"(Setup {b.SetupMinutes}m + Bake {b.BakeMinutes}m)";
                    if (b.IsLate) tip += $"\nLate by {b.LateMinutes} m (planned end {SchedulingEngine.FormatMinutesOfDay(b.PlannedEndMin)})";
                    if (b.IsEstimated) tip += "\n* Estimated duration/setup (no capacity record)";
                    _toolTip.SetToolTip(this, tip);
                }
            }
            else
            {
                Cursor = Cursors.Default;
                if (_hoveredTaskId != null)
                {
                    _hoveredTaskId = null;
                    _toolTip.SetToolTip(this, "");
                }
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var hit = _hitRects.FirstOrDefault(h => h.Rect.Contains(e.Location));
            if (hit.Block != null)
            {
                _selectedTaskId = hit.Block.TaskId;
                Invalidate();
                BlockClicked?.Invoke(hit.Block.TaskId);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            _hitRects.Clear();

            if (_plan == null || _plan.Lanes.Count == 0)
            {
                using var br = new SolidBrush(Theme.TextMuted);
                using var f = Theme.Body(9.5f);
                g.DrawString("No active ovens to schedule for this store.", f, br, 16, 24);
                return;
            }

            const int leftMargin = 166;
            const int rightMargin = 20;
            const int topAxisHeight = 28;
            const int bottomPadding = 10;

            var chartLeft = leftMargin;
            var chartWidth = Math.Max(200, Width - leftMargin - rightMargin);
            var chartTop = topAxisHeight;
            var chartHeight = Math.Max(90, Height - topAxisHeight - bottomPadding);

            // Determine axis range: starts at 05:00 (300m) or earlier if any block starts earlier; ends at 21:30 (1290m)
            var earliestBlock = _plan.Lanes.SelectMany(l => l.Blocks).Select(b => (int?)b.StartMin).Min() ?? 300;
            var axisStart = Math.Min(300, (earliestBlock / 60) * 60);
            var axisEnd = Math.Max(SchedulingEngine.HorizonEndMinute, _plan.ReferenceMinute);
            var spanMin = Math.Max(60, axisEnd - axisStart);

            float XOf(int minute) => chartLeft + (float)((minute - axisStart) / (double)spanMin * chartWidth);

            // Draw hourly vertical gridlines & labels
            using var gridPen = new Pen(Theme.BorderGray, 1);
            using var axisFont = Theme.Secondary(7.8f);
            using var axisBrush = new SolidBrush(Theme.TextMuted);

            var firstHour = ((axisStart + 59) / 60) * 60;
            for (int m = firstHour; m <= axisEnd; m += 60)
            {
                var x = XOf(m);
                g.DrawLine(gridPen, x, chartTop, x, chartTop + chartHeight);
                g.DrawString(SchedulingEngine.FormatMinutesOfDay(m), axisFont, axisBrush, x - 16, 6);
            }

            // Draw 21:30 cutoff line
            var xEnd = XOf(SchedulingEngine.HorizonEndMinute);
            using var cutoffPen = new Pen(Theme.DarkGold, 1.5f) { DashStyle = DashStyle.Dot };
            g.DrawLine(cutoffPen, xEnd, chartTop, xEnd, chartTop + chartHeight);
            g.DrawString("21:30", axisFont, new SolidBrush(Theme.DarkGold), xEnd - 18, 6);

            // Draw lanes
            var laneCount = _plan.Lanes.Count;
            var laneHeight = Math.Max(38f, chartHeight / (float)laneCount);

            using var laneBorderPen = new Pen(Theme.BorderGray, 1);
            using var ovenCodeFont = Theme.Body(8.8f, FontStyle.Bold);
            using var ovenNameFont = Theme.Secondary(7.8f);
            using var blockFont = Theme.Secondary(7.6f, FontStyle.Bold);

            for (int i = 0; i < laneCount; i++)
            {
                var lane = _plan.Lanes[i];
                var y = chartTop + i * laneHeight;
                var bgColor = i % 2 == 0 ? Color.White : Theme.SubtleBg;
                using (var bgBr = new SolidBrush(bgColor))
                    g.FillRectangle(bgBr, 0, y, Width, laneHeight);

                g.DrawLine(laneBorderPen, 0, y + laneHeight, Width, y + laneHeight);

                // Oven label on left
                g.DrawString(lane.OvenCode, ovenCodeFont, new SolidBrush(Theme.DarkPurple), 8, y + 6);
                g.DrawString(lane.OvenName, ovenNameFont, axisBrush, 8, y + 22);

                // Draw blocks
                var barTop = y + 8;
                var barHeight = Math.Max(22f, laneHeight - 16);

                foreach (var blk in lane.Blocks)
                {
                    var bx1 = XOf(Math.Clamp(blk.StartMin, axisStart, axisEnd));
                    var bx2 = XOf(Math.Clamp(blk.EndMin, axisStart, axisEnd));
                    var bw = Math.Max(14f, bx2 - bx1);
                    var rect = new RectangleF(bx1, barTop, bw, barHeight);
                    _hitRects.Add((rect, blk));

                    var fill = blk.Kind switch
                    {
                        ScheduleBlockKind.Completed => Theme.SuccessGreen,
                        ScheduleBlockKind.Baking => Theme.MainOrange,
                        ScheduleBlockKind.LatePlaced => Theme.DangerRed,
                        _ => Theme.MainBlue
                    };

                    // Setup portion (if any) drawn with lighter tint on left edge
                    if (blk.SetupMinutes > 0 && blk.EndMin > blk.StartMin)
                    {
                        var setupW = (float)(blk.SetupMinutes / (double)(blk.EndMin - blk.StartMin) * bw);
                        using var setupBr = new HatchBrush(HatchStyle.ForwardDiagonal, Color.FromArgb(180, Color.White), fill);
                        g.FillRectangle(setupBr, rect.X, rect.Y, Math.Min(bw, Math.Max(3f, setupW)), rect.Height);
                        using var bodyBr = new SolidBrush(fill);
                        g.FillRectangle(bodyBr, rect.X + setupW, rect.Y, Math.Max(0f, bw - setupW), rect.Height);
                    }
                    else
                    {
                        using var bodyBr = new SolidBrush(fill);
                        g.FillRectangle(bodyBr, rect);
                    }

                    // Selected outline
                    var isSel = _selectedTaskId.HasValue && _selectedTaskId.Value == blk.TaskId;
                    using var borderPen = new Pen(isSel ? Theme.DarkPurple : Color.White, isSel ? 2.5f : 1f);
                    g.DrawRectangle(borderPen, rect.X, rect.Y, rect.Width, rect.Height);

                    // Label inside block
                    var shortNo = blk.TaskNo.Length > 10 ? blk.TaskNo[^6..] : blk.TaskNo;
                    var tag = blk.IsLate ? $"{shortNo} +{blk.LateMinutes}m" : shortNo;
                    if (blk.IsEstimated) tag += " *Est";

                    var textRect = new RectangleF(rect.X + 3, rect.Y + 3, Math.Max(0, rect.Width - 6), rect.Height - 6);
                    if (textRect.Width >= 24)
                    {
                        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                        g.DrawString(tag, blockFont, Brushes.White, textRect, sf);
                    }
                }
            }

            // Draw Reference Time vertical dashed line
            var xRef = XOf(Math.Clamp(_plan.ReferenceMinute, axisStart, axisEnd));
            using var refPen = new Pen(Theme.DarkPurple, 2f) { DashStyle = DashStyle.Dash };
            g.DrawLine(refPen, xRef, chartTop - 2, xRef, chartTop + chartHeight);
            using var refTagBr = new SolidBrush(Theme.DarkPurple);
            var refTxt = $"Ref {SchedulingEngine.FormatMinutesOfDay(_plan.ReferenceMinute)}";
            g.FillRectangle(refTagBr, xRef - 28, 2, 56, 16);
            g.DrawString(refTxt, Theme.Secondary(7.2f, FontStyle.Bold), Brushes.White, xRef - 25, 3);
        }
    }
}
