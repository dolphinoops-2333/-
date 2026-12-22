using System.Drawing.Text;
using System.Globalization;
using System.Reflection;

namespace DesktopS3.Core;

/// <summary>
/// Centralized SuiMei MES Style Guide colors, fonts, image fallback, and WinForms styling helpers.
/// </summary>
public static class Theme
{
    // Primary Colors (Style Guide)
    public static readonly Color MainBlue = ColorTranslator.FromHtml("#2666BC");
    public static readonly Color MainOrange = ColorTranslator.FromHtml("#F79420");

    // Secondary Colors (Style Guide)
    public static readonly Color DarkBlue = ColorTranslator.FromHtml("#064B66");
    public static readonly Color LightBlue = ColorTranslator.FromHtml("#00A0BB");
    public static readonly Color DarkGreen = ColorTranslator.FromHtml("#0D4F4C");
    public static readonly Color DarkPurple = ColorTranslator.FromHtml("#132B4F");
    public static readonly Color DarkGold = ColorTranslator.FromHtml("#C2912E");
    public static readonly Color MainGold = ColorTranslator.FromHtml("#FAC826");
    public static readonly Color LightGold = ColorTranslator.FromHtml("#EDD688");
    public static readonly Color MainYellow = ColorTranslator.FromHtml("#FFFACB");

    // Clean UI Neutrals & Semantic Status Colors
    public static readonly Color PageBg = ColorTranslator.FromHtml("#F4F6FA");
    public static readonly Color CardBg = Color.White;
    public static readonly Color SubtleBg = ColorTranslator.FromHtml("#F8FAFD");
    public static readonly Color BorderGray = ColorTranslator.FromHtml("#D8E0EC");
    public static readonly Color TextPrimary = ColorTranslator.FromHtml("#182438");
    public static readonly Color TextMuted = ColorTranslator.FromHtml("#5B6B82");
    public static readonly Color DangerRed = ColorTranslator.FromHtml("#C62828");
    public static readonly Color DangerSoftBg = ColorTranslator.FromHtml("#FDECEC");
    public static readonly Color SuccessGreen = ColorTranslator.FromHtml("#1B7A43");
    public static readonly Color SuccessSoftBg = ColorTranslator.FromHtml("#E8F5EE");
    public static readonly Color AmberText = ColorTranslator.FromHtml("#9A5B00");
    public static readonly Color AmberSoftBg = ColorTranslator.FromHtml("#FFF5DC");
    public static readonly Color InfoSoftBg = ColorTranslator.FromHtml("#EAF2FD");
    public static readonly Color GraySoftBg = ColorTranslator.FromHtml("#EEF1F5");

    private static readonly PrivateFontCollection PrivateFonts = new();
    private static FontFamily? _primaryFamily;
    private static FontFamily? _titleFamily;
    private static FontFamily? _secondaryFamily;

    public static Image? LogoImage { get; private set; }
    public static Image? NoPictureImage { get; private set; }
    public static Icon? AppIcon { get; private set; }

    public static void Initialize()
    {
        var fontDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        if (Directory.Exists(fontDir))
        {
            foreach (var file in Directory.GetFiles(fontDir, "*.ttf").Concat(Directory.GetFiles(fontDir, "*.otf")))
            {
                try { PrivateFonts.AddFontFile(file); }
                catch { /* Some OTF CFF fonts are unsupported by GDI+; gracefully fall back. */ }
            }
        }

        _primaryFamily = FindFamily("Helvetica") ?? FindFamily("Verdana") ?? FontFamily.GenericSansSerif;
        _titleFamily = FindFamily("Myriad Pro") ?? _primaryFamily;
        _secondaryFamily = FindFamily("Verdana") ?? _primaryFamily;

        var imgDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Images");
        NoPictureImage = TryLoadBitmap(Path.Combine(imgDir, "no-picture.png"));
        LogoImage = TryLoadBitmap(Path.Combine(imgDir, "suimei-logo.png")) ?? NoPictureImage;

        var iconImg = TryLoadBitmap(Path.Combine(imgDir, "appicon-48.png")) ?? LogoImage;
        if (iconImg is Bitmap bmp)
        {
            try { AppIcon = Icon.FromHandle(bmp.GetHicon()); } catch { }
        }
    }

