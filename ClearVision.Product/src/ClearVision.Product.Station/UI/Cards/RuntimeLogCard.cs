namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Runtime log card styled with monospace typography and subtle container chrome,
/// preserving bounded queue retention and adding a quick clear button.
/// </summary>
internal sealed class RuntimeLogCard : UserControl
{
    private const int LargeLogRetainedLineCount = 1000;
    private const int MaxLogTrimBatchSize = 1000;

    private readonly AntdUI.Panel _shell;
    private readonly TextBox _logTextBox;
    private readonly Queue<string> _logLines = new();

    public RuntimeLogCard()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        Margin = new Padding(0);

        _shell = StationTheme.CreateCard(new Padding(12, 10, 12, 10));
        _shell.Dock = DockStyle.Fill;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 6)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = StationTheme.CreateSectionTitle("运行日志");
        title.Anchor = AnchorStyles.Left;

        var clearBtn = StationTheme.CreateButton("清空", AntdUI.TTypeMini.Default, (_, _) => Clear(), height: 24, ghost: true);
        clearBtn.Font = StationTheme.CaptionFont;
        clearBtn.Padding = new Padding(8, 0, 8, 0);
        clearBtn.Margin = new Padding(0);
        clearBtn.Anchor = AnchorStyles.Right;

        header.Controls.Add(title, 0, 0);
        header.Controls.Add(clearBtn, 1, 0);

        var logWrap = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = StationTheme.SurfaceSubtle,
            Padding = new Padding(6, 4, 4, 4)
        };

        _logTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = StationTheme.SurfaceSubtle,
            ForeColor = StationTheme.TextSecondary,
            Font = StationTheme.MonoFont
        };
        logWrap.Controls.Add(_logTextBox);

        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(logWrap, 0, 1);
        _shell.Controls.Add(layout);
        Controls.Add(_shell);
    }

    public void AppendLog(string message, int retainedLineCount)
    {
        var timestamped = $"[{DateTime.Now:HH:mm:ss}] {message}";
        var effectiveLimit = Math.Max(0, retainedLineCount);
        if (effectiveLimit == 0)
        {
            Clear();
            return;
        }

        _logLines.Enqueue(timestamped);
        if (_logLines.Count > effectiveLimit + GetLogTrimBatchSize(effectiveLimit))
        {
            while (_logLines.Count > effectiveLimit)
            {
                _logLines.Dequeue();
            }

            _logTextBox.Lines = _logLines.ToArray();
        }
        else
        {
            if (_logTextBox.TextLength > 0)
            {
                _logTextBox.AppendText(Environment.NewLine);
            }

            _logTextBox.AppendText(timestamped);
        }

        _logTextBox.SelectionStart = _logTextBox.TextLength;
        _logTextBox.ScrollToCaret();
    }

    public void Clear()
    {
        _logLines.Clear();
        _logTextBox.Clear();
    }

    private static int GetLogTrimBatchSize(int retainedLineCount)
    {
        if (retainedLineCount < LargeLogRetainedLineCount)
        {
            return 0;
        }

        return Math.Min(MaxLogTrimBatchSize, Math.Max(32, retainedLineCount / 20));
    }
}
