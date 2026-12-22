using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.7 Work Order Detail slide-over drawer — quantity conservation, planning position, actions, batches (release/freeze), operations, materials, history.
/// </summary>
public sealed class WorkOrderDetailDrawer : UserControl
{
    private readonly CurrentUser _user;
    private readonly int _workOrderId;
    private readonly Action _onClose;
    private readonly Action _onMutated;
    private readonly Panel _scrollBody;

    public WorkOrderDetailDrawer(CurrentUser user, int workOrderId, Action onClose, Action onMutated)
    {
        _user = user;
        _workOrderId = workOrderId;
        _onClose = onClose;
        _onMutated = onMutated;

        BackColor = Color.White;
        Font = Theme.Body();
        Theme.EnableDoubleBuffer(this);

        _scrollBody = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Color.White,
            Padding = new Padding(16, 12, 16, 20)
        };
        Theme.EnableDoubleBuffer(_scrollBody);
        Controls.Add(_scrollBody);

        Reload();
    }

    public void Reload()
    {
        try
        {
            var detail = WorkOrderService.LoadDetail(_user, _workOrderId);
            Render(detail);
        }
        catch (Exception ex)
        {
            _scrollBody.Controls.Clear();
            var top = BuildTopBar("Work Order Detail", "ERROR");
            var err = new Label
            {
                Text = ex.Message,
                ForeColor = Theme.DangerRed,
                AutoSize = true,
                Location = new Point(16, 68)
            };
            _scrollBody.Controls.AddRange(new Control[] { top, err });
        }
    }

    private Panel BuildTopBar(string title, string statusCode, string? statusName = null)
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 48,
            BackColor = Theme.SubtleBg,
            Padding = new Padding(16, 8, 16, 8)
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawLine(pen, 0, bar.Height - 1, bar.Width, bar.Height - 1);
        };

        var lbl = new Label
        {
            Text = title,
            Font = Theme.Title(13f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(16, 12)
        };
        var (bg, fg) = Theme.StatusColors(statusCode);
        var badge = Theme.MakeBadge(statusName ?? statusCode, bg, fg);
        badge.Location = new Point(lbl.Right + 140, 14);

        var btnClose = Theme.MakeSecondaryButton("Close", 74, 30);
        btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnClose.Click += (_, _) => _onClose();
        bar.Resize += (_, _) => btnClose.Location = new Point(Math.Max(200, bar.Width - 90), 9);

        bar.Controls.AddRange(new Control[] { lbl, badge, btnClose });
        void PlaceBadge() => badge.Location = new Point(lbl.Left + lbl.PreferredWidth + 12, 14);
        lbl.Resize += (_, _) => PlaceBadge();
        PlaceBadge();
        return bar;
    }

    private void Render(WorkOrderDetailModel model)
    {
        var wo = model.Order;
        SuspendLayout();
        try
        {
            foreach (Control c in Controls.Cast<Control>().ToList())
            {
                if (c != _scrollBody)
                {
                    Controls.Remove(c);
                    c.Dispose();
                }
            }
            foreach (Control c in _scrollBody.Controls) c.Dispose();
            _scrollBody.Controls.Clear();

            var topBar = BuildTopBar(wo.OrderNo, wo.StatusCode, wo.StatusName);
            Controls.Add(topBar);
            topBar.BringToFront();
            _scrollBody.BringToFront();

            var stack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.White,
                Location = new Point(12, 8),
                Width = Math.Max(560, _scrollBody.ClientSize.Width - 36)
            };

            void ResizeStack()
            {
                var w = Math.Max(560, _scrollBody.ClientSize.Width - 36);
                stack.Width = w;
                foreach (Control child in stack.Controls)
                    child.Width = w;
            }
            _scrollBody.Resize += (_, _) => ResizeStack();

            var cardW = stack.Width;

            // 1. Header Info Grid + Product Image (fallback no-picture.png)
            stack.Controls.Add(BuildHeaderCard(wo, model.ProductImageUrl, cardW));

            // 2. Quantity Conservation Bar
            stack.Controls.Add(BuildQuantityCard(wo, cardW));

            // 3. Planning Position (RELEASED / STARTED / PAUSED)
            if (model.PlanPosition != null)
                stack.Controls.Add(BuildPlanningCard(wo, model.PlanPosition, cardW));

            // 4. Work Order Actions
            stack.Controls.Add(BuildActionsCard(model, cardW));

            // 5. Batches (with Release & Freeze)
            stack.Controls.Add(BuildBatchesCard(model, cardW));

            // 6. Operations
            stack.Controls.Add(BuildOperationsCard(model.Operations, cardW));

            // 7. Material Issue
            stack.Controls.Add(BuildMaterialIssueCard(model.MaterialIssues, cardW));

            // 8. Status History
            stack.Controls.Add(BuildHistoryCard(model.StatusHistory, cardW));

            _scrollBody.Controls.Add(stack);
            ResizeStack();
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private Control BuildHeaderCard(WorkOrderSummaryItem wo, string? imgUrl, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.Height = 128;
        card.Margin = new Padding(0, 0, 0, 10);

        var pic = new PictureBox
        {
            Image = Theme.LoadImageOrFallback(imgUrl),
            SizeMode = PictureBoxSizeMode.Zoom,
            Location = new Point(12, 16),
            Size = new Size(76, 76),
            BackColor = Theme.SubtleBg,
            BorderStyle = BorderStyle.FixedSingle
        };

        var tbl = new TableLayoutPanel
        {
            Location = new Point(100, 8),
            Size = new Size(width - 114, 112),
            ColumnCount = 2,
            RowCount = 2,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.White
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        tbl.Controls.Add(InfoBlock("Product", $"{wo.ProductName} ({wo.ProductCode} · {wo.UnitCode})"), 0, 0);
        tbl.Controls.Add(InfoBlock("Line / Workshop", $"{wo.LineCode} {wo.LineName} · {wo.WorkshopCode} {wo.WorkshopName}"), 1, 0);
        tbl.Controls.Add(InfoBlock("Planned window / Actual start",
            $"{Theme.FormatDateTime(wo.PlannedStart)} → {Theme.FormatDateTime(wo.PlannedEnd)}\nActual start: {Theme.FormatDateTime(wo.ActualStart)}"), 0, 1);
        tbl.Controls.Add(InfoBlock("Priority / Customer / Source",
            $"{wo.PriorityName} · Customer {wo.CustomerLevelCode}\nSource: {wo.SourceOrderNo}"), 1, 1);

        card.Controls.AddRange(new Control[] { pic, tbl });
        return card;
    }

    private static Control InfoBlock(string title, string value)
    {
        var p = new Panel { Dock = DockStyle.Fill, Margin = new Padding(4, 2, 4, 2), BackColor = Color.White };
        var l1 = new Label { Text = title, Font = Theme.Secondary(7.8f, FontStyle.Bold), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(0, 0) };
        var l2 = new Label { Text = value, Font = Theme.Body(8.6f), ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(0, 16) };
        p.Controls.AddRange(new Control[] { l1, l2 });
        return p;
    }

    private Control BuildQuantityCard(WorkOrderSummaryItem wo, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.Height = 114;
        card.Margin = new Padding(0, 0, 0, 10);

        var title = new Label
        {
            Text = $"Quantity conservation  (Planned {Theme.FormatQty(wo.PlannedQty)} {wo.UnitCode} = Good + Rework + Scrap + Remaining)",
            Font = Theme.Title(9.8f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(12, 8)
        };

        var barPanel = new Panel
        {
            Location = new Point(12, 34),
            Size = new Size(width - 24, 22),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Theme.GraySoftBg
        };
        barPanel.Paint += (_, e) =>
        {
            var total = (double)Math.Max(wo.PlannedQty, wo.GoodQty + wo.ReworkQty + wo.ScrapQty + wo.RemainingQty);
            if (total <= 0) return;
            var w = barPanel.Width;
            var h = barPanel.Height;
            var segs = new[]
            {
                ((double)wo.GoodQty, Theme.SuccessGreen),
                ((double)wo.ReworkQty, Theme.MainOrange),
                ((double)wo.ScrapQty, Theme.DangerRed),
                ((double)wo.RemainingQty, ColorTranslator.FromHtml("#B8C4D4"))
            };
            float x = 0;
            foreach (var (val, color) in segs)
            {
                if (val <= 0) continue;
                var segW = (float)(val / total * w);
                using var br = new SolidBrush(color);
                e.Graphics.FillRectangle(br, x, 0, segW, h);
                x += segW;
            }
        };

        var legend = Theme.MakeLegendBar(
            (Theme.SuccessGreen, $"Good: {Theme.FormatQty(wo.GoodQty)}"),
            (Theme.MainOrange, $"Rework: {Theme.FormatQty(wo.ReworkQty)}"),
            (Theme.DangerRed, $"Scrap: {Theme.FormatQty(wo.ScrapQty)}"),
            (ColorTranslator.FromHtml("#B8C4D4"), $"Remaining: {Theme.FormatQty(wo.RemainingQty)}"));
        legend.Location = new Point(12, 64);

        var note = new Label
        {
            Text = "Computed strictly from valid batches; operation-level quantities are shown separately below.",
            Font = Theme.Secondary(7.6f),
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(12, 90)
        };

        card.Controls.AddRange(new Control[] { title, barPanel, legend, note });
        return card;
    }

    private Control BuildPlanningCard(WorkOrderSummaryItem wo, WorkOrderPlanResult plan, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.MinimumSize = new Size(width, 100);
        card.Margin = new Padding(0, 0, 0, 10);

        var inner = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(10, 10),
            Width = width - 24,
            BackColor = Color.White
        };

        var innerW = width - 28;

        if (wo.StatusCode is "STARTED" or "PAUSED")
        {
            var hdr = new Label
            {
                Text = wo.StatusCode == "PAUSED" ? "WIP Position — Paused (Line frozen)" : "WIP Position — In Production",
                Font = Theme.Title(10f),
                ForeColor = wo.StatusCode == "PAUSED" ? Theme.AmberText : Theme.MainBlue,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            var info = new Label
            {
                Text = $"Line: {plan.LineCode}   |   Est. remaining duration: {plan.EstimatedDurationMin:0} min ({plan.EstimatedDurationMin / 60.0:0.0} h)   |   Line free: {Theme.FormatDateTime(plan.EndTime)}",
                Font = Theme.Body(8.8f),
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            };
            inner.Controls.Add(hdr);
            inner.Controls.Add(info);
            inner.Controls.Add(BuildMaterialCoverageSection("Reserved material for remaining quantity (FEFO)", plan.MaterialCoverage, innerW));
        }
        else if (plan.Kind == PlanCardKind.Blocked)
        {
            var hdr = new Label
            {
                Text = "Finite-capacity placement — Blocked",
                Font = Theme.Title(10f),
                ForeColor = Theme.DangerRed,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            var reason = new Label
            {
                Text = $"Reason: {plan.BlockReason ?? "Blocked"}   |   Due: {Theme.FormatDateTime(wo.PlannedEnd)}",
                Font = Theme.Body(8.8f, FontStyle.Bold),
                ForeColor = Theme.DangerRed,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            };
            inner.Controls.Add(hdr);
            inner.Controls.Add(reason);
            inner.Controls.Add(BuildMaterialCoverageSection("Material coverage (FEFO)", plan.MaterialCoverage, innerW));
        }
        else if (plan.Kind == PlanCardKind.Placed)
        {
            var setupNote = plan.SetupEstimated ? $"{plan.SetupMinutes:0}m (estimated)" : $"{plan.SetupMinutes:0}m";
            var lateNote = plan.IsAtRisk ? $"  |  At risk (+{plan.LateHours:0.0}h late)" : "  |  On time";
            var hdr = new Label
            {
                Text = $"Finite-capacity placement — #{plan.Rank} on {plan.LineCode}  (Score {plan.Score:0.0})",
                Font = Theme.Title(10f),
                ForeColor = Theme.DarkGreen,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            var meta = new Label
            {
                Text = $"Window: {Theme.FormatDateTime(plan.StartTime)} → {Theme.FormatDateTime(plan.EndTime)}\n" +
                       $"Setup: {setupNote}   |   Busy: {plan.BusyMinutes / 60.0:0.00}h ({plan.BusyMinutes:0}m)   |   Due: {Theme.FormatDateTime(wo.PlannedEnd)}{lateNote}",
                Font = Theme.Secondary(8.4f),
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 8)
            };
            inner.Controls.Add(hdr);
            inner.Controls.Add(meta);

            // Process Windows table
            inner.Controls.Add(SectionSubLabel("Process windows"));
            var gWin = MakeCompactGrid(innerW, Math.Min(180, 34 + Math.Max(1, plan.ProcessWindows.Count) * 28));
            gWin.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 40 },
                new DataGridViewTextBoxColumn { HeaderText = "Process", Width = 140 },
                new DataGridViewTextBoxColumn { HeaderText = "Window", Width = 165 },
                new DataGridViewTextBoxColumn { HeaderText = "Hours", Width = 54 },
                new DataGridViewTextBoxColumn { HeaderText = "Shifts & Crew Factor", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
                new DataGridViewTextBoxColumn { HeaderText = "Note", Width = 72 }
            );
            foreach (var pw in plan.ProcessWindows)
            {
                gWin.Rows.Add(
                    pw.SeqNo,
                    pw.ProcessName,
                    $"{Theme.FormatShortDateTime(pw.StartTime)} → {Theme.FormatShortDateTime(pw.EndTime)}",
                    $"{pw.DurationHours:0.00}h",
                    pw.ShiftsAndCrewText,
                    pw.IsEstimated ? "Estimated" : "—");
            }
            inner.Controls.Add(gWin);

            // Crew & Capacity table
            inner.Controls.Add(SectionSubLabel("Crew and capacity"));
            var gCrew = MakeCompactGrid(innerW, Math.Min(180, 34 + Math.Max(1, plan.CrewCapacities.Count) * 28));
            gCrew.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 40 },
                new DataGridViewTextBoxColumn { HeaderText = "Process", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
                new DataGridViewTextBoxColumn { HeaderText = "Cap / hr", Width = 96 },
                new DataGridViewTextBoxColumn { HeaderText = "Std Crew", Width = 68 },
                new DataGridViewTextBoxColumn { HeaderText = "Day Crew", Width = 100 },
                new DataGridViewTextBoxColumn { HeaderText = "Night Crew", Width = 100 }
            );
            foreach (var cc in plan.CrewCapacities)
            {
                gCrew.Rows.Add(
                    cc.SeqNo,
                    cc.ProcessName,
                    cc.IsEstimated ? $"{Theme.FormatQty(cc.HourlyCapacity)} (est)" : Theme.FormatQty(cc.HourlyCapacity),
                    cc.StandardCrew,
                    $"{cc.DayEligible}/{cc.StandardCrew} · {cc.DayCrewFactor:0.00}",
                    $"{cc.NightEligible}/{cc.StandardCrew} · {cc.NightCrewFactor:0.00}");
            }
            inner.Controls.Add(gCrew);

            // FEFO Material Coverage
            inner.Controls.Add(BuildMaterialCoverageSection("Material coverage (FEFO)", plan.MaterialCoverage, innerW));
        }

        card.Controls.Add(inner);
        return card;
    }

    private Control BuildMaterialCoverageSection(string title, List<MaterialCoverageRow> rows, int width)
    {
        var wrap = new Panel { Width = width, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.White, Margin = new Padding(0, 4, 0, 2) };
        var lbl = SectionSubLabel(title);
        lbl.Location = new Point(0, 0);

        var grid = MakeCompactGrid(width, Math.Min(180, 34 + Math.Max(1, rows.Count) * 28));
        grid.Location = new Point(0, 22);
        grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Material", Width = 148 },
            new DataGridViewTextBoxColumn { HeaderText = "Needed", Width = 78 },
            new DataGridViewTextBoxColumn { HeaderText = "Issued", Width = 74 },
            new DataGridViewTextBoxColumn { HeaderText = "FEFO Lots to pick", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
            new DataGridViewTextBoxColumn { HeaderText = "Shortage", Width = 80 }
        );
        foreach (var m in rows)
        {
            var idx = grid.Rows.Add(
                $"{m.MaterialCode} {m.MaterialName}",
                $"{Theme.FormatQty(m.NeededQty)} {m.UnitCode}",
                $"{Theme.FormatQty(m.IssuedQty)} {m.UnitCode}",
                m.FefoLotsText,
                m.ShortageQty > 0 ? $"{Theme.FormatQty(m.ShortageQty)} {m.UnitCode}" : "0");
            if (m.ShortageQty > 0)
            {
                grid.Rows[idx].Cells[4].Style.ForeColor = Theme.DangerRed;
                grid.Rows[idx].Cells[4].Style.Font = Theme.Secondary(8f, FontStyle.Bold);
            }
        }
        wrap.Controls.AddRange(new Control[] { lbl, grid });
        return wrap;
    }

    private Control BuildActionsCard(WorkOrderDetailModel model, int width)
    {
        var hasBlockBanner = model.Order.StatusCode == "COMPLETED" && model.CloseBlockingBatches.Count > 0;
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.Height = hasBlockBanner ? 112 : 80;
        card.Margin = new Padding(0, 0, 0, 10);

        var lbl = new Label { Text = "Work order actions", Font = Theme.Title(9.8f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };

        var btnRow = new FlowLayoutPanel
        {
            Location = new Point(12, 34),
            Size = new Size(width - 24, 36),
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = Color.White
        };

        var btnStart = MakeActionButton("Start", model.CanStart, Theme.MainBlue);
        btnStart.Click += (_, _) => RunWorkOrderAction("Start work order", () => WorkOrderService.StartWorkOrder(_user, _workOrderId));

        var btnPause = MakeActionButton("Pause", model.CanPause, Theme.MainOrange);
        btnPause.Click += (_, _) => RunWorkOrderAction("Pause work order", () => WorkOrderService.PauseWorkOrder(_user, _workOrderId));

        var btnResume = MakeActionButton("Resume", model.CanResume, Theme.DarkBlue);
        btnResume.Click += (_, _) => RunWorkOrderAction("Resume work order", () => WorkOrderService.ResumeWorkOrder(_user, _workOrderId));

        var btnClose = MakeActionButton("Close", model.CanClose, Theme.DarkGreen);
        btnClose.Click += (_, _) => RunWorkOrderAction("Close work order", () => WorkOrderService.CloseWorkOrder(_user, _workOrderId));

        btnRow.Controls.AddRange(new Control[] { btnStart, btnPause, btnResume, btnClose });
        card.Controls.AddRange(new Control[] { lbl, btnRow });

        if (hasBlockBanner)
        {
            var banner = new Label
            {
                Text = $"Close blocked — unreleased valid batch(es): {string.Join(", ", model.CloseBlockingBatches)}",
                Font = Theme.Secondary(8.3f, FontStyle.Bold),
                ForeColor = Theme.DangerRed,
                BackColor = Theme.DangerSoftBg,
                AutoSize = true,
                Padding = new Padding(6, 3, 6, 3),
                Location = new Point(12, 76)
            };
            card.Controls.Add(banner);
        }

        return card;
    }

    private static Button MakeActionButton(string text, bool enabled, Color activeColor)
    {
        var b = new Button
        {
            Text = text,
            Width = 96,
            Height = 32,
            Enabled = enabled,
            FlatStyle = FlatStyle.Flat,
            BackColor = enabled ? activeColor : Theme.GraySoftBg,
            ForeColor = enabled ? Color.White : Theme.TextMuted,
            Font = Theme.Body(9f, FontStyle.Bold),
            Cursor = enabled ? Cursors.Hand : Cursors.Default,
            Margin = new Padding(0, 0, 10, 0)
        };
        b.FlatAppearance.BorderSize = enabled ? 0 : 1;
        b.FlatAppearance.BorderColor = Theme.BorderGray;
        return b;
    }

    private void RunWorkOrderAction(string actionName, Action action)
    {
        try
        {
            action();
            Reload();
            _onMutated();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(this, ex.Message, actionName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unexpected error: {ex.Message}", actionName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Control BuildBatchesCard(WorkOrderDetailModel model, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.MinimumSize = new Size(width, 90);
        card.Margin = new Padding(0, 0, 0, 10);

        var inner = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(10, 8),
            Width = width - 24,
            BackColor = Color.White
        };

        var lbl = new Label { Text = $"Batches ({model.Batches.Count})", Font = Theme.Title(9.8f), ForeColor = Theme.DarkPurple, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        inner.Controls.Add(lbl);

        if (model.Batches.Count == 0)
        {
            inner.Controls.Add(new Label { Text = "No batches created for this work order yet.", Font = Theme.Secondary(8.5f), ForeColor = Theme.TextMuted, AutoSize = true });
        }
        else
        {
            foreach (var b in model.Batches)
            {
                var rowCard = new Panel
                {
                    Width = width - 28,
                    Height = 76,
                    BackColor = Theme.SubtleBg,
                    Margin = new Padding(0, 0, 0, 6),
                    Padding = new Padding(8, 6, 8, 6)
                };
                rowCard.Paint += (_, e) =>
                {
                    using var pen = new Pen(Theme.BorderGray, 1);
                    e.Graphics.DrawRectangle(pen, 0, 0, rowCard.Width - 1, rowCard.Height - 1);
                };

                var (stBg, stFg) = Theme.StatusColors(b.StatusCode);
                var lNo = new Label { Text = b.BatchNo, Font = Theme.Body(9f, FontStyle.Bold), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(8, 6) };
                var lSt = Theme.MakeBadge(b.StatusName, stBg, stFg);
                lSt.Location = new Point(165, 5);

                var seqTxt = b.EffectiveReleaseSeq.HasValue ? $"seq #{b.EffectiveReleaseSeq}" : "—";
                var lEff = new Label
                {
                    Text = $"Effective release: {b.EffectiveReleaseStatus} ({seqTxt})",
                    Font = Theme.Secondary(8f, FontStyle.Bold),
                    ForeColor = b.EffectiveReleaseStatus == "Frozen" ? Theme.DangerRed : Theme.DarkBlue,
                    AutoSize = true,
                    Location = new Point(290, 7)
                };

                var lQty = new Label
                {
                    Text = $"Plan: {Theme.FormatQty(b.PlannedQty)}   G/R/S: {Theme.FormatQty(b.GoodQty)} / {Theme.FormatQty(b.ReworkQty)} / {Theme.FormatQty(b.ScrapQty)}   Produced: {Theme.FormatDateTime(b.ProducedAt)}",
                    Font = Theme.Secondary(8f),
                    ForeColor = Theme.TextMuted,
                    AutoSize = true,
                    Location = new Point(8, 30)
                };

                var lInfo = new Label
                {
                    Text = b.CanRelease
                        ? "Eligible for release (Final FQC PASS, no active hold)"
                        : (b.ReleaseBlockReason ?? ""),
                    Font = Theme.Secondary(7.6f),
                    ForeColor = b.CanRelease ? Theme.SuccessGreen : Theme.TextMuted,
                    AutoSize = true,
                    Location = new Point(8, 50)
                };

                var btnRel = MakeActionButton("Release", b.CanRelease, Theme.SuccessGreen);
                btnRel.Size = new Size(76, 26);
                btnRel.Location = new Point(rowCard.Width - 168, 42);
                btnRel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                var batchCopy = b;
                btnRel.Click += (_, _) => PromptBatchRelease(batchCopy);

                var btnFrz = MakeActionButton("Freeze", b.CanFreeze, Theme.DangerRed);
                btnFrz.Size = new Size(76, 26);
                btnFrz.Location = new Point(rowCard.Width - 84, 42);
                btnFrz.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                btnFrz.Click += (_, _) => PromptBatchFreeze(batchCopy);

                rowCard.Controls.AddRange(new Control[] { lNo, lSt, lEff, lQty, lInfo, btnRel, btnFrz });
                inner.Controls.Add(rowCard);
            }
        }

        card.Controls.Add(inner);
        return card;
    }

    private void PromptBatchRelease(WorkOrderBatchItem batch)
    {
        var reason = PromptReasonDialog($"Release Batch {batch.BatchNo}", "Enter release reason (2-100 characters):", "Final inspection passed, released normally");
        if (reason == null) return;
        try
        {
            var autoCompleted = WorkOrderService.ReleaseBatch(_user, batch.Id, reason);
            Reload();
            _onMutated();
            if (autoCompleted)
            {
                MessageBox.Show(this,
                    $"Batch {batch.BatchNo} released. All valid batches are now released, so the work order automatically moved to COMPLETED (QC_PASS).",
                    "Batch Released", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(this, ex.Message, "Release Batch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void PromptBatchFreeze(WorkOrderBatchItem batch)
    {
        var reason = PromptReasonDialog($"Freeze Batch {batch.BatchNo}", "Enter freeze reason (2-100 characters):", "");
        if (reason == null) return;
        try
        {
            WorkOrderService.FreezeBatch(_user, batch.Id, reason);
            Reload();
            _onMutated();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(this, ex.Message, "Freeze Batch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string? PromptReasonDialog(string title, string prompt, string defaultValue)
    {
        using var dlg = new Form
        {
            Text = title,
            Size = new Size(440, 210),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.White,
            Font = Theme.Body()
        };

        var lbl = new Label { Text = prompt, Location = new Point(16, 16), AutoSize = true, ForeColor = Theme.TextPrimary };
        var txt = new TextBox { Location = new Point(16, 42), Size = new Size(390, 56), Multiline = true, MaxLength = 100, Text = defaultValue };
        var lblErr = new Label { Text = "", Location = new Point(16, 102), Size = new Size(390, 20), ForeColor = Theme.DangerRed, Font = Theme.Secondary(8f) };

        var btnOk = Theme.MakePrimaryButton("Confirm", 96, 32);
        btnOk.Location = new Point(206, 128);
        var btnCancel = Theme.MakeSecondaryButton("Cancel", 96, 32);
        btnCancel.Location = new Point(310, 128);
        btnCancel.Click += (_, _) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };

        btnOk.Click += (_, _) =>
        {
            var val = txt.Text.Trim();
            if (val.Length < 2 || val.Length > 100)
            {
                lblErr.Text = "Reason must be between 2 and 100 characters.";
                return;
            }
            dlg.DialogResult = DialogResult.OK;
            dlg.Close();
        };

        dlg.Controls.AddRange(new Control[] { lbl, txt, lblErr, btnOk, btnCancel });
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;

        return dlg.ShowDialog() == DialogResult.OK ? txt.Text.Trim() : null;
    }

    private Control BuildOperationsCard(List<WorkOrderOperationItem> ops, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.Margin = new Padding(0, 0, 0, 10);

        var lbl = new Label { Text = $"Operations ({ops.Count})", Font = Theme.Title(9.8f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        var grid = MakeCompactGrid(width - 24, Math.Min(210, 34 + Math.Max(1, ops.Count) * 28));
        grid.Location = new Point(12, 32);
        grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 42 },
            new DataGridViewTextBoxColumn { HeaderText = "Process", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
            new DataGridViewTextBoxColumn { HeaderText = "Planned", Width = 72 },
            new DataGridViewTextBoxColumn { HeaderText = "Good", Width = 66 },
            new DataGridViewTextBoxColumn { HeaderText = "Rework", Width = 66 },
            new DataGridViewTextBoxColumn { HeaderText = "Scrap", Width = 60 },
            new DataGridViewTextBoxColumn { HeaderText = "Status", Width = 92 }
        );
        foreach (var op in ops)
        {
            grid.Rows.Add(op.SeqNo, op.ProcessName, Theme.FormatQty(op.PlannedQty),
                Theme.FormatQty(op.GoodQty), Theme.FormatQty(op.ReworkQty), Theme.FormatQty(op.ScrapQty), op.StatusName);
        }

        card.Controls.AddRange(new Control[] { lbl, grid });
        return card;
    }

    private Control BuildMaterialIssueCard(List<WorkOrderMaterialIssueItem> mats, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.Margin = new Padding(0, 0, 0, 10);

        var lbl = new Label { Text = $"Material issue ({mats.Count})", Font = Theme.Title(9.8f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        var grid = MakeCompactGrid(width - 24, Math.Min(200, 34 + Math.Max(1, mats.Count) * 28));
        grid.Location = new Point(12, 32);
        grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Material", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
            new DataGridViewTextBoxColumn { HeaderText = "Code", Width = 80 },
            new DataGridViewTextBoxColumn { HeaderText = "Required", Width = 92 },
            new DataGridViewTextBoxColumn { HeaderText = "Issued", Width = 92 },
            new DataGridViewTextBoxColumn { HeaderText = "Kitting", Width = 114 }
        );
        foreach (var m in mats)
        {
            var idx = grid.Rows.Add(m.MaterialName, m.MaterialCode,
                $"{Theme.FormatQty(m.RequiredQty)} {m.UnitCode}",
                $"{Theme.FormatQty(m.IssuedQty)} {m.UnitCode}",
                m.KittingStatus);
            grid.Rows[idx].Cells[4].Style.ForeColor = m.ShortQty <= 0 ? Theme.SuccessGreen : Theme.DangerRed;
            grid.Rows[idx].Cells[4].Style.Font = Theme.Secondary(8f, FontStyle.Bold);
        }

        card.Controls.AddRange(new Control[] { lbl, grid });
        return card;
    }

    private Control BuildHistoryCard(List<WorkOrderHistoryItem> hist, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.Margin = new Padding(0, 0, 0, 10);

        var lbl = new Label { Text = $"Status history ({hist.Count})", Font = Theme.Title(9.8f), ForeColor = Theme.DarkPurple, AutoSize = true, Location = new Point(12, 8) };
        var grid = MakeCompactGrid(width - 24, Math.Min(200, 34 + Math.Max(1, hist.Count) * 28));
        grid.Location = new Point(12, 32);
        grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 42 },
            new DataGridViewTextBoxColumn { HeaderText = "Action", Width = 90 },
            new DataGridViewTextBoxColumn { HeaderText = "Transition", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill },
            new DataGridViewTextBoxColumn { HeaderText = "Operator", Width = 100 },
            new DataGridViewTextBoxColumn { HeaderText = "Time", Width = 122 }
        );
        foreach (var h in hist)
        {
            grid.Rows.Add(h.SeqNo, h.ActionCode, $"{h.FromStatus} → {h.ToStatus}", h.OperatorName, Theme.FormatDateTime(h.ActionTime));
        }

        card.Controls.AddRange(new Control[] { lbl, grid });
        return card;
    }

    private static Label SectionSubLabel(string text) => new()
    {
        Text = text,
        Font = Theme.Secondary(8.5f, FontStyle.Bold),
        ForeColor = Theme.DarkBlue,
        AutoSize = true,
        Margin = new Padding(0, 6, 0, 4)
    };

    private static DataGridView MakeCompactGrid(int width, int height)
    {
        var g = new DataGridView { Size = new Size(width, height), Margin = new Padding(0, 0, 0, 6) };
        Theme.StyleGrid(g);
        g.AutoGenerateColumns = false;
        g.RowTemplate.Height = 26;
        g.ColumnHeadersHeight = 28;
        g.DefaultCellStyle.Font = Theme.Secondary(8.2f);
        return g;
    }
}
