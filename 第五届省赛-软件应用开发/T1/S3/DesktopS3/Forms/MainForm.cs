using DesktopS3.Controls;
using DesktopS3.Core;

namespace DesktopS3.Forms;

/// <summary>
/// 1.4 Main Navigation shell — left sidebar + single embedded content host + slide-over detail drawer.
/// </summary>
public sealed class MainForm : Form
{
    private readonly CurrentUser _user;
    private readonly Panel _contentHost;
    private readonly Panel _drawerHost;

    private readonly Button _btnBoard;
    private readonly Button _btnWorkOrders;
    private readonly Button _btnExceptions;
    private readonly Label _lblExBadge;
    private readonly Label _lblUserBizDate;

    private ProductionBoardControl? _boardControl;
    private WorkOrdersControl? _workOrdersControl;
    private ExceptionClosureControl? _exceptionClosureControl;
    private UserControl? _activeView;

    public MainForm(CurrentUser user)
    {
        _user = user;

        Text = "Suimei MES — Production Command Center";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1440, 880);
        MinimumSize = new Size(1180, 720);
        BackColor = Theme.PageBg;
        Font = Theme.Body();
        if (Theme.AppIcon != null) Icon = Theme.AppIcon;

        // ---- Left Navigation Sidebar (#132B4F Dark Purple) ----
        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 250,
            BackColor = Theme.DarkPurple,
            Padding = new Padding(0)
        };

        // Top Brand Block
        var brandPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 84,
            BackColor = ColorTranslator.FromHtml("#0E2240"),
            Padding = new Padding(14, 14, 14, 14)
        };
        var logo = new PictureBox
        {
            Image = Theme.LogoImage,
            SizeMode = PictureBoxSizeMode.Zoom, // Preserve original aspect ratio
            Location = new Point(14, 16),
            Size = new Size(50, 50),
            BackColor = Color.Transparent
        };
        var lblBrand = new Label
        {
            Text = "Suimei MES",
            Font = Theme.Title(13.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(74, 17)
        };
        var lblSub = new Label
        {
            Text = "Production command center",
            Font = Theme.Secondary(8f),
            ForeColor = ColorTranslator.FromHtml("#AFC4E2"),
            AutoSize = true,
            Location = new Point(74, 44)
        };
        brandPanel.Controls.AddRange(new Control[] { logo, lblBrand, lblSub });

        // Navigation Items Panel
        var navPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.DarkPurple,
            Padding = new Padding(12, 16, 12, 12)
        };

        var grpProd = new Label
        {
            Text = "PRODUCTION",
            Font = Theme.Secondary(7.8f, FontStyle.Bold),
            ForeColor = ColorTranslator.FromHtml("#8AA4C8"),
            AutoSize = true,
            Location = new Point(14, 14)
        };

        _btnBoard = CreateNavButton("Real-time Production Board", 38);
        _btnBoard.Click += (_, _) => ShowBoard();

        _btnWorkOrders = CreateNavButton("Work Orders & Scheduling", 84);
        _btnWorkOrders.Click += (_, _) => ShowWorkOrders();

        var grpQual = new Label
        {
            Text = "QUALITY",
            Font = Theme.Secondary(7.8f, FontStyle.Bold),
            ForeColor = ColorTranslator.FromHtml("#8AA4C8"),
            AutoSize = true,
            Location = new Point(14, 146)
        };

        _btnExceptions = CreateNavButton("Exception Closure", 170);
        _btnExceptions.Click += (_, _) => ShowExceptions();

        // Active Exceptions Count Badge overlaid on right side of Exception Closure nav button
        _lblExBadge = new Label
        {
            Text = "0",
            AutoSize = false,
            Size = new Size(34, 22),
            Location = new Point(196, 179),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            BackColor = Theme.LightBlue,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        _lblExBadge.Click += (_, _) => ShowExceptions();

        navPanel.Controls.AddRange(new Control[]
        {
            grpProd, _btnBoard, _btnWorkOrders,
            grpQual, _btnExceptions, _lblExBadge
        });
        _lblExBadge.BringToFront();

        // Bottom-Left User Card (1.4 spec)
        var userCard = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 136,
            BackColor = ColorTranslator.FromHtml("#0D203C"),
            Padding = new Padding(14, 10, 14, 10)
        };
        userCard.Paint += (_, e) =>
        {
            using var pen = new Pen(ColorTranslator.FromHtml("#243E68"), 1);
            e.Graphics.DrawLine(pen, 0, 0, userCard.Width, 0);
        };

        var lblUserName = new Label
        {
            Text = _user.Name,
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(14, 10)
        };
        _lblUserBizDate = new Label
        {
            Text = ShiftClock.CurrentBusinessDate().ToString("yyyy-MM-dd"),
            Font = Theme.Secondary(8f),
            ForeColor = Theme.LightGold,
            AutoSize = true,
            Location = new Point(156, 13)
        };
        var lblRole = new Label
        {
            Text = $"{_user.RoleName} ({_user.RoleCode})",
            Font = Theme.Secondary(8.2f),
            ForeColor = ColorTranslator.FromHtml("#C2D4EE"),
            AutoSize = true,
            Location = new Point(14, 35)
        };
        var lblScope = new Label
        {
            Text = $"Scope: {_user.ScopeLabel}",
            Font = Theme.Secondary(8.2f, FontStyle.Bold),
            ForeColor = Theme.MainGold,
            AutoSize = true,
            Location = new Point(14, 56)
        };
        var btnSignOut = new Button
        {
            Text = "Sign out",
            Location = new Point(14, 88),
            Size = new Size(222, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = ColorTranslator.FromHtml("#1D3964"),
            ForeColor = Color.White,
            Font = Theme.Body(9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btnSignOut.FlatAppearance.BorderColor = ColorTranslator.FromHtml("#375A8F");
        btnSignOut.FlatAppearance.BorderSize = 1;
        btnSignOut.FlatAppearance.MouseOverBackColor = Theme.MainOrange;
        btnSignOut.Click += (_, _) =>
        {
            DialogResult = DialogResult.Retry;
            Close();
        };

        userCard.Controls.AddRange(new Control[] { lblUserName, _lblUserBizDate, lblRole, lblScope, btnSignOut });

        sidebar.Controls.Add(navPanel);
        sidebar.Controls.Add(brandPanel);
        sidebar.Controls.Add(userCard);

        // ---- Right Workspace Area (Single Container + Slide-over Drawer) ----
        var rightArea = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.PageBg
        };

        _contentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.PageBg
        };

        _drawerHost = new Panel
        {
            Dock = DockStyle.Right,
            Width = 720,
            Visible = false,
            BackColor = Color.White,
            Padding = new Padding(2, 0, 0, 0)
        };
        _drawerHost.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.MainBlue, 2);
            e.Graphics.DrawLine(pen, 0, 0, 0, _drawerHost.Height);
        };

        rightArea.Controls.Add(_contentHost);
        rightArea.Controls.Add(_drawerHost);
        _drawerHost.BringToFront();

        Controls.Add(rightArea);
        Controls.Add(sidebar);

        Load += (_, _) =>
        {
            RefreshNavBadge();
            ShowBoard();
        };
    }

    private Button CreateNavButton(string text, int top)
    {
        var btn = new Button
        {
            Text = "  " + text,
            Location = new Point(10, top),
            Size = new Size(230, 40),
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.DarkPurple,
            ForeColor = ColorTranslator.FromHtml("#DCE7F7"),
            Font = Theme.Body(9.5f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = ColorTranslator.FromHtml("#1E3E6E");
        return btn;
    }

    private void HighlightNav(Button selected)
    {
        foreach (var btn in new[] { _btnBoard, _btnWorkOrders, _btnExceptions })
        {
            var isSel = btn == selected;
            btn.BackColor = isSel ? Theme.MainBlue : Theme.DarkPurple;
            btn.ForeColor = isSel ? Color.White : ColorTranslator.FromHtml("#DCE7F7");
        }
    }

    private void SwitchView(UserControl view, Button navBtn)
    {
        CloseDrawer();
        HighlightNav(navBtn);

        if (_activeView == view)
        {
            RefreshActiveView();
            return;
        }

        if (_activeView != null)
            _activeView.Visible = false;

        if (!_contentHost.Controls.Contains(view))
            _contentHost.Controls.Add(view);

        view.Visible = true;
        view.BringToFront();
        _activeView = view;
    }

    public void ShowBoard()
    {
        _boardControl ??= new ProductionBoardControl(
            _user,
            OpenWorkOrderDetail,
            OpenExceptionDetail,
            ShowWorkOrders,
            ShowExceptions,
            RefreshNavBadge);
        SwitchView(_boardControl, _btnBoard);
    }

    public void ShowWorkOrders()
    {
        _workOrdersControl ??= new WorkOrdersControl(_user, OpenWorkOrderDetail);
        SwitchView(_workOrdersControl, _btnWorkOrders);
        _workOrdersControl.RefreshData();
    }

    public void ShowExceptions()
    {
        _exceptionClosureControl ??= new ExceptionClosureControl(_user, OpenExceptionDetail);
        SwitchView(_exceptionClosureControl, _btnExceptions);
        _exceptionClosureControl.RefreshData();
    }

    public void OpenWorkOrderDetail(int workOrderId)
    {
        CloseDrawer();
        var drawer = new WorkOrderDetailDrawer(
            _user,
            workOrderId,
            CloseDrawer,
            OnDataMutated);
        drawer.Dock = DockStyle.Fill;
        _drawerHost.Width = Math.Min(780, Math.Max(620, ClientSize.Width - 360));
        _drawerHost.Controls.Add(drawer);
        _drawerHost.Visible = true;
        _drawerHost.BringToFront();
    }

    public void OpenExceptionDetail(int exceptionId)
    {
        CloseDrawer();
        var drawer = new ExceptionDetailDrawer(
            _user,
            exceptionId,
            CloseDrawer,
            OnDataMutated);
        drawer.Dock = DockStyle.Fill;
        _drawerHost.Width = Math.Min(680, Math.Max(540, ClientSize.Width - 420));
        _drawerHost.Controls.Add(drawer);
        _drawerHost.Visible = true;
        _drawerHost.BringToFront();
    }

    private void CloseDrawer()
    {
        _drawerHost.Visible = false;
        foreach (Control c in _drawerHost.Controls) c.Dispose();
        _drawerHost.Controls.Clear();
    }

    private void OnDataMutated()
    {
        RefreshNavBadge();
        RefreshActiveView();
    }

    private void RefreshActiveView()
    {
        if (_activeView == _boardControl) _boardControl?.RefreshData();
        else if (_activeView == _workOrdersControl) _workOrdersControl?.RefreshData();
        else if (_activeView == _exceptionClosureControl) _exceptionClosureControl?.RefreshData();
    }

    public void RefreshNavBadge()
    {
        try
        {
            var now = DateTime.Now;
            var (_, bizDate) = ShiftClock.Resolve(now);
            _lblUserBizDate.Text = bizDate.ToString("yyyy-MM-dd");

            var badge = BoardService.GetExceptionBadge(_user, now);
            _lblExBadge.Text = badge.ActiveCount.ToString();
            // Red when at least one OPEN exception in scope exceeds 120 minutes (1.4 spec)
            _lblExBadge.BackColor = badge.OverdueOpenCount > 0 ? Theme.DangerRed : Theme.LightBlue;
        }
        catch
        {
            // Ignore transient refresh issues.
        }
    }
}
