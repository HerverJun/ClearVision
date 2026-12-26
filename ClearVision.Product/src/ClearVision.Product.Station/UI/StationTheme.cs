using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ClearVision.Product.Station.UI;

internal static class StationTheme
{
    public static string CurrentTheme { get; private set; } = "light";
    public static bool IsDarkMode => string.Equals(CurrentTheme, "dark", StringComparison.OrdinalIgnoreCase);

    // ClearVision Quiet Precision (Light & Dark modes — aligned with Studio tokens.css)
    public static Color BgCanvas { get; private set; } = Color.FromArgb(0xF2, 0xF3, 0xF5);
    public static Color Surface { get; private set; } = Color.FromArgb(0xFF, 0xFF, 0xFF);
    public static Color SurfaceSubtle { get; private set; } = Color.FromArgb(0xF7, 0xF7, 0xF8);
    public static Color SurfaceMuted { get; private set; } = Color.FromArgb(0xF1, 0xF2, 0xF4);
    public static Color SurfaceHover { get; private set; } = Color.FromArgb(0xE9, 0xEB, 0xEE);
    public static Color Border { get; private set; } = Color.FromArgb(0xDF, 0xE2, 0xE6);
    public static Color BorderStrong { get; private set; } = Color.FromArgb(0xCB, 0xD0, 0xD6);

    public static Color TextPrimary { get; private set; } = Color.FromArgb(0x20, 0x22, 0x26);
    public static Color TextSecondary { get; private set; } = Color.FromArgb(0x5C, 0x60, 0x68);
    public static Color TextSubtle { get; private set; } = Color.FromArgb(0x87, 0x8B, 0x93);

    // Brand Cinnabar accent
    public static Color Brand { get; private set; } = Color.FromArgb(0xB6, 0x45, 0x3C);
    public static Color BrandHover { get; private set; } = Color.FromArgb(0x9F, 0x39, 0x32);
    public static Color BrandSoft { get; private set; } = Color.FromArgb(0xFA, 0xEE, 0xED);

    // Industrial semantic colors
    public static Color Info { get; private set; } = Color.FromArgb(0x47, 0x73, 0x8F);
    public static Color InfoSoft { get; private set; } = Color.FromArgb(0xEB, 0xF2, 0xF6);
    public static Color Ok { get; private set; } = Color.FromArgb(0x16, 0x86, 0x6F);
    public static Color OkSoft { get; private set; } = Color.FromArgb(0xE7, 0xF5, 0xF1);
    public static Color Ng { get; private set; } = Color.FromArgb(0xD1, 0x2F, 0x3F);
    public static Color NgSoft { get; private set; } = Color.FromArgb(0xFC, 0xEA, 0xEC);
    public static Color Warn { get; private set; } = Color.FromArgb(0xB5, 0x6A, 0x0A);
    public static Color WarnSoft { get; private set; } = Color.FromArgb(0xFD, 0xF3, 0xE3);

    // Optical darkroom stage (theme-invariant for industrial image contrast)
    public static readonly Color StageBg = Color.FromArgb(0x0B, 0x0E, 0x14);
    public static readonly Color StageChrome = Color.FromArgb(0x12, 0x16, 0x1F);
    public static readonly Color StageBorder = Color.FromArgb(0x23, 0x29, 0x36);
    public static readonly Color StageText = Color.FromArgb(0xEC, 0xEE, 0xF1);
    public static readonly Color StageTextMuted = Color.FromArgb(0x9D, 0xA3, 0xAE);

    // Cached typography pool (avoid per-control GDI font leaks)
    public static readonly Font BodyFont = CreateSafeFont(9.5f, FontStyle.Regular, mono: false);
    public static readonly Font BodyBoldFont = CreateSafeFont(9.5f, FontStyle.Bold, mono: false);
    public static readonly Font CaptionFont = CreateSafeFont(8.5f, FontStyle.Regular, mono: false);
    public static readonly Font CaptionBoldFont = CreateSafeFont(8.5f, FontStyle.Bold, mono: false);
    public static readonly Font CardTitleFont = CreateSafeFont(9.5f, FontStyle.Bold, mono: false);
    public static readonly Font BrandTitleFont = CreateSafeFont(10.5f, FontStyle.Bold, mono: false);
    public static readonly Font KpiValueFont = CreateSafeFont(17f, FontStyle.Bold, mono: true);
    public static readonly Font KpiCompactFont = CreateSafeFont(12.5f, FontStyle.Bold, mono: true);
    public static readonly Font MonoFont = CreateSafeFont(8.75f, FontStyle.Regular, mono: true);
    public static readonly Font MonoBoldFont = CreateSafeFont(9f, FontStyle.Bold, mono: true);

