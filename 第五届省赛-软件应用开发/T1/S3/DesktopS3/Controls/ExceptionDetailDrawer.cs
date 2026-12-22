using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.9 Exception Detail slide-over drawer — metadata, role-gated workflow actions, eligible workshop assignees, and audit timeline.
/// </summary>
public sealed class ExceptionDetailDrawer : UserControl
{
    private readonly CurrentUser _user;
    private readonly int _exceptionId;
    private readonly Action _onClose;
    private readonly Action _onMutated;
    private readonly Panel _scrollBody;

    public ExceptionDetailDrawer(CurrentUser user, int exceptionId, Action onClose, Action onMutated)
    {
        _user = user;
        _exceptionId = exceptionId;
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
            var detail = ExceptionService.LoadDetail(_user, _exceptionId);
            Render(detail);
        }
        catch (Exception ex)
        {
            _scrollBody.Controls.Clear();
            var lbl = new Label { Text = ex.Message, ForeColor = Theme.DangerRed, AutoSize = true, Location = new Point(16, 20) };
            _scrollBody.Controls.Add(lbl);
        }
    }

    private void Render(ExceptionDetailModel model)
    {
        var h = model.Header;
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

            // Top bar
            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 52,
                BackColor = Theme.SubtleBg,
                Padding = new Padding(16, 8, 16, 8)
            };
            topBar.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderGray, 1);
                e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
            };

            var lblTitle = new Label
            {
                Text = $"{h.ExceptionNo} · {h.CategoryName}",
                Font = Theme.Title(12.5f, FontStyle.Bold),
                ForeColor = Theme.DarkPurple,
                AutoSize = true,
                Location = new Point(16, 13)
            };
            var (stBg, stFg) = Theme.StatusColors(h.StatusCode);
            var badge = Theme.MakeBadge(h.StatusName, stBg, stFg);
            badge.Location = new Point(280, 15);
            lblTitle.Resize += (_, _) => badge.Location = new Point(lblTitle.Right + 10, 15);

            var btnClose = Theme.MakeSecondaryButton("Close", 74, 30);
            btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnClose.Click += (_, _) => _onClose();
            topBar.Resize += (_, _) => btnClose.Location = new Point(Math.Max(200, topBar.Width - 90), 10);

            topBar.Controls.AddRange(new Control[] { lblTitle, badge, btnClose });
            void PlaceBadge() => badge.Location = new Point(lblTitle.Left + lblTitle.PreferredWidth + 12, 15);
            lblTitle.Resize += (_, _) => PlaceBadge();
            PlaceBadge();
            Controls.Add(topBar);
            topBar.BringToFront();
            _scrollBody.BringToFront();

            var stack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(12, 8),
                Width = Math.Max(480, _scrollBody.ClientSize.Width - 36),
                BackColor = Color.White
            };

            void ResizeStack()
            {
                var w = Math.Max(480, _scrollBody.ClientSize.Width - 36);
                stack.Width = w;
                foreach (Control child in stack.Controls) child.Width = w;
            }
            _scrollBody.Resize += (_, _) => ResizeStack();

            var cardW = stack.Width;

            // 1. Metadata grid
            stack.Controls.Add(BuildInfoCard(model, cardW));

            // 2. Description card
            stack.Controls.Add(BuildDescriptionCard(h, cardW));

            // 3. Workflow Actions (hidden when terminal CLOSED / CANCELLED)
            if (h.StatusCode is not ("CLOSED" or "CANCELLED"))
                stack.Controls.Add(BuildWorkflowCard(model, cardW));
            else
                stack.Controls.Add(BuildTerminalCard(h, cardW));

            // 4. Audit Timeline
            stack.Controls.Add(BuildTimelineCard(model.Timeline, cardW));

            _scrollBody.Controls.Add(stack);
            ResizeStack();
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private Control BuildInfoCard(ExceptionDetailModel model, int width)
    {
        var h = model.Header;
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.Height = 132;
        card.Margin = new Padding(0, 0, 0, 10);

        var tbl = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Color.White
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        var targetText = string.Join(" · ", new[]
        {
            h.OrderNo, h.BatchNo, h.LineCode, h.WorkshopCode, h.StationCode
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        tbl.Controls.Add(InfoCell("Reported", $"{h.ReporterName}\n{Theme.FormatDateTime(h.CreatedAt)}"), 0, 0);
        tbl.Controls.Add(InfoCell("Target (WO / Batch / Line / Workshop)", string.IsNullOrEmpty(targetText) ? "—" : targetText), 1, 0);
        tbl.Controls.Add(InfoCell("Acknowledged",
            model.AcknowledgedByName != null
                ? $"{model.AcknowledgedByName}\n{Theme.FormatDateTime(model.AcknowledgedAt)}"
                : "Not yet"), 0, 1);
        tbl.Controls.Add(InfoCell("Assignee",
            h.AssigneeName != null
                ? $"{h.AssigneeName}\n{Theme.FormatDateTime(model.AssignedAt)}"
                : "Not assigned"), 1, 1);

        card.Controls.Add(tbl);
        return card;
    }

    private static Control InfoCell(string title, string val)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var l1 = new Label { Text = title, Font = Theme.Secondary(7.8f, FontStyle.Bold), ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(2, 0) };
        var l2 = new Label { Text = val, Font = Theme.Body(8.6f), ForeColor = Theme.TextPrimary, AutoSize = true, Location = new Point(2, 16) };
        p.Controls.AddRange(new Control[] { l1, l2 });
        return p;
    }

    private Control BuildDescriptionCard(ExceptionListItem h, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.MinimumSize = new Size(width, 74);
        card.Margin = new Padding(0, 0, 0, 10);

        var lblHdr = new Label
        {
            Text = $"Exception description  ({h.TypeName})",
            Font = Theme.Title(9.8f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(12, 8)
        };
        var lblBody = new Label
        {
            Text = h.Description,
            Font = Theme.Body(9f),
            ForeColor = Theme.TextPrimary,
            MaximumSize = new Size(width - 28, 0),
            AutoSize = true,
            Location = new Point(12, 32)
        };
        card.Controls.AddRange(new Control[] { lblHdr, lblBody });
        return card;
    }

    private Control BuildTerminalCard(ExceptionListItem h, int width)
    {
        var card = Theme.MakeCard(new Padding(12), h.StatusCode == "CLOSED" ? Theme.SuccessSoftBg : Theme.GraySoftBg);
        card.Width = width;
        card.Height = 52;
        card.Margin = new Padding(0, 0, 0, 10);

        var msg = h.StatusCode == "CLOSED"
            ? $"This exception is CLOSED (terminal) as of {Theme.FormatDateTime(h.ClosedAt)}. No further workflow action is available."
            : $"This exception is CANCELLED (terminal, not resolved) as of {Theme.FormatDateTime(h.ClosedAt)}. A cancelled exception cannot be reopened.";
        var lbl = new Label
        {
            Text = msg,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = h.StatusCode == "CLOSED" ? Theme.SuccessGreen : Theme.TextMuted,
            AutoSize = true,
            Location = new Point(12, 16)
        };
        card.Controls.Add(lbl);
        return card;
    }

    private Control BuildWorkflowCard(ExceptionDetailModel model, int width)
    {
        var h = model.Header;
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        card.MinimumSize = new Size(width, 96);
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

        inner.Controls.Add(new Label
        {
            Text = "Workflow actions",
            Font = Theme.Title(9.8f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6)
        });

        if (h.StatusCode == "OPEN")
        {
            var txtCancel = new TextBox
            {
                Width = width - 32,
                Height = 46,
                Multiline = true,
                MaxLength = 100,
                PlaceholderText = "Cancel reason (required for Cancel, 2-100 characters)...",
                Font = Theme.Body(8.8f),
                Margin = new Padding(0, 0, 0, 8)
            };

            var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, BackColor = Color.White };
            var btnAck = MakeBtn("Acknowledge", model.CanAcknowledge, Theme.MainBlue, 120);
            btnAck.Click += (_, _) => RunAction("Acknowledge", () => ExceptionService.Acknowledge(_user, _exceptionId));

            var btnCancel = MakeBtn("Cancel", model.CanCancel, Theme.DangerRed, 96);
            btnCancel.Click += (_, _) => RunAction("Cancel Exception", () => ExceptionService.Cancel(_user, _exceptionId, txtCancel.Text));

            btns.Controls.AddRange(new Control[] { btnAck, btnCancel });
            inner.Controls.Add(btns);
            inner.Controls.Add(new Label { Text = "Cancel reason (2-100 characters):", Font = Theme.Secondary(8f), ForeColor = Theme.TextMuted, AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            inner.Controls.Add(txtCancel);
        }
        else if (h.StatusCode == "ACKNOWLEDGED")
        {
            inner.Controls.Add(new Label
            {
                Text = $"Eligible assignees (active employees in workshop {h.WorkshopCode} only):",
                Font = Theme.Secondary(8.2f, FontStyle.Bold),
                ForeColor = Theme.DarkBlue,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            });

            var lstAssignees = new ListBox
            {
                Width = width - 32,
                Height = Math.Min(130, Math.Max(60, model.EligibleAssignees.Count * 22 + 8)),
                Font = Theme.Body(8.8f),
                Margin = new Padding(0, 0, 0, 8)
            };
            foreach (var emp in model.EligibleAssignees)
                lstAssignees.Items.Add(emp);
            lstAssignees.DisplayMember = nameof(EligibleAssigneeItem.DisplayText);
            if (lstAssignees.Items.Count > 0) lstAssignees.SelectedIndex = 0;

            var txtCancel = new TextBox
            {
                Width = width - 32,
                Height = 46,
                Multiline = true,
                MaxLength = 100,
                PlaceholderText = "Cancel reason (required for Cancel, 2-100 characters)...",
                Font = Theme.Body(8.8f),
                Margin = new Padding(0, 0, 0, 8)
            };

            var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, BackColor = Color.White };
            var btnAssign = MakeBtn("Assign", model.CanAssign && model.EligibleAssignees.Count > 0, Theme.MainBlue, 108);
            btnAssign.Click += (_, _) =>
            {
                if (lstAssignees.SelectedItem is not EligibleAssigneeItem sel)
                {
                    MessageBox.Show(this, "Please select an eligible assignee.", "Assign Exception", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                RunAction("Assign Exception", () => ExceptionService.Assign(_user, _exceptionId, sel.EmployeeId));
            };

            var btnCancel = MakeBtn("Cancel", model.CanCancel, Theme.DangerRed, 96);
            btnCancel.Click += (_, _) => RunAction("Cancel Exception", () => ExceptionService.Cancel(_user, _exceptionId, txtCancel.Text));

            btns.Controls.AddRange(new Control[] { btnAssign, btnCancel });
            inner.Controls.Add(lstAssignees);
            inner.Controls.Add(btns);
            inner.Controls.Add(new Label { Text = "Cancel reason (2-100 characters):", Font = Theme.Secondary(8f), ForeColor = Theme.TextMuted, AutoSize = true, Margin = new Padding(0, 6, 0, 2) });
            inner.Controls.Add(txtCancel);
        }
        else if (h.StatusCode == "ASSIGNED")
        {
            var btnStart = MakeBtn("Start processing", model.CanStartProcessing, Theme.DarkBlue, 140);
            btnStart.Click += (_, _) => RunAction("Start Processing", () => ExceptionService.StartProcessing(_user, _exceptionId));
            inner.Controls.Add(btnStart);
        }
        else if (h.StatusCode == "PROCESSING")
        {
            inner.Controls.Add(new Label { Text = "Closure note (required, 2-100 characters):", Font = Theme.Secondary(8.2f, FontStyle.Bold), ForeColor = Theme.DarkBlue, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
            var txtClose = new TextBox
            {
                Width = width - 32,
                Height = 52,
                Multiline = true,
                MaxLength = 100,
                PlaceholderText = "Describe root cause and corrective action (2-100 characters)...",
                Font = Theme.Body(8.8f),
                Margin = new Padding(0, 0, 0, 8)
            };
            var btnClose = MakeBtn("Close", model.CanClose, Theme.SuccessGreen, 110);
            btnClose.Click += (_, _) => RunAction("Close Exception", () => ExceptionService.Close(_user, _exceptionId, txtClose.Text));
            inner.Controls.Add(txtClose);
            inner.Controls.Add(btnClose);
        }

        if (!model.CanAcknowledge && !model.CanAssign && !model.CanStartProcessing && !model.CanClose && !model.CanCancel)
        {
            inner.Controls.Add(new Label
            {
                Text = "Read-only: your role or scope does not permit workflow actions at this step.",
                Font = Theme.Secondary(8f),
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Margin = new Padding(0, 6, 0, 0)
            });
        }

        card.Controls.Add(inner);
        return card;
    }

    private static Button MakeBtn(string text, bool enabled, Color color, int width)
    {
        var b = new Button
        {
            Text = text,
            Width = width,
            Height = 32,
            Enabled = enabled,
            FlatStyle = FlatStyle.Flat,
            BackColor = enabled ? color : Theme.GraySoftBg,
            ForeColor = enabled ? Color.White : Theme.TextMuted,
            Font = Theme.Body(9f, FontStyle.Bold),
            Cursor = enabled ? Cursors.Hand : Cursors.Default,
            Margin = new Padding(0, 0, 10, 0)
        };
        b.FlatAppearance.BorderSize = enabled ? 0 : 1;
        b.FlatAppearance.BorderColor = Theme.BorderGray;
        return b;
    }

    private void RunAction(string title, Action action)
    {
        try
        {
            action();
            Reload();
            _onMutated();
        }
        catch (BusinessException ex)
        {
            MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unexpected error: {ex.Message}", title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private Control BuildTimelineCard(List<ExceptionTimelineItem> timeline, int width)
    {
        var card = Theme.MakeCard(new Padding(12));
        card.Width = width;
        card.AutoSize = true;
        card.AutoSizeMode = AutoSizeMode.GrowAndShrink;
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

        inner.Controls.Add(new Label
        {
            Text = $"Audit timeline ({timeline.Count})",
            Font = Theme.Title(9.8f),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6)
        });

        if (timeline.Count == 0)
        {
            inner.Controls.Add(new Label { Text = "No history entries.", Font = Theme.Secondary(8.5f), ForeColor = Theme.TextMuted, AutoSize = true });
        }
        else
        {
            foreach (var item in timeline)
            {
                var row = new Panel
                {
                    Width = width - 28,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    MinimumSize = new Size(width - 28, 48),
                    BackColor = Theme.SubtleBg,
                    Margin = new Padding(0, 0, 0, 6),
                    Padding = new Padding(10, 6, 10, 6)
                };
                row.Paint += (_, e) =>
                {
                    using var pen = new Pen(Theme.BorderGray, 1);
                    e.Graphics.DrawRectangle(pen, 0, 0, row.Width - 1, row.Height - 1);
                };

                var l1 = new Label
                {
                    Text = $"#{item.SeqNo}  {item.ActionCode}   ({item.FromStatus} → {item.ToStatus})",
                    Font = Theme.Body(8.8f, FontStyle.Bold),
                    ForeColor = Theme.DarkPurple,
                    AutoSize = true,
                    Location = new Point(10, 6)
                };
                var l2 = new Label
                {
                    Text = $"{item.OperatorName}  ·  {Theme.FormatDateTime(item.ActionTime)}",
                    Font = Theme.Secondary(7.8f),
                    ForeColor = Theme.TextMuted,
                    AutoSize = true,
                    Location = new Point(10, 25)
                };
                row.Controls.AddRange(new Control[] { l1, l2 });

                if (!string.IsNullOrWhiteSpace(item.Note))
                {
                    var l3 = new Label
                    {
                        Text = $"Note: {item.Note}",
                        Font = Theme.Secondary(8.2f),
                        ForeColor = Theme.DarkBlue,
                        MaximumSize = new Size(width - 50, 0),
                        AutoSize = true,
                        Location = new Point(10, 44)
                    };
                    row.Controls.Add(l3);
                }

                inner.Controls.Add(row);
            }
        }

        card.Controls.Add(inner);
        return card;
    }
}
