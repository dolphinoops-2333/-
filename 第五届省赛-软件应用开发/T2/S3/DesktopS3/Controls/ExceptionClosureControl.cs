using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.9 Exception Closure — manages all 6 categories of exceptions (Equipment, Material, Quality, Safety, Staffing, Delivery),
/// shows 4 KPIs, search + status + category filters with counts, workflow-sorted table, red OVERDUE marker, and Open drawer action.
/// </summary>
public sealed class ExceptionClosureControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openDetail;
    private readonly Action<DateTime> _onRefreshed;

    private readonly Label _kpiActive;
    private readonly Label _kpiOverdue;
    private readonly Label _kpiAssignedInProg;
    private readonly Label _kpiClosedToday;

    private readonly TextBox _txtSearch;
    private readonly Dictionary<string, Button> _statusButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _catButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Label _lblRowCount;
    private readonly DataGridView _dgv;
    private readonly Label _lblEmpty;
    private readonly Label _lblError;

    private string _selectedStatus = "All";
    private string _selectedCategory = "All";
    private ExceptionSnapshot? _snapshot;

    public ExceptionClosureControl(
        CurrentUser user,
        Action<int> openDetail,
        Action<DateTime> onRefreshed)
    {
        _user = user;
        _openDetail = openDetail;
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

        _kpiActive = AddKpi(kpiRow, 0, "Active exceptions", "Submitted / Ack / Assigned / In progress", Theme.MainBlue);
        _kpiOverdue = AddKpi(kpiRow, 1, "Overdue Submitted", "Submitted > 120 minutes", Theme.DangerRed);
        _kpiAssignedInProg = AddKpi(kpiRow, 2, "Assigned or in progress", "Currently being resolved", Theme.MainOrange);
        _kpiClosedToday = AddKpi(kpiRow, 3, "Closed today", "Closed on business date (excl. Cancelled)", Theme.SuccessGreen);

        // 2. Filter Card (Search + Status + 6 Categories with counts)
        var filterCard = Theme.MakeCard(new Padding(10, 8, 10, 8));
        filterCard.Dock = DockStyle.Top;
        filterCard.Height = 84;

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
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        _txtSearch = new TextBox
        {
            Width = 190,
            Font = Theme.Body(9f),
            PlaceholderText = "Exception no or description...",
            Margin = new Padding(0, 2, 10, 0)
        };
        _txtSearch.TextChanged += (_, _) => ApplyFilters();

        var lblStatus = new Label
        {
            Text = "Status:",
            AutoSize = true,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        row1.Controls.AddRange(new Control[] { lblSearch, _txtSearch, lblStatus });

        foreach (var st in new[] { "All", "Submitted", "Acknowledged", "Assigned", "In progress", "Closed", "Cancelled" })
        {
            var btn = CreatePill($"{st} 0");
            btn.Click += (_, _) =>
            {
                _selectedStatus = st;
                UpdateFilterStyles();
                ApplyFilters();
            };
            _statusButtons[st] = btn;
            row1.Controls.Add(btn);
        }

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(0, 4, 0, 0)
        };
        var lblCat = new Label
        {
            Text = "Category:",
            AutoSize = true,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        row2.Controls.Add(lblCat);

        foreach (var cat in new[] { "All" }.Concat(ExceptionService.AllCategories))
        {
            var btn = CreatePill($"{cat} 0");
            btn.Click += (_, _) =>
            {
                _selectedCategory = cat;
                UpdateFilterStyles();
                ApplyFilters();
            };
            _catButtons[cat] = btn;
            row2.Controls.Add(btn);
        }

        _lblRowCount = new Label
        {
            Text = "0 exceptions",
            AutoSize = true,
            Font = Theme.Secondary(8.2f),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(10, 6, 0, 0)
        };
        row2.Controls.Add(_lblRowCount);

        filterCard.Controls.Add(row2);
        filterCard.Controls.Add(row1);

        var spacer = new Panel { Dock = DockStyle.Top, Height = 8, BackColor = Theme.PageBg };

        // 3. Table Card
        var tableCard = Theme.MakeCard(new Padding(12));
        tableCard.Dock = DockStyle.Fill;

        var tableHeader = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.White };
        var lblTitle = new Label
        {
            Text = "Store Exceptions (Ordered by Workflow Status, then Report Time Descending)",
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 3)
        };
        var legend = Theme.MakeLegendBar(
            (Theme.DangerRed, "OVERDUE (>120m Submitted)"),
            (Theme.DarkGold, "Submitted / Ack"),
            (Theme.MainBlue, "Assigned"),
            (Theme.MainOrange, "In progress"),
            (Theme.SuccessGreen, "Closed"),
            (Theme.TextMuted, "Cancelled"));
        legend.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        tableHeader.Resize += (_, _) => legend.Location = new Point(Math.Max(420, tableHeader.Width - legend.Width), 4);
        tableHeader.Controls.AddRange(new Control[] { lblTitle, legend });

        _dgv = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_dgv);
        _dgv.RowTemplate.Height = 42;
        _dgv.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _dgv.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "ExNo", HeaderText = "Exception No", Width = 152 },
            new DataGridViewTextBoxColumn { Name = "Category", HeaderText = "Category", Width = 92 },
            new DataGridViewTextBoxColumn { Name = "Severity", HeaderText = "Severity", Width = 80 },
            new DataGridViewTextBoxColumn { Name = "Desc", HeaderText = "Description", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 170 },
            new DataGridViewTextBoxColumn { Name = "Related", HeaderText = "Related Batch / Oven", Width = 178 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 104 },
            new DataGridViewTextBoxColumn { Name = "Age", HeaderText = "Age", Width = 126 },
            new DataGridViewTextBoxColumn { Name = "Assignee", HeaderText = "Assignee", Width = 114 },
            new DataGridViewButtonColumn { Name = "Open", HeaderText = "Action", Width = 72, Text = "Open", UseColumnTextForButtonValue = true, FlatStyle = FlatStyle.Flat });

        _dgv.CellFormatting += OnCellFormatting;
        _dgv.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (_dgv.Rows[e.RowIndex].Tag is ExceptionRow row)
            {
                if (_dgv.Columns[e.ColumnIndex].Name == "Open" || e.ColumnIndex >= 0)
                    _openDetail(row.ExceptionId);
            }
        };

        _lblEmpty = new Label
        {
            Text = "No exceptions match the current filters.",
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
        tableCard.Controls.Add(tableHeader);

        Controls.Add(tableCard);
        Controls.Add(spacer);
        Controls.Add(filterCard);
        Controls.Add(kpiRow);
        Controls.Add(_lblError);

        UpdateFilterStyles();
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
        var lblS = new Label { Text = sub, Font = Theme.Secondary(7.4f), ForeColor = accent, AutoSize = true, Location = new Point(8, 50) };

        body.Controls.AddRange(new Control[] { lblT, lblV, lblS });
        card.Controls.Add(body);
        card.Controls.Add(bar);
        parent.Controls.Add(card, col, 0);
        return lblV;
    }

    private static Button CreatePill(string text)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(64, 25),
            Height = 25,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Secondary(7.8f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 1, 5, 0),
            Padding = new Padding(5, 0, 5, 0)
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = Theme.BorderGray;
        return btn;
    }

    private void UpdateFilterStyles()
    {
        foreach (var (k, btn) in _statusButtons)
        {
            var active = k.Equals(_selectedStatus, StringComparison.OrdinalIgnoreCase);
            btn.BackColor = active ? Theme.MainBlue : Color.White;
            btn.ForeColor = active ? Color.White : Theme.TextPrimary;
        }
        foreach (var (k, btn) in _catButtons)
        {
            var active = k.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase);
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
            _snapshot = ExceptionService.GetSnapshot(_user.ActiveStoreId, now);
            _lblError.Visible = false;

            _kpiActive.Text = _snapshot.ActiveCount.ToString();
            _kpiOverdue.Text = _snapshot.OverdueSubmittedCount.ToString();
            _kpiAssignedInProg.Text = _snapshot.AssignedOrInProgressCount.ToString();
            _kpiClosedToday.Text = _snapshot.ClosedTodayCount.ToString();

            var all = _snapshot.Rows;
            _statusButtons["All"].Text = $"All {all.Count}";
            foreach (var st in ExceptionService.WorkflowStatuses)
                _statusButtons[st].Text = $"{st} {all.Count(r => r.StatusName.Equals(st, StringComparison.OrdinalIgnoreCase))}";

            _catButtons["All"].Text = $"All {all.Count}";
            foreach (var cat in ExceptionService.AllCategories)
                _catButtons[cat].Text = $"{cat} {all.Count(r => r.CategoryName.Equals(cat, StringComparison.OrdinalIgnoreCase))}";

            ApplyFilters();
            _onRefreshed(_snapshot.ReferenceTime);
        }
        catch (Exception ex)
        {
            _lblError.Text = $"Unable to load exceptions: {ex.Message}";
            _lblError.Visible = true;
        }
    }

    private void ApplyFilters()
    {
        if (_snapshot == null) return;
        var q = _txtSearch.Text.Trim();

        var filtered = _snapshot.Rows.Where(r =>
        {
            if (!string.IsNullOrEmpty(q)
                && !r.ExceptionNo.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !r.Description.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!_selectedStatus.Equals("All", StringComparison.OrdinalIgnoreCase)
                && !r.StatusName.Equals(_selectedStatus, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!_selectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase)
                && !r.CategoryName.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }).ToList();

        _lblRowCount.Text = $"Showing {filtered.Count} of {_snapshot.Rows.Count}";

        _dgv.SuspendLayout();
        _dgv.Rows.Clear();
        _lblEmpty.Visible = filtered.Count == 0;
        _dgv.Visible = filtered.Count > 0;

        foreach (var r in filtered)
        {
            var ageCell = r.IsOverdue ? $"{r.AgeDisplay}  [OVERDUE]" : r.AgeDisplay;
            var idx = _dgv.Rows.Add(
                r.ExceptionNo,
                r.CategoryName,
                r.SeverityName,
                r.Description,
                r.RelatedBatchOven,
                r.StatusName,
                ageCell,
                string.IsNullOrWhiteSpace(r.AssigneeName) ? "Unassigned" : r.AssigneeName,
                "Open");
            _dgv.Rows[idx].Tag = r;
        }
        _dgv.ResumeLayout();
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (_dgv.Rows[e.RowIndex].Tag is not ExceptionRow r) return;

        var col = _dgv.Columns[e.ColumnIndex].Name;
        if (col == "Status")
        {
            var (bg, fg) = Theme.StatusColors(r.StatusName);
            e.CellStyle!.BackColor = bg;
            e.CellStyle.ForeColor = fg;
            e.CellStyle.Font = Theme.Secondary(8.3f, FontStyle.Bold);
        }
        else if (col == "Age" && r.IsOverdue)
        {
            e.CellStyle!.BackColor = Theme.DangerSoftBg;
            e.CellStyle.ForeColor = Theme.DangerRed;
            e.CellStyle.Font = Theme.Secondary(8.3f, FontStyle.Bold);
        }
        else if (col == "Severity")
        {
            var (bg, fg) = Theme.StatusColors(r.SeverityName);
            e.CellStyle!.BackColor = bg;
            e.CellStyle.ForeColor = fg;
            e.CellStyle.Font = Theme.Secondary(8.2f, FontStyle.Bold);
        }
        else if (col == "Open")
        {
            e.CellStyle!.BackColor = Theme.MainBlue;
            e.CellStyle.ForeColor = Color.White;
            e.CellStyle.Font = Theme.Secondary(8.2f, FontStyle.Bold);
        }
    }
}
