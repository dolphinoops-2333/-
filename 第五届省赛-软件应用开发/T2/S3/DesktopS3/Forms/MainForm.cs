using DesktopS3.Controls;
using DesktopS3.Core;

namespace DesktopS3.Forms;

/// <summary>
/// 1.4 Main Navigation shell — left sidebar with 4 modules & badges (flashing overdue exception badge),
/// top store selector for global roles, single embedded content area, and slide-over detail drawer.
/// </summary>
public sealed class MainForm : Form
{
    private readonly CurrentUser _user;
    private readonly Panel _contentHost;
    private readonly Panel _drawerHost;

    private readonly Button _btnBoard;
    private readonly Button _btnBakePlan;
    private readonly Button _btnFreshness;
    private readonly Button _btnExceptions;

    private readonly Label _lblBoardBadge;
    private readonly Label _lblPlanBadge;
    private readonly Label _lblFreshBadge;
    private readonly Label _lblExBadge;
    private readonly Label _lblUserBizDate;
    private readonly Label _lblLastRefresh;
    private readonly Label _lblActiveStoreBanner;
    private readonly ComboBox? _cboStore;

    private readonly System.Windows.Forms.Timer _flashTimer;
    private bool _hasOverdueSubmitted;
    private bool _flashRedState = true;
    private bool _suppressStoreChange;

    private ProductionBoardControl? _boardControl;
    private BakePlanControl? _bakePlanControl;
    private FreshnessMarkdownControl? _freshnessControl;
    private ExceptionClosureControl? _exceptionClosureControl;
    private UserControl? _activeView;

    public MainForm(CurrentUser user)
    {
        _user = user;

        Text = "Golden Crust — Store Command Center";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1460, 880);
        MinimumSize = new Size(1200, 720);
        BackColor = Theme.PageBg;
        Font = Theme.Body();
        if (Theme.AppIcon != null) Icon = Theme.AppIcon;

        // ---- Left Navigation Sidebar (#132B4F Dark Purple) ----
        var sidebar = new Panel
        {
            Dock = DockStyle.Left,
            Width = 258,
            BackColor = Theme.DarkPurple,
            Padding = new Padding(0)
        };