    private static bool _initialized;

    public static void InitializeApplication(string? theme = null)
    {
        if (!string.IsNullOrWhiteSpace(theme))
        {
            ApplyTheme(theme);
        }

        if (_initialized)
        {
            return;
        }

        _initialized = true;

        System.Windows.Forms.Application.SetDefaultFont(BodyFont);

        // Industrial low-overhead AntdUI defaults: crisp flat vector rendering, zero animation/shadow overhead
        AntdUI.Config.Animation = false;
        AntdUI.Config.ShadowEnabled = false;
        AntdUI.Config.TextRenderingHighQuality = true;

        ApplyAntdPalette();
    }

    public static void ApplyTheme(string? theme)
    {
        var dark = string.Equals(theme?.Trim(), "dark", StringComparison.OrdinalIgnoreCase);
        CurrentTheme = dark ? "dark" : "light";

        if (dark)
        {
            BgCanvas = Color.FromArgb(0x10, 0x11, 0x14);
            Surface = Color.FromArgb(0x17, 0x18, 0x1B);
            SurfaceSubtle = Color.FromArgb(0x1D, 0x1F, 0x23);
            SurfaceMuted = Color.FromArgb(0x22, 0x25, 0x2B);
            SurfaceHover = Color.FromArgb(0x2A, 0x2E, 0x35);
            Border = Color.FromArgb(0x2A, 0x2D, 0x33);
            BorderStrong = Color.FromArgb(0x3A, 0x3E, 0x47);

            TextPrimary = Color.FromArgb(0xEC, 0xEE, 0xF1);
            TextSecondary = Color.FromArgb(0x9D, 0xA3, 0xAE);
            TextSubtle = Color.FromArgb(0x6F, 0x75, 0x80);

            Brand = Color.FromArgb(0xE0, 0x6A, 0x5F);
            BrandHover = Color.FromArgb(0xEB, 0x7A, 0x70);
            BrandSoft = Color.FromArgb(0x33, 0x23, 0x25);

            Info = Color.FromArgb(0x75, 0xA4, 0xBF);
            InfoSoft = Color.FromArgb(0x24, 0x2C, 0x32);
            Ok = Color.FromArgb(0x4E, 0xAC, 0x94);
            OkSoft = Color.FromArgb(0x1F, 0x2D, 0x2C);
            Ng = Color.FromArgb(0xF0, 0x5B, 0x6A);
            NgSoft = Color.FromArgb(0x35, 0x21, 0x26);
            Warn = Color.FromArgb(0xD2, 0x9A, 0x4A);
            WarnSoft = Color.FromArgb(0x35, 0x2D, 0x23);
        }
        else
        {
            BgCanvas = Color.FromArgb(0xF2, 0xF3, 0xF5);
            Surface = Color.FromArgb(0xFF, 0xFF, 0xFF);
            SurfaceSubtle = Color.FromArgb(0xF7, 0xF7, 0xF8);
            SurfaceMuted = Color.FromArgb(0xF1, 0xF2, 0xF4);
            SurfaceHover = Color.FromArgb(0xE9, 0xEB, 0xEE);
            Border = Color.FromArgb(0xDF, 0xE2, 0xE6);
            BorderStrong = Color.FromArgb(0xCB, 0xD0, 0xD6);

            TextPrimary = Color.FromArgb(0x20, 0x22, 0x26);
            TextSecondary = Color.FromArgb(0x5C, 0x60, 0x68);
            TextSubtle = Color.FromArgb(0x87, 0x8B, 0x93);

            Brand = Color.FromArgb(0xB6, 0x45, 0x3C);
            BrandHover = Color.FromArgb(0x9F, 0x39, 0x32);
            BrandSoft = Color.FromArgb(0xFA, 0xEE, 0xED);

            Info = Color.FromArgb(0x47, 0x73, 0x8F);
            InfoSoft = Color.FromArgb(0xEB, 0xF2, 0xF6);
            Ok = Color.FromArgb(0x16, 0x86, 0x6F);
            OkSoft = Color.FromArgb(0xE7, 0xF5, 0xF1);
            Ng = Color.FromArgb(0xD1, 0x2F, 0x3F);
            NgSoft = Color.FromArgb(0xFC, 0xEA, 0xEC);
            Warn = Color.FromArgb(0xB5, 0x6A, 0x0A);
            WarnSoft = Color.FromArgb(0xFD, 0xF3, 0xE3);
        }

        if (_initialized)
        {
            ApplyAntdPalette();
        }
    }

