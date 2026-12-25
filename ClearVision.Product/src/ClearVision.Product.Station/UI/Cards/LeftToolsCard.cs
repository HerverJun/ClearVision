namespace ClearVision.Product.Station.UI.Cards;

/// <summary>
/// Package-adaptive left-sidebar tools card hosting RuntimeParameterPanel and ProjectVariableCard.
/// Automatically switches between: hidden (neither), single-panel (only one), and AntdUI.Tabs (both).
/// </summary>
internal sealed class LeftToolsCard : UserControl
{
    private readonly AntdUI.Panel _shell;
    private readonly Label _singleTitleLabel;
    private readonly AntdUI.Tabs _tabs;
    private readonly AntdUI.TabPage _paramTabPage;
    private readonly AntdUI.TabPage _variableTabPage;
    private readonly Panel _singleContentHost;
    private readonly RuntimeParameterPanel _parameterPanel;
    private readonly ProjectVariableCard _variableCard;

    public LeftToolsCard(RuntimeParameterPanel parameterPanel, ProjectVariableCard variableCard)
    {
        _parameterPanel = parameterPanel;
        _variableCard = variableCard;

        Dock = DockStyle.Fill;
        BackColor = Color.Transparent;
        Margin = new Padding(0);
        Visible = false;

        _shell = StationTheme.CreateCard(new Padding(12, 10, 12, 10));
        _shell.Dock = DockStyle.Fill;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _singleTitleLabel = StationTheme.CreateSectionTitle("现场参数");
        _singleTitleLabel.Dock = DockStyle.Top;
        _singleTitleLabel.Margin = new Padding(0, 0, 0, 8);
        _singleTitleLabel.Visible = false;

        _singleContentHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Visible = false
        };

        _tabs = new AntdUI.Tabs
        {
            Dock = DockStyle.Fill,
            Type = AntdUI.TabType.Line,
            Gap = 6,
            Font = StationTheme.CaptionBoldFont,
            Visible = false
        };

        _paramTabPage = new AntdUI.TabPage
        {
            Text = "现场参数",
            BackColor = StationTheme.Surface,
            Padding = new Padding(0, 8, 0, 0)
        };
        _variableTabPage = new AntdUI.TabPage
        {
            Text = "全局变量",
            BackColor = StationTheme.Surface,
            Padding = new Padding(0, 8, 0, 0)
        };

        _tabs.Pages.Add(_paramTabPage);
        _tabs.Pages.Add(_variableTabPage);

        layout.Controls.Add(_singleTitleLabel, 0, 0);
        layout.Controls.Add(_singleContentHost, 0, 1);

        // Keep tabs docked inside the same shell directly when both panels are active
        _shell.Controls.Add(_tabs);
        _shell.Controls.Add(layout);
        Controls.Add(_shell);
    }

    public void ApplyCapabilities(StationUiCapabilityPlan plan)
    {
        SuspendLayout();
        try
        {
            var showParams = plan.ShowRuntimeParameters;
            var showVars = plan.ShowGlobalVariables;

            if (!showParams && !showVars)
            {
                Visible = false;
                return;
            }

            Visible = true;
            DetachToolControls();

            if (showParams && showVars)
            {
                _singleTitleLabel.Visible = false;
                _singleContentHost.Visible = false;

                _paramTabPage.Text = $"现场参数 ({plan.TunableParameterCount})";
                _variableTabPage.Text = $"全局变量 ({plan.GlobalVariableCount})";

                _parameterPanel.Dock = DockStyle.Fill;
                _variableCard.Dock = DockStyle.Fill;
                _paramTabPage.Controls.Add(_parameterPanel);
                _variableTabPage.Controls.Add(_variableCard);

                _tabs.Visible = true;
                _tabs.BringToFront();
            }
            else if (showParams)
            {
                _tabs.Visible = false;
                _singleTitleLabel.Text = $"现场参数 ({plan.TunableParameterCount})";
                _singleTitleLabel.Visible = true;

                _parameterPanel.Dock = DockStyle.Fill;
                _singleContentHost.Controls.Add(_parameterPanel);
                _singleContentHost.Visible = true;
                _singleContentHost.Parent?.BringToFront();
            }
            else
            {
                _tabs.Visible = false;
                _singleTitleLabel.Text = $"全局变量 ({plan.GlobalVariableCount})";
                _singleTitleLabel.Visible = true;

                _variableCard.Dock = DockStyle.Fill;
                _singleContentHost.Controls.Add(_variableCard);
                _singleContentHost.Visible = true;
                _singleContentHost.Parent?.BringToFront();
            }
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    private void DetachToolControls()
    {
        _parameterPanel.Parent?.Controls.Remove(_parameterPanel);
        _variableCard.Parent?.Controls.Remove(_variableCard);
    }
}
