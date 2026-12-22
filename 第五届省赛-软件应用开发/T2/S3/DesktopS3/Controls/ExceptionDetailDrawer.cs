using DesktopS3.Core;

namespace DesktopS3.Controls;

/// <summary>
/// 1.10 Exception Detail slide-over drawer — shows complete header, body fields ("Not recorded" for missing values),
/// attachments with no-picture.png fallback, role- & status-gated workflow actions, and exact audit timeline.
/// </summary>
public sealed class ExceptionDetailDrawer : UserControl
{
    private readonly CurrentUser _user;
    private readonly int _exceptionId;
    private readonly Action _onClose;
    private readonly Action _onDataMutated;

    private readonly Label _lblHeader;
    private readonly Panel _scrollHost;
    private readonly Label _lblFeedback;

    public ExceptionDetailDrawer(
        CurrentUser user,
        int exceptionId,
        Action onClose,
        Action onDataMutated)
    {
        _user = user;
        _exceptionId = exceptionId;
        _onClose = onClose;
        _onDataMutated = onDataMutated;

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
        _lblHeader = new Label
        {
            Text = "Exception Detail",
            Font = Theme.Title(12.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(16, 14)
        };
        var btnClose = Theme.MakeSecondaryButton("Close", 80, 30);
        btnClose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        btnClose.Click += (_, _) => _onClose();
        topBar.Resize += (_, _) => btnClose.Location = new Point(topBar.Width - btnClose.Width - 14, 11);
        topBar.Controls.AddRange(new Control[] { _lblHeader, btnClose });

        _lblFeedback = new Label
        {
            Dock = DockStyle.Top,
            Height = 30,
            Visible = false,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 12, 0)
        };

        _scrollHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Theme.PageBg,
            Padding = new Padding(14)
        };

        Controls.Add(_scrollHost);
        Controls.Add(_lblFeedback);
        Controls.Add(topBar);