    private static void ApplyAntdPalette()
    {
        AntdUI.Config.Mode = IsDarkMode ? AntdUI.TMode.Dark : AntdUI.TMode.Light;

        AntdUI.Style.SetPrimary(Brand);
        AntdUI.Style.SetSuccess(Ok);
        AntdUI.Style.SetWarning(Warn);
        AntdUI.Style.SetError(Ng);
        AntdUI.Style.SetInfo(Info);
        AntdUI.Style.Set(AntdUI.Colour.PrimaryHover, BrandHover);
        AntdUI.Style.Set(AntdUI.Colour.DefaultBorder, Border);
        AntdUI.Style.Set(AntdUI.Colour.DefaultBg, Surface);
        AntdUI.Style.Set(AntdUI.Colour.DefaultColor, TextPrimary);
        AntdUI.Style.Set(AntdUI.Colour.TextBase, TextPrimary);
        AntdUI.Style.Set(AntdUI.Colour.Text, TextPrimary);
        AntdUI.Style.Set(AntdUI.Colour.TextSecondary, TextSecondary);
    }

    public static void StyleContextMenu(ContextMenuStrip menu)
    {
        menu.Font = BodyFont;
        menu.BackColor = Surface;
        menu.ForeColor = TextPrimary;
        menu.ShowImageMargin = false;
        menu.Padding = new Padding(4);
        menu.Renderer = new ToolStripProfessionalRenderer(new StationMenuColorTable());
    }

    public static void ConfigureWindowChrome(Form form, Color? captionColor = null)
    {
        form.BackColor = BgCanvas;
        form.ForeColor = TextPrimary;
        form.Font = BodyFont;

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        void ApplyDwm()
        {
            if (form.IsDisposed || !form.IsHandleCreated)
            {
                return;
            }

            try
            {
                var darkMode = IsDarkMode ? 1 : 0;
                _ = DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref darkMode, sizeof(int));

                var color = captionColor ?? SurfaceSubtle;
                var colorRef = color.R | (color.G << 8) | (color.B << 16);
                _ = DwmSetWindowAttribute(form.Handle, DwmwaCaptionColor, ref colorRef, sizeof(int));

                var borderRef = Border.R | (Border.G << 8) | (Border.B << 16);
                _ = DwmSetWindowAttribute(form.Handle, DwmwaBorderColor, ref borderRef, sizeof(int));
            }
            catch
            {
                // Best-effort on Windows 11+; safely ignored on older Windows builds.
            }
        }

