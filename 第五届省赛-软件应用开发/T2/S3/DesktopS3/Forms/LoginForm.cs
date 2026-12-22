using DesktopS3.Core;

namespace DesktopS3.Forms;

/// <summary>
/// 1.3 Login interface — first screen displayed on startup.
/// </summary>
public sealed class LoginForm : Form
{
    private readonly TextBox _txtUsername;
    private readonly TextBox _txtPassword;
    private readonly Label _lblError;
    private readonly Button _btnSignIn;

    public LoginForm()
    {
        Text = "Golden Crust — Sign in";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(760, 520);
        MinimumSize = new Size(640, 460);
        BackColor = Theme.PageBg;
        Font = Theme.Body();
        if (Theme.AppIcon != null) Icon = Theme.AppIcon;

        // Top Brand Header (matches Fig.2 Login wireframe)
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 116,
            BackColor = Color.White,
            Padding = new Padding(28, 16, 28, 16)
        };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.BorderGray, 1);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var logo = new PictureBox
        {
            Image = Theme.LogoImage,
            SizeMode = PictureBoxSizeMode.Zoom, // Maintain original aspect ratio
            Location = new Point(28, 18),
            Size = new Size(80, 80),
            BackColor = Color.Transparent
        };
        var lblTitle = new Label
        {
            Text = "Golden Crust",
            Font = Theme.Title(22f, FontStyle.Bold),
            ForeColor = Theme.DarkPurple,
            AutoSize = true,
            Location = new Point(124, 24)
        };
        var lblSubtitle = new Label
        {
            Text = "Store command center",
            Font = Theme.Body(11f, FontStyle.Regular),
            ForeColor = Theme.TextMuted,
            AutoSize = true,
            Location = new Point(126, 64)
        };
        header.Controls.AddRange(new Control[] { logo, lblTitle, lblSubtitle });

        // Centered Login Form Container
        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.PageBg };
        var card = Theme.MakeCard(new Padding(32, 28, 32, 28));
        card.Size = new Size(410, 296);

        void CenterCard()
        {
            card.Location = new Point(
                Math.Max(20, (body.ClientSize.Width - card.Width) / 2),
                Math.Max(20, (body.ClientSize.Height - card.Height) / 2));
        }
        body.Resize += (_, _) => CenterCard();

        var lblUser = new Label
        {
            Text = "Username",
            Font = Theme.Body(9.5f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(32, 26)
        };
        _txtUsername = new TextBox
        {
            Location = new Point(32, 50),
            Width = 346,
            Font = Theme.Body(10.5f),
            BorderStyle = BorderStyle.FixedSingle
        };

        var lblPass = new Label
        {
            Text = "Password",
            Font = Theme.Body(9.5f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            AutoSize = true,
            Location = new Point(32, 96)
        };
        _txtPassword = new TextBox
        {
            Location = new Point(32, 120),
            Width = 346,
            Font = Theme.Body(10.5f),
            BorderStyle = BorderStyle.FixedSingle,
            UseSystemPasswordChar = true
        };

        _lblError = new Label
        {
            Text = "",
            ForeColor = Theme.DangerRed,
            Font = Theme.Secondary(8.5f, FontStyle.Regular),
            Location = new Point(32, 158),
            Size = new Size(346, 44),
            AutoEllipsis = false
        };

        _btnSignIn = Theme.MakePrimaryButton("Sign in", 346, 38);
        _btnSignIn.Location = new Point(32, 212);
        _btnSignIn.Font = Theme.Body(10f, FontStyle.Bold);
        _btnSignIn.Click += (_, _) => AttemptLogin();

        card.Controls.AddRange(new Control[] { lblUser, _txtUsername, lblPass, _txtPassword, _lblError, _btnSignIn });
        body.Controls.Add(card);

        Controls.Add(body);
        Controls.Add(header);

        AcceptButton = _btnSignIn;
        Load += (_, _) =>
        {
            CenterCard();
            _txtUsername.Focus();
        };
    }

    private void AttemptLogin()
    {
        _lblError.Text = "";
        var username = _txtUsername.Text.Trim();
        var password = _txtPassword.Text;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            _lblError.Text = "Please enter both username and password.";
            return;
        }

        _btnSignIn.Enabled = false;
        Cursor = Cursors.WaitCursor;
        try
        {
            var user = AuthService.Authenticate(username, password);
            Hide();
            using var main = new MainForm(user);
            var result = main.ShowDialog(this);
            if (result == DialogResult.Retry)
            {
                // Returned via Sign out: clear inputs and session state
                _txtUsername.Clear();
                _txtPassword.Clear();
                _lblError.Text = "";
                Show();
                Activate();
                _txtUsername.Focus();
            }
            else
            {
                Close();
            }
        }
        catch (BusinessException ex)
        {
            // Retain user inputs on failed login per E21 marking scheme
            _lblError.Text = ex.Message;
        }
        catch (Exception ex)
        {
            _lblError.Text = $"Unable to connect to S3 database: {ex.Message}";
        }
        finally
        {
            _btnSignIn.Enabled = true;
            Cursor = Cursors.Default;
        }
    }
}
