using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.7 Task Detail — pure read-only slide-over drawer.
/// Displays task header, quantity conservation bar, data conditions (deleted batches / reversed reports / negative remaining),
/// batches, freshness checks, linked exceptions, and batch status history.
/// </summary>
public sealed class TaskDetailDrawer : UserControl
{
    public TaskDetailDrawer(CurrentUser user, int taskId, Action onClose)
    {
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        Font = Theme.Body();
        Theme.EnableDoubleBuffer(this);

        // Top Bar
        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 52,
            BackColor = Theme.DarkPurple,
            Padding = new Padding(16, 10, 14, 10)
        };
        var lblHeader = new Label
        {
            Text = "Task Detail (Read-only)",
            Font = Theme.Title(12.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(16, 14)
        };
        var btnClose = Theme.MakeSecondaryButton("Close", 80, 30);
        btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnClose.Click += (_, _) => onClose();
        topBar.Resize += (_, _) => btnClose.Location = new Point(topBar.Width - btnClose.Width - 14, 11);
        topBar.Controls.AddRange(new Control[] { lblHeader, btnClose });

        // Scrollable body
        var scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Theme.PageBg,
            Padding = new Padding(14)
        };

        Controls.Add(scrollHost);
        Controls.Add(topBar);

        try
        {
            var data = TaskDetailService.GetTaskDetail(taskId, user.ActiveStoreId, BizClock.ReferenceTime());
            lblHeader.Text = $"Task Detail — {data.TaskNo}";
            BuildBody(scrollHost, data);
        }
        catch (Exception ex)
        {
            scrollHost.Controls.Add(new Label
            {
                Text = $"Unable to load task detail: {ex.Message}",
                Dock = DockStyle.Top,
                Height = 60,
                ForeColor = Theme.DangerRed,
                Font = Theme.Body(10f, FontStyle.Bold),
                Padding = new Padding(12)
            });
        }
    }

    private static void BuildBody(Panel host, TaskDetailData d)
    {
        var stack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Theme.PageBg
        };
        host.Resize += (_, _) =>
        {
            var w = Math.Max(520, host.ClientSize.Width - 36);
            foreach (Control c in stack.Controls) c.Width = w;
        };

        // 1. Header Info Card
        var hdrCard = Theme.MakeCard(new Padding(14, 10, 14, 10));
        hdrCard.Width = 680;
        hdrCard.Height = 128;
        hdrCard.Margin = new Padding(0, 0, 0, 10);

        var titleRow = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.White };
        var lblNo = new Label
        {
            Text = $"{d.TaskNo}  ·  {d.ProductName}",
            Font = Theme.Title(12f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 2)
        };
        var (stBg, stFg) = Theme.StatusColors(d.StatusName);
        var stBadge = Theme.MakeBadge(d.StatusName, stBg, stFg);
        stBadge.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        titleRow.Resize += (_, _) => stBadge.Location = new Point(titleRow.Width - stBadge.Width, 3);
        titleRow.Controls.AddRange(new Control[] { lblNo, stBadge });

        var infoGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = Color.White,
            Padding = new Padding(0, 6, 0, 0)
        };
        for (int c = 0; c < 3; c++) infoGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        infoGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        infoGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        AddField(infoGrid, 0, 0, "Oven", $"{d.OvenCode} · {d.OvenName}");
        AddField(infoGrid, 1, 0, "Store", d.StoreCode);
        AddField(infoGrid, 2, 0, "Priority", d.PriorityName);
        AddField(infoGrid, 0, 1, "Planned Window", $"{Theme.FormatDate(d.PlannedStart)} {Theme.FormatWindow(d.PlannedStart, d.PlannedEnd)}");
        AddField(infoGrid, 1, 1, "Assigned Baker", d.AssignedBakerName);
        AddField(infoGrid, 2, 1, "Elapsed Time", Theme.FormatElapsed(d.ElapsedMinutes));

        hdrCard.Controls.Add(infoGrid);
        hdrCard.Controls.Add(titleRow);
        stack.Controls.Add(hdrCard);

        // 2. Data Conditions Warning Banner (if negative remaining, deleted batches, or reversed reports)
        if (d.DataConditions.Count > 0)
        {
            var warnCard = Theme.MakeCard(new Padding(12, 8, 12, 8), Theme.DangerSoftBg);
            warnCard.Width = 680;
            warnCard.AutoSize = true;
            warnCard.Margin = new Padding(0, 0, 0, 10);
            var lblWarn = new Label
            {
                Text = "Data Condition Notice:\n" + string.Join("\n", d.DataConditions.Select(x => "• " + x)),
                AutoSize = true,
                MaximumSize = new Size(640, 0),
                Font = Theme.Secondary(8.4f, FontStyle.Bold),
                ForeColor = Theme.DangerRed
            };
            warnCard.Controls.Add(lblWarn);
            stack.Controls.Add(warnCard);
        }

        // 3. Quantity Conservation Card (proportional bar: Green Good / Orange Rework / Red Waste / Grey Remaining)
        var qtyCard = Theme.MakeCard(new Padding(14, 10, 14, 10));
        qtyCard.Width = 680;
        qtyCard.Height = 116;
        qtyCard.Margin = new Padding(0, 0, 0, 10);

        var lblQtyTitle = new Label
        {
            Text = $"Quantity Conservation   (Planned: {Theme.FormatQty(d.PlannedQty)}  =  Good: {Theme.FormatQty(d.GoodQty)}  +  Rework: {Theme.FormatQty(d.ReworkQty)}  +  Waste: {Theme.FormatQty(d.WasteQty)}  +  Remaining: {Theme.FormatQty(d.DisplayRemainingQty)})",
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Body(9f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        var barPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 26,
            Margin = new Padding(0, 6, 0, 6),
            BackColor = Theme.GraySoftBg
        };
        barPanel.Paint += (_, e) =>
        {
            var total = d.GoodQty + d.ReworkQty + d.WasteQty + d.DisplayRemainingQty;
            if (total <= 0m) total = Math.Max(1m, d.PlannedQty);

            var segments = new (decimal Qty, Color Color)[]
            {
                (d.GoodQty, Theme.SuccessGreen),
                (d.ReworkQty, Theme.MainOrange),
                (d.WasteQty, Theme.DangerRed),
                (d.DisplayRemainingQty, ColorTranslator.FromHtml("#9AA7B8"))
            };

            float x = 0f;
            foreach (var (q, col) in segments)
            {
                if (q <= 0m) continue;
                var w = (float)(q / total * barPanel.Width);
                using var br = new SolidBrush(col);
                e.Graphics.FillRectangle(br, x, 0, w, barPanel.Height);
                x += w;
            }
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, barPanel.Width - 1, barPanel.Height - 1);
        };

        var qtyLegend = Theme.MakeLegendBar(
            (Theme.SuccessGreen, $"Good ({Theme.FormatQty(d.GoodQty)})"),
            (Theme.MainOrange, $"Rework ({Theme.FormatQty(d.ReworkQty)})"),
            (Theme.DangerRed, $"Waste ({Theme.FormatQty(d.WasteQty)})"),
            (ColorTranslator.FromHtml("#9AA7B8"), $"Remaining ({Theme.FormatQty(d.DisplayRemainingQty)})"));
        qtyLegend.Dock = DockStyle.Bottom;

        qtyCard.Controls.Add(qtyLegend);
        qtyCard.Controls.Add(barPanel);
        qtyCard.Controls.Add(lblQtyTitle);
        stack.Controls.Add(qtyCard);

        // 4. Batches Grid
        stack.Controls.Add(BuildSectionGrid(
            "Batches",
            d.Batches.Count == 0 ? "No batches recorded for this task." : null,
            dgv =>
            {
                dgv.Columns.AddRange(
                    new DataGridViewTextBoxColumn { HeaderText = "Batch No", Width = 140 },
                    new DataGridViewTextBoxColumn { HeaderText = "Status", Width = 96 },
                    new DataGridViewTextBoxColumn { HeaderText = "Planned", Width = 64 },
                    new DataGridViewTextBoxColumn { HeaderText = "Good", Width = 58 },
                    new DataGridViewTextBoxColumn { HeaderText = "Rework", Width = 60 },
                    new DataGridViewTextBoxColumn { HeaderText = "Waste", Width = 58 },
                    new DataGridViewTextBoxColumn { HeaderText = "Bake Time", Width = 118 },
                    new DataGridViewTextBoxColumn { HeaderText = "Expiry Time", Width = 118 },
                    new DataGridViewTextBoxColumn { HeaderText = "MD Lvl", Width = 58 },
                    new DataGridViewTextBoxColumn { HeaderText = "Grade", Width = 68 },
                    new DataGridViewTextBoxColumn { HeaderText = "Shelf Share", Width = 78 });
                foreach (var b in d.Batches)
                {
                    var idx = dgv.Rows.Add(
                        b.BatchNo, b.StatusName,
                        Theme.FormatQty(b.PlannedQty), Theme.FormatQty(b.GoodQty),
                        Theme.FormatQty(b.ReworkQty), Theme.FormatQty(b.WasteQty),
                        Theme.FormatDateTime(b.BakedAt), Theme.FormatDateTime(b.ExpiryAt),
                        b.MarkdownLevel > 0 ? $"L{b.MarkdownLevel}" : "None",
                        b.FreshnessGrade, b.RemainingShareDisplay);
                    if (b.IsDeleted)
                    {
                        dgv.Rows[idx].DefaultCellStyle.BackColor = Theme.DangerSoftBg;
                        dgv.Rows[idx].DefaultCellStyle.ForeColor = Theme.DangerRed;
                    }
                }
            },
            Math.Clamp(80 + d.Batches.Count * 34, 110, 210)));

        // 5. Freshness Checks Grid (descending check time)
        stack.Controls.Add(BuildSectionGrid(
            "Freshness Checks (Most Recent First)",
            d.FreshnessChecks.Count == 0 ? "No freshness checks recorded for this task." : null,
            dgv =>
            {
                dgv.Columns.AddRange(
                    new DataGridViewTextBoxColumn { HeaderText = "Check No", Width = 148 },
                    new DataGridViewTextBoxColumn { HeaderText = "Check Time", Width = 132 },
                    new DataGridViewTextBoxColumn { HeaderText = "Inspector", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 110 },
                    new DataGridViewTextBoxColumn { HeaderText = "Conclusion", Width = 94 },
                    new DataGridViewTextBoxColumn { HeaderText = "Score", Width = 74 });
                foreach (var c in d.FreshnessChecks)
                {
                    dgv.Rows.Add(c.CheckNo, Theme.FormatDateTime(c.CheckTime), c.InspectorName, c.Conclusion, c.Score.ToString("0.00"));
                }
            },
            Math.Clamp(80 + d.FreshnessChecks.Count * 34, 105, 190)));

        // 6. Linked Exceptions Grid
        stack.Controls.Add(BuildSectionGrid(
            "Linked Exceptions",
            d.LinkedExceptions.Count == 0 ? "No exceptions linked to batches of this task." : null,
            dgv =>
            {
                dgv.Columns.AddRange(
                    new DataGridViewTextBoxColumn { HeaderText = "Exception No", Width = 152 },
                    new DataGridViewTextBoxColumn { HeaderText = "Batch No", Width = 140 },
                    new DataGridViewTextBoxColumn { HeaderText = "Category", Width = 100 },
                    new DataGridViewTextBoxColumn { HeaderText = "Status", Width = 104 },
                    new DataGridViewTextBoxColumn { HeaderText = "Age", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 80 });
                foreach (var ex in d.LinkedExceptions)
                {
                    dgv.Rows.Add(ex.ExceptionNo, ex.BatchNo, ex.Category, ex.StatusName, ex.AgeDisplay);
                }
            },
            Math.Clamp(80 + d.LinkedExceptions.Count * 34, 100, 180)));

        // 7. Batch Status History Grid (ordered by batch then seq_no ASC)
        stack.Controls.Add(BuildSectionGrid(
            "Status History",
            d.StatusHistory.Count == 0 ? "No batch status history recorded." : null,
            dgv =>
            {
                dgv.Columns.AddRange(
                    new DataGridViewTextBoxColumn { HeaderText = "Batch No", Width = 136 },
                    new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 44 },
                    new DataGridViewTextBoxColumn { HeaderText = "Action", Width = 138 },
                    new DataGridViewTextBoxColumn { HeaderText = "From Status", Width = 92 },
                    new DataGridViewTextBoxColumn { HeaderText = "To Status", Width = 92 },
                    new DataGridViewTextBoxColumn { HeaderText = "Employee", Width = 114 },
                    new DataGridViewTextBoxColumn { HeaderText = "Time", Width = 122 });
                foreach (var h in d.StatusHistory)
                {
                    dgv.Rows.Add(h.BatchNo, h.SeqNo, h.ActionCode, h.FromStatus, h.ToStatus, h.EmployeeName, Theme.FormatDateTime(h.ActionTime));
                }
            },
            Math.Clamp(84 + d.StatusHistory.Count * 34, 120, 260)));

        host.Controls.Add(stack);
    }

    private static void AddField(TableLayoutPanel parent, int col, int row, string label, string value)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var l1 = new Label { Text = label, Dock = DockStyle.Top, Height = 15, Font = Theme.Secondary(7.6f, FontStyle.Bold), ForeColor = Theme.TextMuted };
        var l2 = new Label { Text = value, Dock = DockStyle.Fill, Font = Theme.Body(8.8f, FontStyle.Bold), ForeColor = Theme.TextPrimary, AutoEllipsis = true };
        p.Controls.Add(l2);
        p.Controls.Add(l1);
        parent.Controls.Add(p, col, row);
    }

    private static Panel BuildSectionGrid(string title, string? emptyMessage, Action<DataGridView> configure, int height)
    {
        var card = Theme.MakeCard(new Padding(10));
        card.Width = 680;
        card.Height = emptyMessage != null ? 78 : height;
        card.Margin = new Padding(0, 0, 0, 10);

        var lbl = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Title(10f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        if (emptyMessage != null)
        {
            var emp = new Label
            {
                Text = emptyMessage,
                Dock = DockStyle.Fill,
                ForeColor = Theme.TextMuted,
                Font = Theme.Body(9f, FontStyle.Italic),
                TextAlign = ContentAlignment.MiddleLeft
            };
            card.Controls.Add(emp);
            card.Controls.Add(lbl);
            return card;
        }

        var dgv = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(dgv);
        configure(dgv);
        card.Controls.Add(dgv);
        card.Controls.Add(lbl);
        return card;
    }
}