        if (form.IsHandleCreated)
        {
            ApplyDwm();
        }
        else
        {
            form.HandleCreated += (_, _) => ApplyDwm();
        }
    }

    public static StationCardPanel CreateCard(Padding? padding = null, Color? background = null, int radius = 8, bool autoHeight = false)
    {
        var card = new StationCardPanel
        {
            Back = background ?? Surface,
            BackColor = Color.Transparent,
            BorderColor = Border,
            BorderWidth = 1f,
            Radius = radius,
            Shadow = 0,
            Padding = padding ?? new Padding(12, 10, 12, 10),
            Margin = new Padding(0),
            AutoHeightToContent = autoHeight,
            AutoSize = autoHeight
        };
        EnableDoubleBuffering(card);
        return card;
    }

    public static AntdUI.Button CreateButton(
        string text,
        AntdUI.TTypeMini type = AntdUI.TTypeMini.Default,
        EventHandler? onClick = null,
        int height = 32,
        bool ghost = false,
        string? iconSvg = null,
        Padding? padding = null,
        Padding? margin = null)
    {
        var button = new AntdUI.Button
        {
            Text = text,
            Type = type,
            Ghost = ghost,
            Radius = 6,
            WaveSize = 0,
            Height = height,
            Font = BodyFont,
            AutoSize = true,
            AutoSizeMode = AntdUI.TAutoSize.Width,
            Padding = padding ?? new Padding(12, 0, 12, 0),
            Margin = margin ?? new Padding(0, 0, 6, 0),
            BorderWidth = type == AntdUI.TTypeMini.Default ? 1f : 0f,
            DefaultBack = Surface,
            DefaultBorderColor = BorderStrong,
            IconSvg = iconSvg
        };

        if (type == AntdUI.TTypeMini.Default && !ghost)
        {
            button.ForeColor = TextPrimary;
            button.BackHover = SurfaceHover;
        }
        else if (ghost && type == AntdUI.TTypeMini.Default)
        {
            button.BorderWidth = 0f;
            button.ForeColor = TextSecondary;
            button.BackHover = SurfaceHover;
        }

        if (onClick != null)
        {
            button.Click += onClick;
        }

        return button;
    }

    public static AntdUI.Input CreateInput(string? placeholder = null, bool readOnly = false, bool password = false, int height = 32)
    {
        return new AntdUI.Input
        {
            Height = height,
            Radius = 6,
            WaveSize = 0,
            BorderWidth = 1f,
            BorderColor = BorderStrong,
            BorderHover = Brand,
            BorderActive = Brand,
            BackColor = Surface,
            ForeColor = TextPrimary,
            Font = BodyFont,
            PlaceholderText = placeholder ?? string.Empty,
            PlaceholderColor = TextSubtle,
            ReadOnly = readOnly,
            UseSystemPasswordChar = password
        };
    }

    public static AntdUI.InputNumber CreateNumberInput(decimal min, decimal max, decimal value, int decimals, decimal increment = 1m, int height = 32)
    {
        var clamped = Math.Clamp(value, min, max);
        return new AntdUI.InputNumber
        {
            Height = height,
            Radius = 6,
            WaveSize = 0,
            BorderWidth = 1f,
            BorderColor = BorderStrong,
            BorderHover = Brand,
            BorderActive = Brand,
            BackColor = Surface,
            ForeColor = TextPrimary,
            Font = MonoFont,
            Minimum = min,
            Maximum = max,
            DecimalPlaces = decimals,
            Increment = increment <= 0 ? 1m : increment,
            Value = clamped,
            ThousandsSeparator = decimals == 0 && max >= 1000m,
            WheelModifyEnabled = false,
            ShowControl = true
        };
    }

    public static AntdUI.Select CreateSelect(IEnumerable<string> items, int height = 32)
    {
        var select = new AntdUI.Select
        {
            Height = height,
            Radius = 6,
            WaveSize = 0,
            BorderWidth = 1f,
            BorderColor = BorderStrong,
            BorderHover = Brand,
            BorderActive = Brand,
            BackColor = Surface,
            ForeColor = TextPrimary,
            Font = BodyFont,
            List = true,
            WheelModifyEnabled = false
        };
        foreach (var item in items)
        {
            select.Items.Add(item);
        }

        return select;
    }

    public static AntdUI.Checkbox CreateCheckbox(string text, bool isChecked = false)
    {
        return new AntdUI.Checkbox
        {
            Text = text,
            Checked = isChecked,
            Font = BodyFont,
            ForeColor = TextPrimary,
            Fill = Brand,
            AutoSize = true
        };
    }

    public static AntdUI.Switch CreateSwitch(bool isChecked = false)
    {
        return new AntdUI.Switch
        {
            Checked = isChecked,
            Fill = Brand,
            FillHover = BrandHover,
            WaveSize = 0,
            Size = new Size(44, 24)
        };
    }

    public static AntdUI.Tag CreateTag(string text, AntdUI.TTypeMini type = AntdUI.TTypeMini.Default)
    {
        return new AntdUI.Tag
        {
            Text = text,
            Type = type,
            Radius = 5,
            BorderWidth = 1f,
            Font = CaptionBoldFont,
            AutoSize = true,
            Padding = new Padding(6, 2, 6, 2)
        };
    }

    public static AntdUI.Badge CreateStatusBadge(string text, AntdUI.TState state = AntdUI.TState.Default)
    {
        return new AntdUI.Badge
        {
            Text = text,
            State = state,
            Font = CaptionBoldFont,
            ForeColor = TextPrimary,
            AutoSize = true
        };
    }

    public static Label CreateSectionTitle(string text)
    {
        return new Label
        {
            Text = text,
            Font = CardTitleFont,
            ForeColor = TextPrimary,
            AutoSize = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
    }

    public static Label CreateMutedLabel(string text, Font? font = null)
    {
        return new Label
        {
            Text = text,
            Font = font ?? CaptionFont,
            ForeColor = TextSecondary,
            AutoSize = true,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
    }

    public static void StyleDataGridView(DataGridView grid)
    {
        grid.BackgroundColor = Surface;
        grid.BorderStyle = BorderStyle.FixedSingle;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Border;
        grid.EnableHeadersVisualStyles = false;
        grid.RowHeadersVisible = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 32;
        grid.RowTemplate.Height = 30;
        grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Surface,
            ForeColor = TextPrimary,
            SelectionBackColor = BrandSoft,
            SelectionForeColor = TextPrimary,
            Font = BodyFont,
            Padding = new Padding(6, 0, 6, 0)
        };
        grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = SurfaceSubtle,
            ForeColor = TextPrimary,
            SelectionBackColor = BrandSoft,
            SelectionForeColor = TextPrimary
        };
        grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = SurfaceMuted,
            ForeColor = TextSecondary,
            SelectionBackColor = SurfaceMuted,
            SelectionForeColor = TextSecondary,
            Font = CaptionBoldFont,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0)
        };
        EnableDoubleBuffering(grid);
    }

    public static void SetSelectValue(AntdUI.Select select, string value)
    {
        var count = select.Items.Count;
        for (var i = 0; i < count; i += 1)
        {
            var text = select.Items[i]?.ToString() ?? string.Empty;
            if (text.Equals(value, StringComparison.OrdinalIgnoreCase))
            {
                if (select.SelectedIndex != i)
                {
                    select.SelectedIndex = i;
                }

                return;
            }
        }

        if (count > 0 && select.SelectedIndex != 0)
        {
            select.SelectedIndex = 0;
        }
    }

    public static string GetSelectText(AntdUI.Select select)
    {
        return select.SelectedValue?.ToString() ?? select.Text ?? string.Empty;
    }

    public static void SetLabelIfChanged(Label label, string text, Color? foreColor = null)
    {
        if (!string.Equals(label.Text, text, StringComparison.Ordinal))
        {
            label.Text = text;
        }

        if (foreColor.HasValue && label.ForeColor != foreColor.Value)
        {
            label.ForeColor = foreColor.Value;
        }
    }

    public static void SetTagIfChanged(AntdUI.Tag tag, string text, AntdUI.TTypeMini type)
    {
        if (!string.Equals(tag.Text, text, StringComparison.Ordinal))
        {
            tag.Text = text;
        }

        if (tag.Type != type)
        {
            tag.Type = type;
        }
    }

    public static void SetBadgeIfChanged(AntdUI.Badge badge, string text, AntdUI.TState state, Color? foreColor = null)
    {
        if (!string.Equals(badge.Text, text, StringComparison.Ordinal))
        {
            badge.Text = text;
        }

        if (badge.State != state)
        {
            badge.State = state;
        }

        if (foreColor.HasValue && badge.ForeColor != foreColor.Value)
        {
            badge.ForeColor = foreColor.Value;
        }
    }

    public static void EnableDoubleBuffering(Control control)
    {
        try
        {
            var property = typeof(Control).GetProperty(
                "DoubleBuffered",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            property?.SetValue(control, true, null);
        }
        catch
        {
            // Ignore if inaccessible.
        }
    }

    public static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(2, radius * 2);
        var arc = new Rectangle(rect.Location, new Size(diameter, diameter));
        path.AddArc(arc, 180, 90);
        arc.X = rect.Right - diameter;
        path.AddArc(arc, 270, 90);
        arc.Y = rect.Bottom - diameter;
        path.AddArc(arc, 0, 90);
        arc.X = rect.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Font CreateSafeFont(float size, FontStyle style, bool mono)
    {
        var candidates = mono
            ? new[] { "Cascadia Mono", "Consolas", "Courier New" }
            : new[] { "Segoe UI Variable Text", "Microsoft YaHei UI", "Segoe UI", "Microsoft YaHei" };

        foreach (var familyName in candidates)
        {
            try
            {
                using var family = new FontFamily(familyName);
                if (family.IsStyleAvailable(style))
                {
                    return new Font(familyName, size, style, GraphicsUnit.Point);
                }
            }
            catch
            {
                // Try next fallback family.
            }
        }

        return new Font(SystemFonts.DefaultFont.FontFamily, size, style, GraphicsUnit.Point);
    }

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private sealed class StationMenuColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;
        public override Color MenuBorder => BorderStrong;
        public override Color MenuItemBorder => Border;
        public override Color MenuItemSelected => SurfaceHover;
        public override Color MenuItemSelectedGradientBegin => SurfaceHover;
        public override Color MenuItemSelectedGradientEnd => SurfaceHover;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
    }
}