    private static FontFamily? FindFamily(string name)
    {
        var match = PrivateFonts.Families.FirstOrDefault(f =>
            f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || f.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        if (match != null) return match;

        try
        {
            using var probe = new Font(name, 9f);
            if (probe.FontFamily.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return probe.FontFamily;
        }
        catch { }
        return null;
    }

    public static Font Body(float size = 9.5f, FontStyle style = FontStyle.Regular) =>
        new(_primaryFamily ?? FontFamily.GenericSansSerif, size, style);

    public static Font Title(float size = 14f, FontStyle style = FontStyle.Bold) =>
        new(_titleFamily ?? _primaryFamily ?? FontFamily.GenericSansSerif, size, style);

    public static Font Secondary(float size = 8.5f, FontStyle style = FontStyle.Regular) =>
        new(_secondaryFamily ?? _primaryFamily ?? FontFamily.GenericSansSerif, size, style);

    private static Image? TryLoadBitmap(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = Image.FromStream(fs);
            return new Bitmap(img);
        }
        catch { return null; }
    }

    /// <summary>
    /// Safe image loading with guaranteed fallback to no-picture.png per guidelines.
    /// </summary>
    public static Image? LoadImageOrFallback(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            var resolved = Path.IsPathRooted(path)
                ? path
                : Path.Combine(AppContext.BaseDirectory, "Assets", "Images", path);
            var img = TryLoadBitmap(resolved);
            if (img != null) return img;
        }
        return NoPictureImage;
    }

    public static void EnableDoubleBuffer(Control control)
    {
        try
        {
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(control, true);
        }
        catch { }
    }

    public static Panel MakeCard(Padding? padding = null, Color? bg = null)
    {
        var p = new Panel
        {
            BackColor = bg ?? CardBg,
            Padding = padding ?? new Padding(12),
            Margin = new Padding(0)
        };
        p.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderGray, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        EnableDoubleBuffer(p);
        return p;
    }

    public static Button MakePrimaryButton(string text, int width = 100, int height = 32)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = MainBlue,
            ForeColor = Color.White,
            Font = Body(9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        btn.FlatAppearance.MouseOverBackColor = DarkBlue;
        return btn;
    }

    public static Button MakeSecondaryButton(string text, int width = 100, int height = 32)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.White,
            ForeColor = TextPrimary,
            Font = Body(9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = BorderGray;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = InfoSoftBg;
        return btn;
    }

    public static Button MakeDangerButton(string text, int width = 100, int height = 32)
    {
        var btn = new Button
        {
            Text = text,
            Width = width,
            Height = height,
            FlatStyle = FlatStyle.Flat,
            BackColor = DangerRed,
            ForeColor = Color.White,
            Font = Body(9f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderSize = 0;
        return btn;
    }

    public static Label MakeBadge(string text, Color bg, Color fg)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            BackColor = bg,
            ForeColor = fg,
            Font = Secondary(8f, FontStyle.Bold),
            Padding = new Padding(6, 2, 6, 2),
            Margin = new Padding(0, 0, 6, 4)
        };
    }

    public static FlowLayoutPanel MakeLegendBar(params (Color Swatch, string Label)[] items)
    {
        var bar = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };

        var title = new Label
        {
            Text = "Legend:",
            AutoSize = true,
            Font = Secondary(8f, FontStyle.Bold),
            ForeColor = TextMuted,
            Margin = new Padding(0, 3, 6, 0)
        };
        bar.Controls.Add(title);

