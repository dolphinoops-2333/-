using System.Globalization;
using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.8 Exception Closure — 4 KPIs, search/status/category tabs with counts, sorted table, and overdue OPEN highlighting.
/// </summary>
public sealed class ExceptionClosureControl : UserControl
{
    private readonly CurrentUser _user;
    private readonly Action<int> _openException;

    private List<ExceptionListItem> _allExceptions = new();
    private DateTime _lastLoadedAt = DateTime.Now;
    private string _selectedCategory = "ALL"; // ALL | EX_EQUIP | EX_MATERIAL | EX_QUALITY

    private readonly Label _kpiActive;
    private readonly Label _kpiOverdue;
    private readonly Label _kpiAssignedProc;
    private readonly Label _kpiClosedToday;

    private readonly TextBox _txtSearch;
    private readonly ComboBox _cmbStatus;
    private readonly Button _tabAll;
    private readonly Button _tabEquip;
    private readonly Button _tabMaterial;
    private readonly Button _tabQuality;
    private readonly Label _lblCount;
    private readonly DataGridView _grid;

    public ExceptionClosureControl(CurrentUser user, Action<int> openException)
    {
        _user = user;
        _openException = openException;

        Dock = DockStyle.Fill;
        BackColor = Theme.PageBg;
        Padding = new Padding(16, 12, 16, 12);
        Font = Theme.Body();
        Theme.EnableDoubleBuffer(this);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.PageBg
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 84)); // 4 KPIs
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74)); // Filters + category tabs + legend
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // Exception register grid

        // ---- Row 0: 4 KPIs ----
        var kpiRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
        for (var i = 0; i < 4; i++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

        kpiRow.Controls.Add(MakeKpiCard("Active exceptions", "OPEN / ACKNOWLEDGED / ASSIGNED / PROCESSING", Theme.MainBlue, out _kpiActive, 0), 0, 0);
        kpiRow.Controls.Add(MakeKpiCard("Overdue OPEN", "OPEN age > 120 minutes", Theme.DangerRed, out _kpiOverdue, 4), 1, 0);
        kpiRow.Controls.Add(MakeKpiCard("Assigned / processing", "Assigned / In processing", Theme.DarkBlue, out _kpiAssignedProc, 4), 2, 0);
        kpiRow.Controls.Add(MakeKpiCard("Closed today", "Current business date (excl. CANCELLED)", Theme.SuccessGreen, out _kpiClosedToday, 4, true), 3, 0);

        // ---- Row 1: Filters & Category Tabs ----
        var filterCard = Theme.MakeCard(new Padding(10, 6, 10, 6));
        filterCard.Dock = DockStyle.Fill;
        filterCard.Margin = new Padding(0, 0, 0, 8);

        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };

        topBar.Controls.Add(new Label { Text = "Search:", AutoSize = true, Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.TextMuted, Margin = new Padding(0, 7, 4, 0) });
        _txtSearch = new TextBox { Width = 210, Font = Theme.Body(9f), BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 4, 12, 0), PlaceholderText = "No / Type / Desc / WO / Product..." };
        _txtSearch.TextChanged += (_, _) => ApplyFilters();
        topBar.Controls.Add(_txtSearch);

        topBar.Controls.Add(new Label { Text = "Status:", AutoSize = true, Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.TextMuted, Margin = new Padding(0, 7, 4, 0) });
        _cmbStatus = new ComboBox { Width = 132, DropDownStyle = ComboBoxStyle.DropDownList, Font = Theme.Body(8.8f), Margin = new Padding(0, 3, 14, 0) };
        _cmbStatus.Items.AddRange(new object[] { "All", "OPEN", "ACKNOWLEDGED", "ASSIGNED", "PROCESSING", "CLOSED", "CANCELLED" });
        _cmbStatus.SelectedIndex = 0;
        _cmbStatus.SelectedIndexChanged += (_, _) => ApplyFilters();
        topBar.Controls.Add(_cmbStatus);

        _tabAll = MakeCatTab("All (0)", "ALL");
        _tabEquip = MakeCatTab("Equipment (0)", "EX_EQUIP");
        _tabMaterial = MakeCatTab("Material (0)", "EX_MATERIAL");
        _tabQuality = MakeCatTab("Quality (0)", "EX_QUALITY");
        topBar.Controls.AddRange(new Control[] { _tabAll, _tabEquip, _tabMaterial, _tabQuality });

        _lblCount = new Label { Text = "0 of 0", AutoSize = true, Font = Theme.Secondary(8.5f, FontStyle.Bold), ForeColor = Theme.TextMuted, Margin = new Padding(10, 7, 0, 0) };
        topBar.Controls.Add(_lblCount);

        var legendPanel = new Panel { Dock = DockStyle.Bottom, Height = 22, BackColor = Color.White };
        var legend = Theme.MakeLegendBar(
            (Theme.DangerRed, "OPEN > 2h overdue (display-only)"),
            (Theme.MainOrange, "OPEN / ACKNOWLEDGED"),
            (Theme.DarkBlue, "ASSIGNED / PROCESSING"),
            (Theme.SuccessGreen, "CLOSED"),
            (Theme.TextMuted, "CANCELLED (not counted as closed)"));
        legend.Location = new Point(0, 1);
        legendPanel.Controls.Add(legend);

        filterCard.Controls.Add(legendPanel);
        filterCard.Controls.Add(topBar);

        // ---- Row 2: Exception Register Grid ----
        var gridCard = Theme.MakeCard(new Padding(8));
        gridCard.Dock = DockStyle.Fill;

        var hdr = new Panel { Dock = DockStyle.Top, Height = 26, BackColor = Color.White };
        hdr.Controls.Add(new Label { Text = "Exception register", Font = Theme.Title(10.5f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(2, 2) });

        _grid = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(_grid);
        _grid.AutoGenerateColumns = false;
        _grid.RowTemplate.Height = 36;
        _grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "ExNoType", HeaderText = "Exception No / Type", Width = 176 },
            new DataGridViewTextBoxColumn { Name = "Cat", HeaderText = "Category", Width = 86 },
            new DataGridViewTextBoxColumn { Name = "Desc", HeaderText = "Description", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 180 },
            new DataGridViewTextBoxColumn { Name = "Target", HeaderText = "Work Order / Batch / Line / Station", Width = 230 },
            new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", Width = 104 },
            new DataGridViewTextBoxColumn { Name = "Age", HeaderText = "Age", Width = 128 },
            new DataGridViewTextBoxColumn { Name = "Assignee", HeaderText = "Assignee", Width = 96 },
            new DataGridViewButtonColumn { Name = "Open", HeaderText = "Action", Text = "Open", UseColumnTextForButtonValue = true, Width = 64, FlatStyle = FlatStyle.Flat }
        );
        _grid.CellClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is ExceptionListItem item)
            {
                if (_grid.Columns[e.ColumnIndex].Name == "Open")
                    _openException(item.Id);
            }
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is ExceptionListItem item)
                _openException(item.Id);
        };

        gridCard.Controls.Add(_grid);
        gridCard.Controls.Add(hdr);

        root.Controls.Add(kpiRow, 0, 0);
        root.Controls.Add(filterCard, 0, 1);
        root.Controls.Add(gridCard, 0, 2);
        Controls.Add(root);

        UpdateTabStyles();
    }

    private Button MakeCatTab(string text, string categoryKey)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Secondary(8.3f, FontStyle.Bold),
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 3, 6, 0),
            Padding = new Padding(6, 0, 6, 0)
        };
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = Theme.BorderGray;
        btn.Click += (_, _) =>
        {
            _selectedCategory = categoryKey;
            UpdateTabStyles();
            ApplyFilters();
        };
        return btn;
    }

    private void UpdateTabStyles()
    {
        var tabs = new[] { (_tabAll, "ALL"), (_tabEquip, "EX_EQUIP"), (_tabMaterial, "EX_MATERIAL"), (_tabQuality, "EX_QUALITY") };
        foreach (var (btn, key) in tabs)
        {
            var active = _selectedCategory == key;
            btn.BackColor = active ? Theme.MainBlue : Color.White;
            btn.ForeColor = active ? Color.White : Theme.TextPrimary;
            btn.FlatAppearance.BorderColor = active ? Theme.MainBlue : Theme.BorderGray;
        }
    }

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
            _lastLoadedAt = DateTime.Now;
            var (items, kpi) = ExceptionService.LoadList(_user, _lastLoadedAt);
            _allExceptions = items;

            _kpiActive.Text = kpi.ActiveCount.ToString(CultureInfo.InvariantCulture);
            _kpiOverdue.Text = kpi.OverdueOpenCount.ToString(CultureInfo.InvariantCulture);
            _kpiOverdue.ForeColor = kpi.OverdueOpenCount > 0 ? Theme.DangerRed : Theme.DarkPurple;
            _kpiAssignedProc.Text = $"{kpi.AssignedCount} / {kpi.ProcessingCount}";
            _kpiClosedToday.Text = kpi.ClosedTodayCount.ToString(CultureInfo.InvariantCulture);

            ApplyFilters();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to load exceptions: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ApplyFilters()
    {
        var q = (_txtSearch.Text ?? "").Trim();
        var status = _cmbStatus.SelectedItem?.ToString() ?? "All";

        IEnumerable<ExceptionListItem> baseFiltered = _allExceptions;
        if (!string.IsNullOrEmpty(q))
        {
            baseFiltered = baseFiltered.Where(e =>
                e.ExceptionNo.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.TypeName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (e.OrderNo?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || (e.ProductCode?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || (e.ProductName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        if (status != "All")
            baseFiltered = baseFiltered.Where(e => e.StatusCode.Equals(status, StringComparison.OrdinalIgnoreCase));

        var baseList = baseFiltered.ToList();

        // Update category tab counts
        _tabAll.Text = $"All ({baseList.Count})";
        _tabEquip.Text = $"Equipment ({baseList.Count(x => x.CategoryCode == "EX_EQUIP")})";
        _tabMaterial.Text = $"Material ({baseList.Count(x => x.CategoryCode == "EX_MATERIAL")})";
        _tabQuality.Text = $"Quality ({baseList.Count(x => x.CategoryCode == "EX_QUALITY")})";

        var finalList = _selectedCategory == "ALL"
            ? baseList
            : baseList.Where(x => x.CategoryCode == _selectedCategory).ToList();

        _lblCount.Text = $"{finalList.Count} of {_allExceptions.Count}";

        _grid.SuspendLayout();
        try
        {
            _grid.Rows.Clear();
            var rows = new DataGridViewRow[finalList.Count];
            for (var i = 0; i < finalList.Count; i++)
            {
                var ex = finalList[i];
                var targetParts = new List<string>();
                if (!string.IsNullOrEmpty(ex.OrderNo)) targetParts.Add(ex.OrderNo);
                if (!string.IsNullOrEmpty(ex.BatchNo)) targetParts.Add(ex.BatchNo);
                if (!string.IsNullOrEmpty(ex.LineCode)) targetParts.Add(ex.LineCode);
                if (!string.IsNullOrEmpty(ex.StationCode)) targetParts.Add(ex.StationCode);

                var ageText = Theme.FormatAge(ex.CreatedAt, _lastLoadedAt);
                if (ex.IsOverdueOpen) ageText += " · OPEN > 2h";

                var row = new DataGridViewRow { Tag = ex };
                row.CreateCells(_grid,
                    $"{ex.ExceptionNo}\n{ex.TypeName}",
                    ex.CategoryName,
                    ex.Description,
                    targetParts.Count > 0 ? string.Join(" · ", targetParts) : "—",
                    ex.StatusName,
                    ageText,
                    ex.AssigneeName ?? "—",
                    "Open");

                var (_, stFg) = Theme.StatusColors(ex.StatusCode);
                row.Cells[4].Style.ForeColor = stFg;
                row.Cells[4].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);

                if (ex.IsOverdueOpen)
                {
                    row.DefaultCellStyle.BackColor = Theme.DangerSoftBg;
                    row.Cells[5].Style.ForeColor = Theme.DangerRed;
                    row.Cells[5].Style.Font = Theme.Secondary(8.5f, FontStyle.Bold);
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