        // Top Brand Block
        var brandPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 84,
            BackColor = ColorTranslator.FromHtml("#0E2240"),
            Padding = new Padding(14)
        };
        var logo = new PictureBox
        {
            Image = Theme.LogoImage,
            SizeMode = PictureBoxSizeMode.Zoom,
            Location = new Point(14, 16),
            Size = new Size(50, 50),
            BackColor = Color.Transparent
        };
        var lblBrand = new Label
        {
            Text = "Golden Crust",
            Font = Theme.Title(13.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(74, 17)
        };
        var lblSub = new Label
        {
            Text = "Store command center",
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

        _btnBoard = CreateNavButton("Real-time Board", 38);
        _btnBoard.Click += (_, _) => ShowBoard();
        _lblBoardBadge = CreateNavBadge(47, Theme.MainOrange, () => ShowBoard());

        _btnBakePlan = CreateNavButton("Bake Plan & Scheduling", 84);
        _btnBakePlan.Click += (_, _) => ShowBakePlan();
        _lblPlanBadge = CreateNavBadge(93, Theme.LightBlue, () => ShowBakePlan());

        var grpQual = new Label
        {
            Text = "QUALITY",
            Font = Theme.Secondary(7.8f, FontStyle.Bold),
            ForeColor = ColorTranslator.FromHtml("#8AA4C8"),
            AutoSize = true,
            Location = new Point(14, 144)
        };

        _btnFreshness = CreateNavButton("Freshness & Markdown", 168);
        _btnFreshness.Click += (_, _) => ShowFreshness();
        _lblFreshBadge = CreateNavBadge(177, Theme.MainOrange, () => ShowFreshness());

        _btnExceptions = CreateNavButton("Exception Closure", 214);
        _btnExceptions.Click += (_, _) => ShowExceptions();
        _lblExBadge = CreateNavBadge(223, Theme.LightBlue, () => ShowExceptions());

        navPanel.Controls.AddRange(new Control[]
        {
            grpProd, _btnBoard, _lblBoardBadge, _btnBakePlan, _lblPlanBadge,
            grpQual, _btnFreshness, _lblFreshBadge, _btnExceptions, _lblExBadge
        });
        _lblBoardBadge.BringToFront();
        _lblPlanBadge.BringToFront();
        _lblFreshBadge.BringToFront();
        _lblExBadge.BringToFront();

        // Bottom-Left User Card (1.4 spec: full name, role, store code or "All stores", Sign out)
        var userCard = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 142,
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
            Text = _user.FullName,
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Location = new Point(14, 10)
        };
        _lblUserBizDate = new Label
        {
            Text = BizClock.BusinessDate().ToString("yyyy-MM-dd"),
            Font = Theme.Secondary(7.8f),
            ForeColor = Theme.LightGold,
            AutoSize = true,
            Location = new Point(164, 13)
        };
        var lblRole = new Label
        {
            Text = _user.RoleName,
            Font = Theme.Secondary(8.3f),
            ForeColor = ColorTranslator.FromHtml("#C2D4EE"),
            AutoSize = true,
            Location = new Point(14, 35)
        };
        var lblScope = new Label
        {
            Text = _user.ScopeDisplay,
            Font = Theme.Secondary(8.5f, FontStyle.Bold),
            ForeColor = Theme.MainGold,
            AutoSize = true,
            Location = new Point(14, 57)
        };
        var btnSignOut = new Button
        {
            Text = "Sign out",
            Location = new Point(14, 92),
            Size = new Size(230, 34),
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
            // Clear active store state on sign out
            _user.ActiveStoreId = 0;
            _user.ActiveStoreCode = "";
            _user.ActiveStoreName = "";
            DialogResult = DialogResult.Retry;
            Close();
        };

        userCard.Controls.AddRange(new Control[] { lblUserName, _lblUserBizDate, lblRole, lblScope, btnSignOut });

        sidebar.Controls.Add(navPanel);
        sidebar.Controls.Add(brandPanel);
        sidebar.Controls.Add(userCard);

        // ---- Right Workspace Area: Top Bar (Store Selector + Last Refresh) + Embedded Content + Drawer ----
        var rightArea = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.PageBg
        };

        var topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 46,
            BackColor = Color.White,
            Padding = new Padding(16, 8, 16, 8)
        };
        topBar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
        };

        _lblActiveStoreBanner = new Label
        {
            Text = $"{_user.ActiveStoreCode} · {_user.ActiveStoreName}",
            Font = Theme.Title(10.5f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(16, 13)
        };

        var topRightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.White,
            Padding = new Padding(0, 2, 0, 0)
        };

        if (_user.IsGlobalScope)
        {
            var lblStore = new Label
            {
                Text = "Store:",
                AutoSize = true,
                Font = Theme.Secondary(8.5f, FontStyle.Bold),
                ForeColor = Theme.TextMuted,
                Margin = new Padding(0, 6, 6, 0)
            };
            _cboStore = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 240,
                Font = Theme.Body(9f),
                Margin = new Padding(0, 1, 18, 0)
            };
            try
            {
                var stores = AuthService.GetActiveStores();
                _suppressStoreChange = true;
                foreach (var s in stores) _cboStore.Items.Add(s);
                var idx = stores.FindIndex(s => s.Id == _user.ActiveStoreId);
                _cboStore.SelectedIndex = idx >= 0 ? idx : (stores.Count > 0 ? 0 : -1);
                if (_cboStore.SelectedItem is StoreItem sel)
                {
                    _user.ActiveStoreId = sel.Id;
                    _user.ActiveStoreCode = sel.StoreCode;
                    _user.ActiveStoreName = sel.StoreName;
                    _lblActiveStoreBanner.Text = $"{sel.StoreCode} · {sel.StoreName}";
                }
                _suppressStoreChange = false;
            }
            catch
            {
                _suppressStoreChange = false;
            }

            _cboStore.SelectedIndexChanged += (_, _) =>
            {
                if (_suppressStoreChange || _cboStore.SelectedItem is not StoreItem selected) return;
                _user.ActiveStoreId = selected.Id;
                _user.ActiveStoreCode = selected.StoreCode;
                _user.ActiveStoreName = selected.StoreName;
                _lblActiveStoreBanner.Text = $"{selected.StoreCode} · {selected.StoreName}";
                CloseDrawer();
                RefreshNavBadges();
                RefreshActiveView();
            };

            topRightFlow.Controls.Add(lblStore);
            topRightFlow.Controls.Add(_cboStore);
        }

        _lblLastRefresh = new Label
        {
            Text = $"Last refresh: {Theme.FormatDateTimeSec(BizClock.ReferenceTime())}",
            AutoSize = true,
            Font = Theme.Secondary(8.5f, FontStyle.Regular),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 6, 4, 0)
        };
        topRightFlow.Controls.Add(_lblLastRefresh);

        topBar.Controls.Add(_lblActiveStoreBanner);
        topBar.Controls.Add(topRightFlow);

        var bodyContainer = new Panel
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
            Width = 740,
            Visible = false,
            BackColor = Color.White,
            Padding = new Padding(2, 0, 0, 0)
        };
        _drawerHost.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.MainBlue, 2);
            e.Graphics.DrawLine(pen, 0, 0, 0, _drawerHost.Height);
        };

        bodyContainer.Controls.Add(_contentHost);
        bodyContainer.Controls.Add(_drawerHost);
        _drawerHost.BringToFront();

        rightArea.Controls.Add(bodyContainer);
        rightArea.Controls.Add(topBar);

        Controls.Add(rightArea);
        Controls.Add(sidebar);

        // Red/black alternating flash timer for overdue (>120 min) Submitted exception badge (spec 1.4)
        _flashTimer = new System.Windows.Forms.Timer { Interval = 550 };
        _flashTimer.Tick += (_, _) =>
        {
            if (!_hasOverdueSubmitted) return;
            _flashRedState = !_flashRedState;
            _lblExBadge.BackColor = _flashRedState ? Theme.DangerRed : Color.Black;
            _lblExBadge.ForeColor = Color.White;
        };
        _flashTimer.Start();

        FormClosed += (_, _) => _flashTimer.Stop();

        Load += (_, _) =>
        {
            RefreshNavBadges();
            ShowBoard();
        };
    }

    private Button CreateNavButton(string text, int top)
    {
        var btn = new Button
        {
            Text = "  " + text,
            Location = new Point(10, top),
            Size = new Size(238, 40),
            TextAlign = ContentAlignment.MiddleLeft,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.DarkPurple,
            ForeColor = ColorTranslator.FromHtml("#DCE7F7"),
            Font = Theme.Body(9.2f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = ColorTranslator.FromHtml("#1E3E6E");
        return btn;
    }

    private Label CreateNavBadge(int top, Color backColor, Action onClick)
    {
        var lbl = new Label
        {
            Text = "0",
            AutoSize = false,
            Size = new Size(34, 22),
            Location = new Point(206, top),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Secondary(8f, FontStyle.Bold),
            BackColor = backColor,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        lbl.Click += (_, _) => onClick();
        return lbl;
    }

    private void HighlightNav(Button selected)
    {
        foreach (var btn in new[] { _btnBoard, _btnBakePlan, _btnFreshness, _btnExceptions })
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

    public void UpdateLastRefresh(DateTime refTime)
    {
        _lblLastRefresh.Text = $"Last refresh: {Theme.FormatDateTimeSec(refTime)}";
        _lblUserBizDate.Text = refTime.Date.ToString("yyyy-MM-dd");
    }

    public void ShowBoard()
    {
        _boardControl ??= new ProductionBoardControl(
            _user,
            OpenTaskDetail,
            OpenExceptionFromAttention,
            ShowFreshness,
            refTime =>
            {
                UpdateLastRefresh(refTime);
                RefreshNavBadges();
            });
        SwitchView(_boardControl, _btnBoard);
        _boardControl.RefreshData();
    }

    public void ShowBakePlan()
    {
        _bakePlanControl ??= new BakePlanControl(_user, OpenTaskDetail, UpdateLastRefresh);
        SwitchView(_bakePlanControl, _btnBakePlan);
        _bakePlanControl.RefreshData();
    }

    public void ShowFreshness()
    {
        _freshnessControl ??= new FreshnessMarkdownControl(_user, OnDataMutated, UpdateLastRefresh);
        SwitchView(_freshnessControl, _btnFreshness);
        _freshnessControl.RefreshData();
    }

    public void ShowExceptions()
    {
        _exceptionClosureControl ??= new ExceptionClosureControl(_user, OpenExceptionDetail, UpdateLastRefresh);
        SwitchView(_exceptionClosureControl, _btnExceptions);
        _exceptionClosureControl.RefreshData();
    }

    private void OpenExceptionFromAttention(int exceptionId)
    {
        ShowExceptions();
        OpenExceptionDetail(exceptionId);
    }

    public void OpenTaskDetail(int taskId)
    {
        CloseDrawer();
        var drawer = new TaskDetailDrawer(_user, taskId, CloseDrawer);
        drawer.Dock = DockStyle.Fill;
        _drawerHost.Width = Math.Min(820, Math.Max(640, ClientSize.Width - 360));
        _drawerHost.Controls.Add(drawer);
        _drawerHost.Visible = true;
        _drawerHost.BringToFront();
    }

    public void OpenExceptionDetail(int exceptionId)
    {
        CloseDrawer();
        var drawer = new ExceptionDetailDrawer(_user, exceptionId, CloseDrawer, OnDataMutated);
        drawer.Dock = DockStyle.Fill;
        _drawerHost.Width = Math.Min(720, Math.Max(560, ClientSize.Width - 400));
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
        RefreshNavBadges();
        RefreshActiveView();
    }

    private void RefreshActiveView()
    {
        if (_activeView == _boardControl) _boardControl?.RefreshData();
        else if (_activeView == _bakePlanControl) _bakePlanControl?.RefreshData();
        else if (_activeView == _freshnessControl) _freshnessControl?.RefreshData();
        else if (_activeView == _exceptionClosureControl) _exceptionClosureControl?.RefreshData();
    }

    public void RefreshNavBadges()
    {
        if (_user.ActiveStoreId <= 0) return;
        try
        {
            var now = BizClock.ReferenceTime();
            _lblUserBizDate.Text = now.Date.ToString("yyyy-MM-dd");

            var counts = BoardService.GetNavBadges(_user.ActiveStoreId, now);
            _lblBoardBadge.Text = counts.RealTimeBoardCount.ToString();
            _lblBoardBadge.BackColor = counts.RealTimeBoardCount > 0 ? Theme.MainOrange : ColorTranslator.FromHtml("#3A527A");

            _lblPlanBadge.Text = counts.BakePlanCount.ToString();
            _lblPlanBadge.BackColor = counts.BakePlanCount > 0 ? Theme.LightBlue : ColorTranslator.FromHtml("#3A527A");

            _lblFreshBadge.Text = counts.FreshnessBcdCount.ToString();
            _lblFreshBadge.BackColor = counts.FreshnessBcdCount > 0 ? Theme.DangerRed : ColorTranslator.FromHtml("#3A527A");

            _lblExBadge.Text = counts.ActiveExceptionCount.ToString();
            _hasOverdueSubmitted = counts.HasOverdueSubmitted;
            if (!_hasOverdueSubmitted)
            {
                _lblExBadge.BackColor = counts.ActiveExceptionCount > 0 ? Theme.DangerRed : ColorTranslator.FromHtml("#3A527A");
            }
            else
            {
                _lblExBadge.BackColor = _flashRedState ? Theme.DangerRed : Color.Black;
            }
        }
        catch
        {
            // Ignore transient refresh errors during timer tick.
        }
    }
}