        foreach (var (swatch, label) in items)
        {
            var box = new Panel
            {
                Width = 11,
                Height = 11,
                BackColor = swatch,
                Margin = new Padding(2, 4, 4, 0)
            };
            var lbl = new Label
            {
                Text = label,
                AutoSize = true,
                Font = Secondary(8f, FontStyle.Regular),
                ForeColor = TextMuted,
                Margin = new Padding(0, 2, 10, 0)
            };
            bar.Controls.Add(box);
            bar.Controls.Add(lbl);
        }

        return bar;
    }

    public static void StyleGrid(DataGridView dgv)
    {
        EnableDoubleBuffer(dgv);
        dgv.BackgroundColor = Color.White;
        dgv.BorderStyle = BorderStyle.None;
        dgv.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        dgv.GridColor = BorderGray;
        dgv.EnableHeadersVisualStyles = false;
        dgv.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        dgv.ColumnHeadersDefaultCellStyle.BackColor = SubtleBg;
        dgv.ColumnHeadersDefaultCellStyle.ForeColor = DarkPurple;
        dgv.ColumnHeadersDefaultCellStyle.Font = Secondary(8.5f, FontStyle.Bold);
        dgv.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 6, 6, 6);
        dgv.ColumnHeadersHeight = 32;
        dgv.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        dgv.DefaultCellStyle.Font = Body(9f);
        dgv.DefaultCellStyle.ForeColor = TextPrimary;
        dgv.DefaultCellStyle.SelectionBackColor = InfoSoftBg;
        dgv.DefaultCellStyle.SelectionForeColor = TextPrimary;
        dgv.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
        dgv.RowTemplate.Height = 34;
        dgv.RowHeadersVisible = false;
        dgv.AllowUserToAddRows = false;
        dgv.AllowUserToDeleteRows = false;
        dgv.AllowUserToResizeRows = false;
        dgv.ReadOnly = true;
        dgv.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        dgv.MultiSelect = false;
        dgv.ScrollBars = ScrollBars.Both;
    }

    public static (Color Bg, Color Fg) StatusColors(string statusCode) => statusCode.ToUpperInvariant() switch
    {
        "STARTED" or "IN_PROGRESS" or "IN_PROCESS" or "RUNNING" => (InfoSoftBg, MainBlue),
        "PAUSED" or "WIP LOCKED" or "HOLD" or "FROZEN" => (AmberSoftBg, AmberText),
        "QC_PENDING" or "OPEN" or "ACKNOWLEDGED" => (ColorTranslator.FromHtml("#FFF3E0"), DarkGold),
        "COMPLETED" or "RELEASED" or "CLOSED" or "PASS" or "KITTED" => (SuccessSoftBg, SuccessGreen),
        "ASSIGNED" or "PROCESSING" => (ColorTranslator.FromHtml("#E3F4F8"), DarkBlue),
        "CANCELLED" or "FAIL" or "BLOCKED" or "OVERDUE" => (DangerSoftBg, DangerRed),
        _ => (GraySoftBg, TextMuted)
    };

    public static string FormatDate(DateTime? dt) =>
        dt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";

    public static string FormatDateTime(DateTime? dt) =>
        dt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "—";

    public static string FormatShortDateTime(DateTime? dt) =>
        dt?.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "—";

    public static string FormatQty(decimal v) =>
        v == decimal.Truncate(v)
            ? decimal.Truncate(v).ToString("0", CultureInfo.InvariantCulture)
            : v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string FormatAge(DateTime createdAt, DateTime now)
    {
        var mins = Math.Max(0, (int)Math.Floor((now - createdAt).TotalMinutes));
        if (mins < 60) return $"{mins}m";
        var hrs = mins / 60;
        var rem = mins % 60;
        if (hrs < 48) return $"{hrs}h {rem}m";
        var days = hrs / 24;
        return $"{days}d {hrs % 24}h";
    }
}