        LoadAndRender();
    }

    private void ShowFeedback(string text, bool isError)
    {
        _lblFeedback.Text = text;
        _lblFeedback.BackColor = isError ? Theme.DangerSoftBg : Theme.SuccessSoftBg;
        _lblFeedback.ForeColor = isError ? Theme.DangerRed : Theme.SuccessGreen;
        _lblFeedback.Visible = true;
    }

    private void LoadAndRender()
    {
        _scrollHost.SuspendLayout();
        foreach (Control c in _scrollHost.Controls) c.Dispose();
        _scrollHost.Controls.Clear();

        try
        {
            var d = ExceptionService.GetDetail(_exceptionId, _user.ActiveStoreId, BizClock.ReferenceTime());
            _lblHeader.Text = $"Exception Detail — {d.ExceptionNo}";
            RenderContent(d);
        }
        catch (Exception ex)
        {
            _scrollHost.Controls.Add(new Label
            {
                Text = $"Unable to load exception detail: {ex.Message}",
                Dock = DockStyle.Top,
                Height = 60,
                ForeColor = Theme.DangerRed,
                Font = Theme.Body(10f, FontStyle.Bold),
                Padding = new Padding(12)
            });
        }
        finally
        {
            _scrollHost.ResumeLayout();
        }
    }

    private static string TextOrNotRecorded(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Not recorded" : value.Trim();

    private void RenderContent(ExceptionDetailData d)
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

        void SyncWidth()
        {
            var w = Math.Max(480, _scrollHost.ClientSize.Width - 36);
            foreach (Control c in stack.Controls) c.Width = w;
        }
        _scrollHost.Resize += (_, _) => SyncWidth();

        // 1. Header Card
        var hdrCard = Theme.MakeCard(new Padding(14, 10, 14, 10));
        hdrCard.Width = 620;
        hdrCard.Height = 160;
        hdrCard.Margin = new Padding(0, 0, 0, 10);

        var titleRow = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.White };
        var lblNo = new Label
        {
            Text = d.ExceptionNo,
            Font = Theme.Title(12.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(0, 2)
        };
        var badges = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White
        };
        var (sevBg, sevFg) = Theme.StatusColors(d.SeverityName);
        badges.Controls.Add(Theme.MakeBadge(d.SeverityName, sevBg, sevFg));
        var (stBg, stFg) = Theme.StatusColors(d.StatusName);
        badges.Controls.Add(Theme.MakeBadge(d.StatusName, stBg, stFg));
        if (d.IsOverdue)
            badges.Controls.Add(Theme.MakeBadge("OVERDUE", Theme.DangerRed, Color.White));
        titleRow.Controls.Add(lblNo);
        titleRow.Controls.Add(badges);

        var metaGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            BackColor = Color.White,
            Padding = new Padding(0, 6, 0, 0)
        };
        metaGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        metaGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        for (int r = 0; r < 3; r++) metaGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

        AddMeta(metaGrid, 0, 0, "Category", d.CategoryName);
        AddMeta(metaGrid, 1, 0, "Store", $"{d.StoreCode} · {d.StoreName}");
        AddMeta(metaGrid, 0, 1, "Reporter & Time", $"{d.ReporterName} · {Theme.FormatDateTime(d.ReportedAt)}");
        var relatedOven = string.IsNullOrWhiteSpace(d.OvenCode) ? "Not recorded" : $"{d.OvenCode} - {d.OvenName}";
        AddMeta(metaGrid, 1, 1, "Related Batch / Oven", $"{TextOrNotRecorded(d.BatchNo)} / {relatedOven}");
        var asgStr = string.IsNullOrWhiteSpace(d.AssigneeName) ? "Not recorded" : d.AssigneeName;
        var asgTime = d.AssignedAt.HasValue ? Theme.FormatDateTime(d.AssignedAt) : "Not recorded";
        AddMeta(metaGrid, 0, 2, "Assignee & Time", $"{asgStr} · {asgTime}");
        AddMeta(metaGrid, 1, 2, "Closed Time", d.ClosedAt.HasValue ? Theme.FormatDateTime(d.ClosedAt) : "Not recorded");

        hdrCard.Controls.Add(metaGrid);
        hdrCard.Controls.Add(titleRow);
        stack.Controls.Add(hdrCard);

        // 2. Workflow Action Panel (strictly according to current status & user role)
        stack.Controls.Add(BuildActionCard(d));

        // 3. Body Details Card (Description, Location, Impact, Root cause, Corrective action)
        var bodyCard = Theme.MakeCard(new Padding(14, 10, 14, 10));
        bodyCard.Width = 620;
        bodyCard.AutoSize = true;
        bodyCard.Margin = new Padding(0, 0, 0, 10);

        var bodyStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Color.White
        };
        AddBodyField(bodyStack, "Description", TextOrNotRecorded(d.Description));
        AddBodyField(bodyStack, "Location", TextOrNotRecorded(d.LocationText));
        AddBodyField(bodyStack, "Impact", TextOrNotRecorded(d.ImpactText));
        AddBodyField(bodyStack, "Root cause", TextOrNotRecorded(d.RootCause));
        AddBodyField(bodyStack, "Corrective action", TextOrNotRecorded(d.CorrectiveAction));
        bodyCard.Controls.Add(bodyStack);
        stack.Controls.Add(bodyCard);

        // 4. Attachments Card (with guaranteed fallback to no-picture.png)
        var attCard = Theme.MakeCard(new Padding(14, 10, 14, 10));
        attCard.Width = 620;
        attCard.AutoSize = true;
        attCard.Margin = new Padding(0, 0, 0, 10);

        var lblAttTitle = new Label
        {
            Text = "Attachments",
            Dock = DockStyle.Top,
            Height = 22,
            Font = Theme.Title(10f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        if (d.Attachments.Count == 0)
        {
            var lblNone = new Label
            {
                Text = "Not recorded",
                Dock = DockStyle.Top,
                Height = 24,
                Font = Theme.Body(9f, FontStyle.Italic),
                ForeColor = Theme.TextMuted
            };
            attCard.Controls.Add(lblNone);
            attCard.Controls.Add(lblAttTitle);
        }
        else
        {
            var attFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                BackColor = Color.White,
                Padding = new Padding(0, 4, 0, 0)
            };
            foreach (var att in d.Attachments)
            {
                var itemPanel = new Panel
                {
                    Size = new Size(148, 112),
                    BackColor = Theme.SubtleBg,
                    Margin = new Padding(0, 0, 10, 6),
                    Padding = new Padding(6)
                };
                itemPanel.Paint += (_, e) =>
                {
                    using var pen = new Pen(Theme.BorderGray, 1);
                    e.Graphics.DrawRectangle(pen, 0, 0, itemPanel.Width - 1, itemPanel.Height - 1);
                };
                var pic = new PictureBox
                {
                    Image = Theme.LoadImageOrFallback(att.FileUrl),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Dock = DockStyle.Top,
                    Height = 76,
                    BackColor = Color.White
                };
                var lblName = new Label
                {
                    Text = att.FileName,
                    Dock = DockStyle.Fill,
                    Font = Theme.Secondary(7.8f),
                    ForeColor = Theme.TextPrimary,
                    TextAlign = ContentAlignment.MiddleCenter,
                    AutoEllipsis = true
                };
                itemPanel.Controls.Add(lblName);
                itemPanel.Controls.Add(pic);
                attFlow.Controls.Add(itemPanel);
            }
            attCard.Controls.Add(attFlow);
            attCard.Controls.Add(lblAttTitle);
        }
        stack.Controls.Add(attCard);

        // 5. Audit Timeline Card (ascending seq_no, exact match with DB)
        var tlCard = Theme.MakeCard(new Padding(12, 10, 12, 10));
        tlCard.Width = 620;
        tlCard.Height = Math.Clamp(86 + d.Timeline.Count * 38, 120, 290);
        tlCard.Margin = new Padding(0, 0, 0, 12);

        var lblTlTitle = new Label
        {
            Text = "Audit Timeline (Ascending Sequence)",
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Title(10f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple
        };

        var dgvTl = new DataGridView { Dock = DockStyle.Fill };
        Theme.StyleGrid(dgvTl);
        dgvTl.RowTemplate.Height = 36;
        dgvTl.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        dgvTl.Columns.AddRange(
            new DataGridViewTextBoxColumn { HeaderText = "Seq", Width = 42 },
            new DataGridViewTextBoxColumn { HeaderText = "Action", Width = 148 },
            new DataGridViewTextBoxColumn { HeaderText = "Transition", Width = 148 },
            new DataGridViewTextBoxColumn { HeaderText = "Employee", Width = 108 },
            new DataGridViewTextBoxColumn { HeaderText = "Time", Width = 118 },
            new DataGridViewTextBoxColumn { HeaderText = "Note", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 100 });

        foreach (var h in d.Timeline)
        {
            dgvTl.Rows.Add(
                h.SeqNo,
                h.ActionCode,
                $"{h.FromStatus} → {h.ToStatus}",
                h.EmployeeName,
                Theme.FormatDateTime(h.ActionTime),
                string.IsNullOrWhiteSpace(h.Note) ? "—" : h.Note);
        }

        tlCard.Controls.Add(dgvTl);
        tlCard.Controls.Add(lblTlTitle);
        stack.Controls.Add(tlCard);

        _scrollHost.Controls.Add(stack);
        SyncWidth();
    }

    private Panel BuildActionCard(ExceptionDetailData d)
    {
        var card = Theme.MakeCard(new Padding(14, 10, 14, 10), Theme.SubtleBg);
        card.Width = 620;
        card.AutoSize = true;
        card.Margin = new Padding(0, 0, 0, 10);

        var inner = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Theme.SubtleBg
        };

        var lblTitle = new Label
        {
            Text = "Workflow Actions",
            AutoSize = true,
            Font = Theme.Title(10f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            Margin = new Padding(0, 0, 0, 6)
        };
        inner.Controls.Add(lblTitle);

        // Terminal states: Closed / Cancelled
        if (d.StatusId is DictIds.StClosed or DictIds.StCancelled)
        {
            inner.Controls.Add(new Label
            {
                Text = $"Status is {d.StatusName} (terminal). No further actions are available.",
                AutoSize = true,
                Font = Theme.Body(9f, FontStyle.Italic),
                ForeColor = Theme.TextMuted
            });
            card.Controls.Add(inner);
            return card;
        }

        var canAck = _user.CanAcknowledgeException(d.StoreId, d.CategoryName);
        var canManage = _user.CanManageException(d.StoreId);
        var anyActionShown = false;

        if (d.StatusId == DictIds.StSubmitted)
        {
            if (canAck)
            {
                anyActionShown = true;
                var rowAck = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.SubtleBg, Margin = new Padding(0, 0, 0, 6) };
                var btnAck = Theme.MakePrimaryButton("Acknowledge", 128, 30);
                btnAck.Click += (_, _) => RunAction(() => ExceptionService.Acknowledge(_user, d.StoreId, d.ExceptionId), "Exception acknowledged.");
                rowAck.Controls.Add(btnAck);
                inner.Controls.Add(rowAck);
            }
            if (canManage)
            {
                anyActionShown = true;
                inner.Controls.Add(BuildCancelRow(d));
            }
        }
        else if (d.StatusId == DictIds.StAcknowledged)
        {
            if (canManage)
            {
                anyActionShown = true;
                var rowAssign = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.SubtleBg, Margin = new Padding(0, 0, 0, 8) };
                var cboEmp = new ComboBox
                {
                    DropDownStyle = ComboBoxStyle.DropDownList,
                    Width = 360,
                    Font = Theme.Body(9f),
                    Margin = new Padding(0, 3, 8, 0)
                };
                foreach (var emp in d.StoreEmployees) cboEmp.Items.Add(emp);
                if (cboEmp.Items.Count > 0) cboEmp.SelectedIndex = 0;

                var btnAssign = Theme.MakePrimaryButton("Assign", 96, 30);
                btnAssign.Click += (_, _) =>
                {
                    if (cboEmp.SelectedItem is not AssigneeOption opt)
                    {
                        ShowFeedback("Please select an active employee from this store.", isError: true);
                        return;
                    }
                    RunAction(() => ExceptionService.Assign(_user, d.StoreId, d.ExceptionId, opt.EmployeeId),
                        $"Assigned to {opt.FullName}.");
                };
                rowAssign.Controls.AddRange(new Control[] { cboEmp, btnAssign });
                inner.Controls.Add(rowAssign);
                inner.Controls.Add(BuildCancelRow(d));
            }
        }
        else if (d.StatusId == DictIds.StAssigned)
        {
            if (canManage)
            {
                anyActionShown = true;
                var btnStart = Theme.MakeOrangeButton("Start processing", 148, 32);
                btnStart.Click += (_, _) => RunAction(() => ExceptionService.StartProcessing(_user, d.StoreId, d.ExceptionId),
                    "Exception moved to In progress.");
                inner.Controls.Add(btnStart);
            }
        }
        else if (d.StatusId == DictIds.StInProgress)
        {
            if (canManage)
            {
                anyActionShown = true;
                var rowClose = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.SubtleBg };
                var txtNote = new TextBox
                {
                    Width = 380,
                    Font = Theme.Body(9f),
                    PlaceholderText = "Closure note (2–100 characters, required)...",
                    Margin = new Padding(0, 3, 8, 0)
                };
                var btnClose = Theme.MakePrimaryButton("Close exception", 132, 30);
                btnClose.BackColor = Theme.SuccessGreen;
                btnClose.Click += (_, _) => RunAction(() => ExceptionService.Close(_user, d.StoreId, d.ExceptionId, txtNote.Text),
                    "Exception closed.");
                rowClose.Controls.AddRange(new Control[] { txtNote, btnClose });
                inner.Controls.Add(rowClose);
            }
        }

        if (!anyActionShown)
        {
            inner.Controls.Add(new Label
            {
                Text = "Read-only: Your role does not have permission to perform actions at this status.",
                AutoSize = true,
                Font = Theme.Secondary(8.5f, FontStyle.Italic),
                ForeColor = Theme.AmberText
            });
        }

        card.Controls.Add(inner);
        return card;
    }

    private FlowLayoutPanel BuildCancelRow(ExceptionDetailData d)
    {
        var rowCancel = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.SubtleBg
        };
        var txtReason = new TextBox
        {
            Width = 360,
            Font = Theme.Body(9f),
            PlaceholderText = "Cancellation reason (2–100 characters, required)...",
            Margin = new Padding(0, 3, 8, 0)
        };
        var btnCancel = Theme.MakeDangerButton("Cancel exception", 132, 30);
        btnCancel.Click += (_, _) => RunAction(() => ExceptionService.Cancel(_user, d.StoreId, d.ExceptionId, txtReason.Text),
            "Exception cancelled.");
        rowCancel.Controls.AddRange(new Control[] { txtReason, btnCancel });
        return rowCancel;
    }

    private void RunAction(Action action, string successMsg)
    {
        try
        {
            action();
            ShowFeedback(successMsg, isError: false);
            _onDataMutated();
            LoadAndRender();
        }
        catch (Exception ex)
        {
            ShowFeedback(ex.Message, isError: true);
        }
    }

    private static void AddMeta(TableLayoutPanel parent, int col, int row, string caption, string val)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var l1 = new Label { Text = caption, Dock = DockStyle.Top, Height = 15, Font = Theme.Secondary(7.5f, FontStyle.Bold), ForeColor = Theme.TextMuted };
        var l2 = new Label { Text = val, Dock = DockStyle.Fill, Font = Theme.Body(8.6f, FontStyle.Bold), ForeColor = Theme.TextPrimary, AutoEllipsis = true };
        p.Controls.Add(l2);
        p.Controls.Add(l1);
        parent.Controls.Add(p, col, row);
    }

    private static void AddBodyField(FlowLayoutPanel stack, string title, string value)
    {
        stack.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 4, 0, 1)
        });
        stack.Controls.Add(new Label
        {
            Text = value,
            AutoSize = true,
            MaximumSize = new Size(580, 0),
            Font = Theme.Body(9f, value == "Not recorded" ? FontStyle.Italic : FontStyle.Regular),
            ForeColor = value == "Not recorded" ? Theme.TextMuted : Theme.TextPrimary,
            Margin = new Padding(0, 0, 0, 4)
        });
    }
}