/// <summary>
/// Thin AntdUI.Panel subclass that implements proper content-driven GetPreferredSize
/// so AutoSize cards inside TableLayoutPanel expand and shrink cleanly when child rows toggle visibility.
/// </summary>
internal sealed class StationCardPanel : AntdUI.Panel
{
    public bool AutoHeightToContent { get; set; }

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (!AutoHeightToContent || Controls.Count == 0)
        {
            return base.GetPreferredSize(proposedSize);
        }

        var hasProposedWidth = proposedSize.Width > 0 && proposedSize.Width < int.MaxValue / 2;
        var referenceWidth = hasProposedWidth
            ? proposedSize.Width
            : (Width > 0 ? Width : 280);
        var availableContentWidth = Math.Max(40, referenceWidth - Padding.Horizontal - 2);

        var maxChildHeight = 0;
        foreach (Control child in Controls)
        {
            if (!child.Visible)
            {
                continue;
            }

            var childPreferred = child.GetPreferredSize(new Size(availableContentWidth, 0));
            var height = Math.Max(childPreferred.Height, child.MinimumSize.Height);
            maxChildHeight = Math.Max(maxChildHeight, height + child.Margin.Vertical);
        }

        var borderAllowance = Math.Max(2, (int)Math.Ceiling(BorderWidth * 2f));
        var totalHeight = Math.Max(MinimumSize.Height, maxChildHeight + Padding.Vertical + borderAllowance);
        return new Size(referenceWidth, totalHeight);
    }

    public void SyncAutoHeight()
    {
        if (!AutoHeightToContent || Controls.Count == 0)
        {
            return;
        }

        var width = Width > 0 ? Width : (Parent?.ClientSize.Width ?? 280);
        var preferredHeight = GetPreferredSize(new Size(width, 0)).Height;
        if (preferredHeight > 0 && Height != preferredHeight)
        {
            Height = preferredHeight;
            Parent?.PerformLayout();
        }
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control != null)
        {
            e.Control.SizeChanged += OnChildGeometryChanged;
            e.Control.Layout += OnChildLayoutChanged;
        }
    }

    protected override void OnControlRemoved(ControlEventArgs e)
    {
        if (e.Control != null)
        {
            e.Control.SizeChanged -= OnChildGeometryChanged;
            e.Control.Layout -= OnChildLayoutChanged;
        }

        base.OnControlRemoved(e);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        SyncAutoHeight();
    }

    private void OnChildGeometryChanged(object? sender, EventArgs e) => SyncAutoHeight();

    private void OnChildLayoutChanged(object? sender, LayoutEventArgs e) => SyncAutoHeight();
}
