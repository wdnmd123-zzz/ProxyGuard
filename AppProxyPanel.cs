using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ProxyGuard
{
    internal sealed class AppProxyPanelContext
    {
        public AppProxyKind Kind;
        public string ConfigPath;
        public Func<NodeGuardConfig> LoadConfig;
        public Action<NodeGuardConfig> OnConfigApplied;
        public Action<int> OnProxyPortChanged;
        public Action OpenLogViewer;
    }

    /// <summary>
    /// Shared panel for Codex Proxy and Claude Proxy tabs. Follows IosTheme and matches
    /// the layout and interaction style of AntigravityPanel.
    /// </summary>
    internal sealed class AppProxyPanel : TableLayoutPanel
    {
        private const int StatusRefreshMs = 6000;

        private readonly AppProxyPanelContext _ctx;
        private readonly AppProxyManager _manager = new AppProxyManager();
        private readonly ToolTip _toolTip = new ToolTip();
        private readonly Font _fontTitle;
        private readonly Font _fontBold;
        private readonly Font _fontHint;
        private readonly Font _fontBadge;
        private readonly System.Windows.Forms.Timer _statusTimer;
        private readonly string _displayName;
        private readonly string _logTag;

        private readonly IosScrollHostPanel _scroll;
        private readonly TableLayoutPanel _cards;

        // ---- Feature switch and disabled notice
        private readonly IosCardLayoutPanel _featureCard;
        private readonly TableLayoutPanel _featureHeaderRow;
        private readonly FlowLayoutPanel _featureToggleFlow;
        private readonly IosToggleSwitch _chkFeatureEnabled;
        private readonly Label _lblFeatureSub;
        private readonly IosPillBadge _badgeFeatureState;
        private readonly IosStatusBanner _disabledBanner;

        // ---- Card 1: client, launcher & CLI management
        private readonly IosCardLayoutPanel _clientCard;
        private readonly Label _lblClientHeader;
        private readonly TableLayoutPanel _clientDirRow;
        private readonly Label _lblClientTarget;
        private readonly FlowLayoutPanel _clientDirButtons;
        private readonly IosButton _btnChooseExe;
        private readonly IosButton _btnSwitchCandidate;
        private readonly IosButton _btnRedetect;
        private readonly FlowLayoutPanel _clientBadgeFlow;
        private readonly IosPillBadge _badgeRunState;
        private readonly IosPillBadge _badgeCliState;
        private readonly IosPillBadge _badgeShortcut;
        private readonly IosDotStatusLabel _lblClientDetail;
        private readonly FlowLayoutPanel _clientActions;
        private readonly IosButton _btnLaunchRestart;
        private readonly IosButton _btnShortcut;
        private readonly IosButton _btnSyncCli;
        private readonly IosButton _btnClearCli;
        private readonly IosButton _btnOpenCli;
        private readonly IosButton _btnOpenLog;
        private readonly IosToggleSwitch _chkGuardEnabled;
        private readonly IosToggleSwitch _chkSyncCliEnabled;

        // ---- Card 2: proxy connection
        private readonly IosCardLayoutPanel _proxyCard;
        private readonly Label _lblProxyHeader;
        private readonly FlowLayoutPanel _proxyMainFlow;
        private readonly Label _lblTypeCaption;
        private readonly IosSegmentedControl _segType;
        private readonly Label _lblHostCaption;
        private readonly IosTextBox _txtHost;
        private readonly Label _lblPortCaption;
        private readonly IosTextBox _txtPort;
        private readonly FlowLayoutPanel _presetFlow;
        private readonly TableLayoutPanel _bypassRow;
        private readonly Label _lblBypassCaption;
        private readonly IosTextBox _txtBypass;
        private readonly Label _lblPortNote;
        private readonly FlowLayoutPanel _authFlow;
        private readonly Label _lblUserCaption;
        private readonly IosTextBox _txtUser;
        private readonly Label _lblPassCaption;
        private readonly IosTextBox _txtPass;
        private readonly IosButton _btnShowPass;
        private readonly FlowLayoutPanel _proxyActionFlow;
        private readonly IosButton _btnTest;
        private readonly Label _lblTestResult;
        private readonly IosButton _btnSaveProxy;
        private readonly IosButton _btnRevert;

        // ---- Card 3: local proxy scan
        private readonly IosCardLayoutPanel _scanCard;
        private readonly Label _lblScanHeader;
        private readonly FlowLayoutPanel _scanTopFlow;
        private readonly IosButton _btnScan;
        private readonly Label _lblScanStatus;
        private readonly FlowLayoutPanel _scanFlow;

        private enum DetailTone
        {
            Muted,
            Success,
            Warning,
            Danger
        }

        private ExternalAppProxyConfig _loadedConfig;
        private AppProxyStatus _lastStatus;
        private bool _suppressEvents;
        private bool _passwordVisible;
        private DetailTone _detailTone = DetailTone.Muted;
        private int _busyStatus;
        private int _busyScan;
        private int _busyRestart;
        private int _busyTest;

        public AppProxyPanel(AppProxyPanelContext context)
        {
            _ctx = context != null ? context : new AppProxyPanelContext();
            _displayName = AppProxyPaths.GetDisplayName(_ctx.Kind);
            _logTag = _ctx.Kind == AppProxyKind.Codex ? "CODEX" : "CLAUDE";
            _loadedConfig = ReadCurrentAppConfig();

            _fontTitle = IosTheme.CreateFont(9.5f, FontStyle.Bold);
            _fontBold = IosTheme.CreateFont(9f, FontStyle.Bold);
            _fontHint = IosTheme.CreateFont(8.3f, FontStyle.Regular);
            _fontBadge = IosTheme.CreateFont(8f, FontStyle.Bold);

            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);

            ColumnCount = 1;
            RowCount = 1;
            Dock = DockStyle.Fill;
            Margin = new Padding(0);
            Padding = new Padding(0);
            BackColor = IosTheme.CanvasBg;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _scroll = new IosScrollHostPanel();
            _scroll.Dock = DockStyle.Fill;
            _scroll.Margin = new Padding(0, 0, 0, 7);

            _cards = new IosBufferedTableLayoutPanel();
            _cards.Dock = DockStyle.Top;
            _cards.AutoSize = true;
            _cards.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _cards.ColumnCount = 1;
            _cards.RowCount = 5;
            _cards.Margin = new Padding(0);
            _cards.Padding = new Padding(0);
            _cards.BackColor = IosTheme.CanvasBg;
            _cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 5; i++)
            {
                _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            // ================= Feature switch and disabled notice =================
            _featureCard = new IosCardLayoutPanel();
            _featureCard.Dock = DockStyle.Fill;
            _featureCard.AutoSize = true;
            _featureCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _featureCard.ColumnCount = 1;
            _featureCard.RowCount = 1;
            _featureCard.Padding = new Padding(14, 8, 14, 10);
            _featureCard.Margin = new Padding(0, 0, 0, 7);
            _featureCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _featureCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _featureHeaderRow = new TableLayoutPanel();
            _featureHeaderRow.Dock = DockStyle.Fill;
            _featureHeaderRow.AutoSize = true;
            _featureHeaderRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _featureHeaderRow.ColumnCount = 2;
            _featureHeaderRow.RowCount = 1;
            _featureHeaderRow.BackColor = IosTheme.CardBg;
            _featureHeaderRow.Margin = new Padding(0);
            _featureHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _featureHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _featureHeaderRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _featureToggleFlow = new FlowLayoutPanel();
            _featureToggleFlow.AutoSize = true;
            _featureToggleFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _featureToggleFlow.Anchor = AnchorStyles.Left;
            _featureToggleFlow.WrapContents = false;
            _featureToggleFlow.BackColor = IosTheme.CardBg;
            _featureToggleFlow.Margin = new Padding(0);

            _chkFeatureEnabled = new IosToggleSwitch();
            _chkFeatureEnabled.Text = "启用 " + _displayName + " Proxy";
            _chkFeatureEnabled.Font = _fontTitle;
            _chkFeatureEnabled.Compact = false;
            _chkFeatureEnabled.Checked = _loadedConfig.Enabled;
            _chkFeatureEnabled.Margin = new Padding(0, 1, 10, 0);
            _chkFeatureEnabled.ConfirmToggle = OnConfirmToggleFeature;
            _chkFeatureEnabled.CheckedChanged += OnFeatureToggle;

            _lblFeatureSub = new Label();
            _lblFeatureSub.Text = _ctx.Kind == AppProxyKind.Codex
                ? "无侵入代理启动 Codex 桌面端，并同步 Codex CLI"
                : "无侵入代理启动 Claude 桌面端，并无损同步 Claude Code CLI";
            _lblFeatureSub.AutoSize = true;
            _lblFeatureSub.Font = _fontHint;
            _lblFeatureSub.ForeColor = IosTheme.TextTertiary;
            _lblFeatureSub.BackColor = IosTheme.CardBg;
            _lblFeatureSub.Anchor = AnchorStyles.Left;
            _lblFeatureSub.Margin = new Padding(0, 4, 0, 0);

            _badgeFeatureState = new IosPillBadge();
            _badgeFeatureState.Font = _fontBadge;
            _badgeFeatureState.Anchor = AnchorStyles.Right;
            _badgeFeatureState.Margin = new Padding(8, 0, 0, 0);

            _featureToggleFlow.Controls.Add(_chkFeatureEnabled);
            _featureToggleFlow.Controls.Add(_lblFeatureSub);
            _featureHeaderRow.Controls.Add(_featureToggleFlow, 0, 0);
            _featureHeaderRow.Controls.Add(_badgeFeatureState, 1, 0);
            _featureCard.Controls.Add(_featureHeaderRow, 0, 0);
            _cards.Controls.Add(_featureCard, 0, 0);

            _disabledBanner = new IosStatusBanner();
            _disabledBanner.Text = _displayName + " Proxy 已关闭：已停止后台提醒与页面操作（不会删除已创建的快捷方式或修改现有 CLI 配置）";
            _disabledBanner.Tone = IosStatusTone.Warning;
            _disabledBanner.OuterBackColor = IosTheme.CanvasBg;
            _disabledBanner.Height = 34;
            _disabledBanner.Dock = DockStyle.Fill;
            _disabledBanner.Visible = !_loadedConfig.Enabled;
            _disabledBanner.Margin = _loadedConfig.Enabled ? Padding.Empty : new Padding(0, 0, 0, 7);
            _cards.Controls.Add(_disabledBanner, 0, 1);

            // ================= Card 1: client, launcher & CLI management =================
            _clientCard = new IosCardLayoutPanel();
            _clientCard.Dock = DockStyle.Fill;
            _clientCard.AutoSize = true;
            _clientCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientCard.ColumnCount = 1;
            _clientCard.RowCount = 7;
            _clientCard.DividerAfterRows = new int[] { 0 };
            _clientCard.Padding = new Padding(14, 8, 14, 10);
            _clientCard.Margin = new Padding(0, 0, 0, 7);
            _clientCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 7; i++)
            {
                _clientCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            _lblClientHeader = new Label();
            _lblClientHeader.Text = _displayName + " 桌面端与 CLI 管理";
            _lblClientHeader.AutoSize = true;
            _lblClientHeader.Font = _fontTitle;
            _lblClientHeader.ForeColor = IosTheme.TextPrimary;
            _lblClientHeader.BackColor = IosTheme.CardBg;
            _lblClientHeader.Anchor = AnchorStyles.Left;
            _lblClientHeader.Margin = new Padding(0, 0, 0, 7);

            _clientDirRow = new TableLayoutPanel();
            _clientDirRow.ColumnCount = 2;
            _clientDirRow.RowCount = 1;
            _clientDirRow.AutoSize = true;
            _clientDirRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientDirRow.Dock = DockStyle.Fill;
            _clientDirRow.BackColor = IosTheme.CardBg;
            _clientDirRow.Margin = new Padding(0, 0, 0, 7);
            _clientDirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _clientDirRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _clientDirRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblClientTarget = new Label();
            _lblClientTarget.Text = "启动目标: 正在检测...";
            _lblClientTarget.AutoSize = false;
            _lblClientTarget.Height = 29;
            _lblClientTarget.Dock = DockStyle.Fill;
            _lblClientTarget.TextAlign = ContentAlignment.MiddleLeft;
            _lblClientTarget.AutoEllipsis = true;
            _lblClientTarget.Font = _fontHint;
            _lblClientTarget.ForeColor = IosTheme.TextSecondary;
            _lblClientTarget.BackColor = IosTheme.CardBg;
            _lblClientTarget.Margin = new Padding(0, 0, 8, 0);

            _clientDirButtons = new FlowLayoutPanel();
            _clientDirButtons.AutoSize = true;
            _clientDirButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientDirButtons.WrapContents = false;
            _clientDirButtons.Anchor = AnchorStyles.Left;
            _clientDirButtons.BackColor = IosTheme.CardBg;
            _clientDirButtons.Margin = new Padding(0);

            _btnChooseExe = new IosButton();
            _btnChooseExe.Text = "选择程序...";
            _btnChooseExe.ButtonStyle = IosButtonStyle.Secondary;
            _btnChooseExe.Padding = new Padding(10, 4, 10, 4);
            _btnChooseExe.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnChooseExe, "手动指定 " + _displayName + " 桌面端可执行程序或 MSIX 别名");
            _btnChooseExe.Click += OnChooseExeClick;

            _btnSwitchCandidate = new IosButton();
            _btnSwitchCandidate.Text = "切换版本";
            _btnSwitchCandidate.ButtonStyle = IosButtonStyle.Secondary;
            _btnSwitchCandidate.Padding = new Padding(10, 4, 10, 4);
            _btnSwitchCandidate.Margin = new Padding(0, 0, 6, 0);
            _btnSwitchCandidate.Visible = false;
            _toolTip.SetToolTip(_btnSwitchCandidate, "在已检测到的多个桌面端版本之间切换（例如 MSIX 版与便携版）");
            _btnSwitchCandidate.Click += OnSwitchCandidateClick;

            _btnRedetect = new IosButton();
            _btnRedetect.Text = "重新检测";
            _btnRedetect.ButtonStyle = IosButtonStyle.Tinted;
            _btnRedetect.Padding = new Padding(10, 4, 10, 4);
            _btnRedetect.Margin = new Padding(0);
            _btnRedetect.Click += OnRedetectClick;

            _clientDirButtons.Controls.Add(_btnChooseExe);
            _clientDirButtons.Controls.Add(_btnSwitchCandidate);
            _clientDirButtons.Controls.Add(_btnRedetect);
            _clientDirRow.Controls.Add(_lblClientTarget, 0, 0);
            _clientDirRow.Controls.Add(_clientDirButtons, 1, 0);

            _clientBadgeFlow = new FlowLayoutPanel();
            _clientBadgeFlow.AutoSize = true;
            _clientBadgeFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientBadgeFlow.Anchor = AnchorStyles.Left;
            _clientBadgeFlow.BackColor = IosTheme.CardBg;
            _clientBadgeFlow.Margin = new Padding(0, 0, 0, 4);

            _badgeRunState = new IosPillBadge();
            _badgeRunState.Text = "桌面端: 检测中...";
            _badgeRunState.Font = _fontBadge;
            _badgeRunState.PillBackColor = IosTheme.SecondaryFill;
            _badgeRunState.PillForeColor = IosTheme.TextSecondary;
            _badgeRunState.Margin = new Padding(0, 0, 6, 0);

            _badgeCliState = new IosPillBadge();
            _badgeCliState.Text = "CLI: 检测中...";
            _badgeCliState.Font = _fontBadge;
            _badgeCliState.PillBackColor = IosTheme.SecondaryFill;
            _badgeCliState.PillForeColor = IosTheme.TextSecondary;
            _badgeCliState.Margin = new Padding(0, 0, 6, 0);

            _badgeShortcut = new IosPillBadge();
            _badgeShortcut.Text = "桌面快捷方式: 检测中...";
            _badgeShortcut.Font = _fontBadge;
            _badgeShortcut.PillBackColor = IosTheme.SecondaryFill;
            _badgeShortcut.PillForeColor = IosTheme.TextSecondary;
            _badgeShortcut.Margin = new Padding(0);

            _clientBadgeFlow.Controls.Add(_badgeRunState);
            _clientBadgeFlow.Controls.Add(_badgeCliState);
            _clientBadgeFlow.Controls.Add(_badgeShortcut);

            _lblClientDetail = new IosDotStatusLabel();
            _lblClientDetail.Text = "正在读取客户端与 CLI 状态...";
            _lblClientDetail.Dock = DockStyle.Fill;
            _lblClientDetail.Height = 22;
            _lblClientDetail.Font = _fontHint;
            _lblClientDetail.ForeColor = IosTheme.TextSecondary;
            _lblClientDetail.DotColor = IosTheme.TextTertiary;
            _lblClientDetail.Margin = new Padding(0, 0, 0, 6);

            _clientActions = new FlowLayoutPanel();
            _clientActions.AutoSize = true;
            _clientActions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientActions.Anchor = AnchorStyles.Left;
            _clientActions.BackColor = IosTheme.CardBg;
            _clientActions.Margin = new Padding(0, 0, 0, 7);

            _btnLaunchRestart = new IosButton();
            _btnLaunchRestart.Text = "以代理启动";
            _btnLaunchRestart.ButtonStyle = IosButtonStyle.Primary;
            _btnLaunchRestart.Padding = new Padding(12, 4, 12, 4);
            _btnLaunchRestart.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnLaunchRestart, "通过 --proxy-server 与环境变量无侵入拉起桌面端；如已在运行则先正常关闭窗口（不强杀）");
            _btnLaunchRestart.Click += OnLaunchRestartClick;

            _btnShortcut = new IosButton();
            _btnShortcut.Text = "创建/更新桌面快捷方式";
            _btnShortcut.ButtonStyle = IosButtonStyle.Secondary;
            _btnShortcut.Padding = new Padding(12, 4, 12, 4);
            _btnShortcut.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnShortcut, "在桌面生成带代理启动快捷方式（不影响原官方快捷方式）");
            _btnShortcut.Click += OnCreateShortcutClick;

            _btnSyncCli = new IosButton();
            _btnSyncCli.Text = "同步 CLI 代理";
            _btnSyncCli.ButtonStyle = IosButtonStyle.Tinted;
            _btnSyncCli.Padding = new Padding(12, 4, 12, 4);
            _btnSyncCli.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnSyncCli, _ctx.Kind == AppProxyKind.Codex
                ? "在 codex.cmd / codex.ps1 中幂等注入代理环境变量块（仅当前命令生效，不污染终端）"
                : "无损写入 ~/.claude/settings.json 的 env 字段，保留原有 modelPicker 与 Base URL");
            _btnSyncCli.Click += OnSyncCliClick;

            _btnClearCli = new IosButton();
            _btnClearCli.Text = "清除 CLI 代理";
            _btnClearCli.ButtonStyle = IosButtonStyle.Secondary;
            _btnClearCli.Padding = new Padding(10, 4, 10, 4);
            _btnClearCli.Margin = new Padding(0, 0, 6, 0);
            _btnClearCli.Click += OnClearCliClick;

            _btnOpenCli = new IosButton();
            _btnOpenCli.Text = _ctx.Kind == AppProxyKind.Codex ? "打开 CLI 目录" : "打开 CLI 配置";
            _btnOpenCli.ButtonStyle = IosButtonStyle.Ghost;
            _btnOpenCli.Padding = new Padding(10, 4, 10, 4);
            _btnOpenCli.Margin = new Padding(0, 0, 6, 0);
            _btnOpenCli.Click += OnOpenCliClick;

            _btnOpenLog = new IosButton();
            _btnOpenLog.Text = "打开日志";
            _btnOpenLog.ButtonStyle = IosButtonStyle.Ghost;
            _btnOpenLog.Padding = new Padding(10, 4, 10, 4);
            _btnOpenLog.Margin = new Padding(0);
            _btnOpenLog.Click += OnOpenLogClick;

            _clientActions.Controls.Add(_btnLaunchRestart);
            _clientActions.Controls.Add(_btnShortcut);
            _clientActions.Controls.Add(_btnSyncCli);
            _clientActions.Controls.Add(_btnClearCli);
            _clientActions.Controls.Add(_btnOpenCli);
            _clientActions.Controls.Add(_btnOpenLog);

            _chkGuardEnabled = new IosToggleSwitch();
            _chkGuardEnabled.Text = "后台守护提醒 (检测到未带代理启动时提示一键重启，并自动维护 CLI 代理)";
            _chkGuardEnabled.Compact = true;
            _chkGuardEnabled.Checked = _loadedConfig.GuardEnabled;
            _chkGuardEnabled.Anchor = AnchorStyles.Left;
            _chkGuardEnabled.Margin = new Padding(0, 0, 0, 4);
            _chkGuardEnabled.CheckedChanged += OnOptionToggleChanged;

            _chkSyncCliEnabled = new IosToggleSwitch();
            _chkSyncCliEnabled.Text = _ctx.Kind == AppProxyKind.Codex
                ? "保存时同步到 Codex CLI (codex.cmd / codex.ps1)"
                : "保存时同步到 Claude Code CLI (~/.claude/settings.json)";
            _chkSyncCliEnabled.Compact = true;
            _chkSyncCliEnabled.Checked = _loadedConfig.SyncCliEnabled;
            _chkSyncCliEnabled.Anchor = AnchorStyles.Left;
            _chkSyncCliEnabled.Margin = new Padding(0);
            _chkSyncCliEnabled.CheckedChanged += OnOptionToggleChanged;

            _clientCard.Controls.Add(_lblClientHeader, 0, 0);
            _clientCard.Controls.Add(_clientDirRow, 0, 1);
            _clientCard.Controls.Add(_clientBadgeFlow, 0, 2);
            _clientCard.Controls.Add(_lblClientDetail, 0, 3);
            _clientCard.Controls.Add(_clientActions, 0, 4);
            _clientCard.Controls.Add(_chkGuardEnabled, 0, 5);
            _clientCard.Controls.Add(_chkSyncCliEnabled, 0, 6);
            _cards.Controls.Add(_clientCard, 0, 2);

            // ================= Card 2: proxy connection =================
            _proxyCard = new IosCardLayoutPanel();
            _proxyCard.Dock = DockStyle.Fill;
            _proxyCard.AutoSize = true;
            _proxyCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _proxyCard.ColumnCount = 1;
            _proxyCard.RowCount = 7;
            _proxyCard.DividerAfterRows = new int[] { 0 };
            _proxyCard.Padding = new Padding(14, 8, 14, 10);
            _proxyCard.Margin = new Padding(0, 0, 0, 7);
            _proxyCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 7; i++)
            {
                _proxyCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            _lblProxyHeader = new Label();
            _lblProxyHeader.Text = "代理连接";
            _lblProxyHeader.AutoSize = true;
            _lblProxyHeader.Font = _fontTitle;
            _lblProxyHeader.ForeColor = IosTheme.TextPrimary;
            _lblProxyHeader.BackColor = IosTheme.CardBg;
            _lblProxyHeader.Anchor = AnchorStyles.Left;
            _lblProxyHeader.Margin = new Padding(0, 0, 0, 7);

            _proxyMainFlow = new FlowLayoutPanel();
            _proxyMainFlow.AutoSize = true;
            _proxyMainFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _proxyMainFlow.Anchor = AnchorStyles.Left;
            _proxyMainFlow.BackColor = IosTheme.CardBg;
            _proxyMainFlow.Margin = new Padding(0, 0, 0, 6);

            _lblTypeCaption = new Label();
            _lblTypeCaption.Text = "协议";
            _lblTypeCaption.AutoSize = true;
            _lblTypeCaption.Font = _fontHint;
            _lblTypeCaption.ForeColor = IosTheme.TextSecondary;
            _lblTypeCaption.BackColor = IosTheme.CardBg;
            _lblTypeCaption.Margin = new Padding(0, 7, 6, 0);

            _segType = new IosSegmentedControl();
            _segType.Segments = new string[] { "SOCKS5", "HTTP" };
            _segType.Width = 130;
            _segType.Height = 28;
            _segType.Margin = new Padding(0, 2, 16, 0);
            _segType.SelectedIndexChanged += OnTypeSegmentChanged;

            _lblHostCaption = new Label();
            _lblHostCaption.Text = "地址";
            _lblHostCaption.AutoSize = true;
            _lblHostCaption.Font = _fontHint;
            _lblHostCaption.ForeColor = IosTheme.TextSecondary;
            _lblHostCaption.BackColor = IosTheme.CardBg;
            _lblHostCaption.Margin = new Padding(0, 7, 6, 0);

            _txtHost = new IosTextBox();
            _txtHost.Size = new Size(150, 29);
            _txtHost.PlaceholderText = "127.0.0.1";
            _txtHost.Margin = new Padding(0, 2, 16, 0);
            _txtHost.TextChanged += OnProxyFormChanged;

            _lblPortCaption = new Label();
            _lblPortCaption.Text = "端口";
            _lblPortCaption.AutoSize = true;
            _lblPortCaption.Font = _fontHint;
            _lblPortCaption.ForeColor = IosTheme.TextSecondary;
            _lblPortCaption.BackColor = IosTheme.CardBg;
            _lblPortCaption.Margin = new Padding(0, 7, 6, 0);

            _txtPort = new IosTextBox();
            _txtPort.Size = new Size(90, 29);
            _txtPort.PlaceholderText = "7897";
            _txtPort.Margin = new Padding(0, 2, 0, 0);
            _txtPort.TextChanged += OnProxyFormChanged;

            _proxyMainFlow.Controls.Add(_lblTypeCaption);
            _proxyMainFlow.Controls.Add(_segType);
            _proxyMainFlow.Controls.Add(_lblHostCaption);
            _proxyMainFlow.Controls.Add(_txtHost);
            _proxyMainFlow.Controls.Add(_lblPortCaption);
            _proxyMainFlow.Controls.Add(_txtPort);

            _presetFlow = new FlowLayoutPanel();
            _presetFlow.AutoSize = true;
            _presetFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _presetFlow.Anchor = AnchorStyles.Left;
            _presetFlow.BackColor = IosTheme.CardBg;
            _presetFlow.Margin = new Padding(0, 0, 0, 6);

            AddPresetButton("7890 Clash", 7890, "socks5");
            AddPresetButton("7897 Clash Verge", 7897, "socks5");
            AddPresetButton("10808 v2rayN", 10808, "socks5");
            AddPresetButton("1080 SOCKS", 1080, "socks5");

            _bypassRow = new TableLayoutPanel();
            _bypassRow.ColumnCount = 2;
            _bypassRow.RowCount = 1;
            _bypassRow.AutoSize = true;
            _bypassRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _bypassRow.Dock = DockStyle.Fill;
            _bypassRow.BackColor = IosTheme.CardBg;
            _bypassRow.Margin = new Padding(0, 0, 0, 4);
            _bypassRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _bypassRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _bypassRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblBypassCaption = new Label();
            _lblBypassCaption.Text = "直连绕过 (NO_PROXY)";
            _lblBypassCaption.AutoSize = true;
            _lblBypassCaption.Font = _fontHint;
            _lblBypassCaption.ForeColor = IosTheme.TextSecondary;
            _lblBypassCaption.BackColor = IosTheme.CardBg;
            _lblBypassCaption.Anchor = AnchorStyles.Left;
            _lblBypassCaption.Margin = new Padding(0, 7, 8, 0);

            _txtBypass = new IosTextBox();
            _txtBypass.Dock = DockStyle.Fill;
            _txtBypass.Height = 29;
            _txtBypass.PlaceholderText = ExternalAppProxyConfig.DefaultBypassList;
            _txtBypass.Margin = new Padding(0, 2, 0, 0);

            _bypassRow.Controls.Add(_lblBypassCaption, 0, 0);
            _bypassRow.Controls.Add(_txtBypass, 1, 0);

            _lblPortNote = new Label();
            _lblPortNote.Text = "端口填 0 表示禁用代理。保存时会更新启动脚本并同步 CLI；127.0.0.1 / localhost / ::1 会自动保留在绕过列表中以保护本地中转与 MCP。";
            _lblPortNote.AutoSize = true;
            _lblPortNote.Font = _fontHint;
            _lblPortNote.ForeColor = IosTheme.TextTertiary;
            _lblPortNote.BackColor = IosTheme.CardBg;
            _lblPortNote.Margin = new Padding(0, 0, 0, 6);

            _authFlow = new FlowLayoutPanel();
            _authFlow.AutoSize = true;
            _authFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _authFlow.Anchor = AnchorStyles.Left;
            _authFlow.BackColor = IosTheme.CardBg;
            _authFlow.Margin = new Padding(0, 0, 0, 6);

            _lblUserCaption = new Label();
            _lblUserCaption.Text = "账号 (可选)";
            _lblUserCaption.AutoSize = true;
            _lblUserCaption.Font = _fontHint;
            _lblUserCaption.ForeColor = IosTheme.TextSecondary;
            _lblUserCaption.BackColor = IosTheme.CardBg;
            _lblUserCaption.Margin = new Padding(0, 7, 6, 0);

            _txtUser = new IosTextBox();
            _txtUser.Size = new Size(150, 29);
            _txtUser.PlaceholderText = "用户名";
            _txtUser.Margin = new Padding(0, 2, 16, 0);

            _lblPassCaption = new Label();
            _lblPassCaption.Text = "密码 (可选)";
            _lblPassCaption.AutoSize = true;
            _lblPassCaption.Font = _fontHint;
            _lblPassCaption.ForeColor = IosTheme.TextSecondary;
            _lblPassCaption.BackColor = IosTheme.CardBg;
            _lblPassCaption.Margin = new Padding(0, 7, 6, 0);

            _txtPass = new IosTextBox();
            _txtPass.Size = new Size(150, 29);
            _txtPass.PlaceholderText = "密码";
            _txtPass.UseSystemPasswordChar = true;
            _txtPass.Margin = new Padding(0, 2, 6, 0);

            _btnShowPass = new IosButton();
            _btnShowPass.Text = "显示";
            _btnShowPass.ButtonStyle = IosButtonStyle.Ghost;
            _btnShowPass.Padding = new Padding(8, 4, 8, 4);
            _btnShowPass.Margin = new Padding(0, 2, 0, 0);
            _btnShowPass.Click += OnShowPasswordClick;

            _authFlow.Controls.Add(_lblUserCaption);
            _authFlow.Controls.Add(_txtUser);
            _authFlow.Controls.Add(_lblPassCaption);
            _authFlow.Controls.Add(_txtPass);
            _authFlow.Controls.Add(_btnShowPass);

            _proxyActionFlow = new FlowLayoutPanel();
            _proxyActionFlow.AutoSize = true;
            _proxyActionFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _proxyActionFlow.Anchor = AnchorStyles.Left;
            _proxyActionFlow.BackColor = IosTheme.CardBg;
            _proxyActionFlow.Margin = new Padding(0);

            _btnTest = new IosButton();
            _btnTest.Text = "测试连接";
            _btnTest.ButtonStyle = IosButtonStyle.Tinted;
            _btnTest.Padding = new Padding(12, 4, 12, 4);
            _btnTest.Margin = new Padding(0, 0, 8, 0);
            _toolTip.SetToolTip(_btnTest, "通过该代理访问 www.gstatic.com:443 验证连通性");
            _btnTest.Click += OnTestClick;

            _lblTestResult = new Label();
            _lblTestResult.Text = string.Empty;
            _lblTestResult.AutoSize = true;
            _lblTestResult.Font = _fontHint;
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
            _lblTestResult.BackColor = IosTheme.CardBg;
            _lblTestResult.Margin = new Padding(0, 8, 16, 0);

            _btnSaveProxy = new IosButton();
            _btnSaveProxy.Text = "保存并应用";
            _btnSaveProxy.ButtonStyle = IosButtonStyle.Primary;
            _btnSaveProxy.Font = _fontBold;
            _btnSaveProxy.Padding = new Padding(14, 4, 14, 4);
            _btnSaveProxy.Margin = new Padding(0, 0, 6, 0);
            _btnSaveProxy.Click += OnSaveProxyClick;

            _btnRevert = new IosButton();
            _btnRevert.Text = "还原";
            _btnRevert.ButtonStyle = IosButtonStyle.Secondary;
            _btnRevert.Padding = new Padding(12, 4, 12, 4);
            _btnRevert.Margin = new Padding(0);
            _btnRevert.Click += OnRevertClick;

            _proxyActionFlow.Controls.Add(_btnTest);
            _proxyActionFlow.Controls.Add(_lblTestResult);
            _proxyActionFlow.Controls.Add(_btnSaveProxy);
            _proxyActionFlow.Controls.Add(_btnRevert);

            _proxyCard.Controls.Add(_lblProxyHeader, 0, 0);
            _proxyCard.Controls.Add(_proxyMainFlow, 0, 1);
            _proxyCard.Controls.Add(_presetFlow, 0, 2);
            _proxyCard.Controls.Add(_bypassRow, 0, 3);
            _proxyCard.Controls.Add(_lblPortNote, 0, 4);
            _proxyCard.Controls.Add(_authFlow, 0, 5);
            _proxyCard.Controls.Add(_proxyActionFlow, 0, 6);
            _cards.Controls.Add(_proxyCard, 0, 3);

            // ================= Card 3: local proxy scan =================
            _scanCard = new IosCardLayoutPanel();
            _scanCard.Dock = DockStyle.Fill;
            _scanCard.AutoSize = true;
            _scanCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _scanCard.ColumnCount = 1;
            _scanCard.RowCount = 3;
            _scanCard.DividerAfterRows = new int[] { 0 };
            _scanCard.Padding = new Padding(14, 8, 14, 10);
            _scanCard.Margin = new Padding(0);
            _scanCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 3; i++)
            {
                _scanCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            _lblScanHeader = new Label();
            _lblScanHeader.Text = "本机代理扫描";
            _lblScanHeader.AutoSize = true;
            _lblScanHeader.Font = _fontTitle;
            _lblScanHeader.ForeColor = IosTheme.TextPrimary;
            _lblScanHeader.BackColor = IosTheme.CardBg;
            _lblScanHeader.Anchor = AnchorStyles.Left;
            _lblScanHeader.Margin = new Padding(0, 0, 0, 7);

            _scanTopFlow = new FlowLayoutPanel();
            _scanTopFlow.AutoSize = true;
            _scanTopFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _scanTopFlow.Anchor = AnchorStyles.Left;
            _scanTopFlow.BackColor = IosTheme.CardBg;
            _scanTopFlow.Margin = new Padding(0, 0, 0, 6);

            _btnScan = new IosButton();
            _btnScan.Text = "扫描本机代理";
            _btnScan.ButtonStyle = IosButtonStyle.Tinted;
            _btnScan.Padding = new Padding(12, 4, 12, 4);
            _btnScan.Margin = new Padding(0, 0, 10, 0);
            _btnScan.Click += OnScanClick;

            _lblScanStatus = new Label();
            _lblScanStatus.Text = "点击扫描以发现本机可用的本地代理。";
            _lblScanStatus.AutoSize = true;
            _lblScanStatus.Font = _fontHint;
            _lblScanStatus.ForeColor = IosTheme.TextSecondary;
            _lblScanStatus.BackColor = IosTheme.CardBg;
            _lblScanStatus.Margin = new Padding(0, 8, 0, 0);

            _scanTopFlow.Controls.Add(_btnScan);
            _scanTopFlow.Controls.Add(_lblScanStatus);

            _scanFlow = new FlowLayoutPanel();
            _scanFlow.AutoSize = true;
            _scanFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _scanFlow.Anchor = AnchorStyles.Left;
            _scanFlow.BackColor = IosTheme.CardBg;
            _scanFlow.Margin = new Padding(0);

            _scanCard.Controls.Add(_lblScanHeader, 0, 0);
            _scanCard.Controls.Add(_scanTopFlow, 0, 1);
            _scanCard.Controls.Add(_scanFlow, 0, 2);
            _cards.Controls.Add(_scanCard, 0, 4);

            _scroll.Controls.Add(_cards);
            Controls.Add(_scroll, 0, 0);

            _statusTimer = new System.Windows.Forms.Timer();
            _statusTimer.Interval = StatusRefreshMs;
            _statusTimer.Tick += OnStatusTimerTick;

            LoadProxyForm(_loadedConfig);
            IosTheme.ThemeChanged += OnThemeChanged;
            VisibleChanged += OnVisibleChanged;
            ApplyFeatureEnabledState();
            ApplyTheme();
        }

        public bool HasUnsavedChanges
        {
            get
            {
                if (_loadedConfig == null || !_loadedConfig.Enabled)
                {
                    return false;
                }
                string host;
                int port;
                string type;
                string err;
                if (!TryReadForm(out host, out port, out type, out err))
                {
                    return true;
                }
                if (!string.Equals(host, _loadedConfig.ProxyHost, StringComparison.Ordinal)) return true;
                if (port != _loadedConfig.ProxyPort) return true;
                if (!string.Equals(type, AntigravityConfigStore.NormalizeProxyType(_loadedConfig.ProxyType), StringComparison.Ordinal)) return true;
                if (!string.Equals(_txtUser.Text, _loadedConfig.ProxyUsername, StringComparison.Ordinal)) return true;
                if (!string.Equals(_txtPass.Text, _loadedConfig.ProxyPassword, StringComparison.Ordinal)) return true;
                string bypass = string.IsNullOrWhiteSpace(_txtBypass.Text)
                    ? ExternalAppProxyConfig.DefaultBypassList
                    : _txtBypass.Text.Trim();
                if (!string.Equals(bypass, _loadedConfig.BypassList, StringComparison.Ordinal)) return true;
                return false;
            }
        }

        public void ActivatePanel()
        {
            if (IsDisposed || _loadedConfig == null || !_loadedConfig.Enabled)
            {
                return;
            }
            if (Visible && !_statusTimer.Enabled)
            {
                _statusTimer.Start();
            }
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!IsDisposed && Visible && _loadedConfig != null && _loadedConfig.Enabled)
                    {
                        RefreshStatusAsync();
                    }
                });
            }
            catch
            {
            }
        }

        private ExternalAppProxyConfig ReadCurrentAppConfig()
        {
            NodeGuardConfig host = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            if (host == null && !string.IsNullOrEmpty(_ctx.ConfigPath))
            {
                host = NodeGuardConfigStore.LoadOrDefault(_ctx.ConfigPath);
            }
            if (host == null)
            {
                return new ExternalAppProxyConfig();
            }
            ExternalAppProxyConfig c = _ctx.Kind == AppProxyKind.Codex ? host.CodexProxy : host.ClaudeProxy;
            return (c != null ? c : new ExternalAppProxyConfig()).CloneNormalized();
        }

        private bool SaveHostConfig(ExternalAppProxyConfig updated, out string error)
        {
            error = null;
            try
            {
                NodeGuardConfig host = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
                NodeGuardConfig next = (host != null ? host : NodeGuardConfigStore.LoadOrDefault(_ctx.ConfigPath)).CloneNormalized();
                if (_ctx.Kind == AppProxyKind.Codex)
                {
                    next.CodexProxy = updated.CloneNormalized();
                }
                else
                {
                    next.ClaudeProxy = updated.CloneNormalized();
                }
                if (!string.IsNullOrEmpty(_ctx.ConfigPath))
                {
                    NodeGuardConfigStore.Save(_ctx.ConfigPath, next);
                }
                _loadedConfig = updated.CloneNormalized();
                if (_ctx.OnConfigApplied != null)
                {
                    _ctx.OnConfigApplied(next);
                }
                if (_ctx.OnProxyPortChanged != null)
                {
                    _ctx.OnProxyPortChanged(_loadedConfig.EffectiveWfpPort);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private void AddPresetButton(string label, int port, string type)
        {
            IosButton btn = new IosButton();
            btn.Text = label;
            btn.ButtonStyle = IosButtonStyle.Secondary;
            btn.Padding = new Padding(9, 3, 9, 3);
            btn.Margin = new Padding(0, 0, 6, 0);
            btn.Click += delegate(object sender, EventArgs e)
            {
                _suppressEvents = true;
                try
                {
                    _txtHost.Text = "127.0.0.1";
                    _txtPort.Text = port.ToString(CultureInfo.InvariantCulture);
                    _segType.SelectedIndex = type == "http" ? 1 : 0;
                }
                finally
                {
                    _suppressEvents = false;
                }
                UpdatePortHint();
            };
            _presetFlow.Controls.Add(btn);
        }

        // ------------------------------------------------------------------ feature switch
        private bool OnConfirmToggleFeature(bool nextChecked)
        {
            if (nextChecked)
            {
                return true;
            }
            DialogResult ans = MessageBox.Show(
                FindForm(),
                "确定要关闭 " + _displayName + " Proxy 吗？\n\n" +
                "关闭后将停止后台提醒、状态自动刷新与本页操作，\n" +
                "但不会删除已创建的桌面快捷方式或已写入的 CLI 配置。",
                "关闭 " + _displayName + " Proxy",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            return ans == DialogResult.Yes;
        }

        private void OnFeatureToggle(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
            next.Enabled = _chkFeatureEnabled.Checked;
            string err;
            if (!SaveHostConfig(next, out err))
            {
                _suppressEvents = true;
                try { _chkFeatureEnabled.Checked = _loadedConfig.Enabled; }
                finally { _suppressEvents = false; }
                MessageBox.Show(FindForm(), "保存开关失败: " + err, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (!next.Enabled)
            {
                LoadProxyForm(next);
            }
            ApplyFeatureEnabledState();
            if (next.Enabled)
            {
                RefreshStatusAsync();
            }
        }

        private void ApplyFeatureEnabledState()
        {
            bool on = _loadedConfig != null && _loadedConfig.Enabled;
            _disabledBanner.Visible = !on;
            _disabledBanner.Margin = on ? Padding.Empty : new Padding(0, 0, 0, 7);
            _clientCard.Enabled = on;
            _proxyCard.Enabled = on;
            _scanCard.Enabled = on;
            if (!on)
            {
                _statusTimer.Stop();
            }
            else if (Visible && !_statusTimer.Enabled)
            {
                _statusTimer.Start();
            }
            UpdateFeatureBadge();
        }

        private void UpdateFeatureBadge()
        {
            bool on = _loadedConfig != null && _loadedConfig.Enabled;
            _badgeFeatureState.Text = on ? "已启用" : "已关闭";
            _badgeFeatureState.PillBackColor = on ? IosTheme.GreenSoft : IosTheme.OrangeSoft;
            _badgeFeatureState.PillForeColor = on ? IosTheme.GreenText : IosTheme.OrangeText;
        }

        // ------------------------------------------------------------------ status refresh
        private void RefreshStatusAsync()
        {
            if (IsDisposed || _loadedConfig == null || !_loadedConfig.Enabled)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _busyStatus, 1, 0) != 0)
            {
                return;
            }
            ExternalAppProxyConfig cfg = _loadedConfig.CloneNormalized();
            NodeGuardConfig host = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                AppProxyStatus st = null;
                try
                {
                    st = _manager.GetStatus(_ctx.Kind, cfg, host);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn(_logTag, "刷新状态失败: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _busyStatus, 0);
                }
                Post(delegate
                {
                    if (!IsDisposed && st != null)
                    {
                        ApplyStatus(st);
                    }
                });
            });
        }

        private void ApplyStatus(AppProxyStatus st)
        {
            _lastStatus = st;
            if (st.DesktopFound)
            {
                string kindTag = st.DesktopIsMsix ? "[MSIX] " : "[桌面版] ";
                _lblClientTarget.Text = "启动目标: " + kindTag + st.DesktopTargetPath;
                _toolTip.SetToolTip(_lblClientTarget, st.DesktopTargetPath);
            }
            else
            {
                _lblClientTarget.Text = "启动目标: 未检测到 " + _displayName + " 桌面端";
                _toolTip.SetToolTip(_lblClientTarget, "请点击「选择程序...」手动指定");
            }

            _btnSwitchCandidate.Visible = st.DetectedDesktopCandidates != null && st.DetectedDesktopCandidates.Count > 1;
            _btnLaunchRestart.Text = st.RunningMainPid > 0 ? "以代理重启" : "以代理启动";

            ReapplyStatusColors();
        }

        private void ReapplyStatusColors()
        {
            AppProxyStatus st = _lastStatus;
            if (st == null)
            {
                return;
            }

            // Run state badge
            if (!st.DesktopFound)
            {
                SetBadge(_badgeRunState, "未检测到客户端", IosTheme.RedSoft, IosTheme.RedText);
            }
            else if (st.RunState == AppProxyRunState.Proxied)
            {
                SetBadge(_badgeRunState, "已带代理运行", IosTheme.GreenSoft, IosTheme.GreenText);
            }
            else if (st.RunState == AppProxyRunState.Direct)
            {
                SetBadge(_badgeRunState, _loadedConfig.ProxyPort > 0 ? "未带代理运行" : "直连运行中", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (st.RunState == AppProxyRunState.ProxyMismatch)
            {
                SetBadge(_badgeRunState, "代理已变更·待重启", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (st.RunState == AppProxyRunState.RunningUnknown)
            {
                SetBadge(_badgeRunState, "运行中 (权限受限)", IosTheme.SecondaryFill, IosTheme.TextSecondary);
            }
            else
            {
                SetBadge(_badgeRunState, "未运行", IosTheme.SecondaryFill, IosTheme.TextSecondary);
            }

            // CLI badge
            if (!st.CliFound)
            {
                SetBadge(_badgeCliState, "CLI: 未检测到", IosTheme.SecondaryFill, IosTheme.TextSecondary);
            }
            else if (!_loadedConfig.SyncCliEnabled || _loadedConfig.ProxyPort <= 0)
            {
                string label = string.IsNullOrEmpty(st.CliActiveProxy) ? "CLI: 未启用同步" : "CLI: 含旧代理";
                SetBadge(_badgeCliState, label, string.IsNullOrEmpty(st.CliActiveProxy) ? IosTheme.SecondaryFill : IosTheme.OrangeSoft,
                    string.IsNullOrEmpty(st.CliActiveProxy) ? IosTheme.TextSecondary : IosTheme.OrangeText);
            }
            else if (st.CliSynced)
            {
                SetBadge(_badgeCliState, "CLI: 已同步", IosTheme.GreenSoft, IosTheme.GreenText);
            }
            else
            {
                SetBadge(_badgeCliState, "CLI: 待同步", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }

            // Shortcut badge
            if (st.DesktopShortcutExists)
            {
                SetBadge(_badgeShortcut, "桌面快捷方式: 已创建", IosTheme.GreenSoft, IosTheme.GreenText);
            }
            else
            {
                SetBadge(_badgeShortcut, "桌面快捷方式: 未创建", IosTheme.SecondaryFill, IosTheme.TextSecondary);
            }

            // Detail text
            List<string> parts = new List<string>();
            if (st.RunningMainPid > 0)
            {
                parts.Add("PID " + st.RunningMainPid.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(st.ActiveCommandProxy))
                {
                    parts.Add("当前代理 " + st.ActiveCommandProxy);
                }
            }
            if (!string.IsNullOrEmpty(st.CliStatusMessage))
            {
                parts.Add("CLI: " + st.CliStatusMessage);
            }
            if (parts.Count == 0)
            {
                parts.Add(_loadedConfig.ProxyPort > 0
                    ? ("已配置代理 " + _loadedConfig.BuildChromiumProxyServer() + "，点击「以代理启动」生效")
                    : "代理端口为 0（未启用代理）");
            }
            _lblClientDetail.Text = string.Join(" · ", parts.ToArray());

            if (st.RunState == AppProxyRunState.Proxied)
            {
                _detailTone = DetailTone.Success;
            }
            else if (st.RunState == AppProxyRunState.Direct && _loadedConfig.ProxyPort > 0)
            {
                _detailTone = DetailTone.Warning;
            }
            else if (st.RunState == AppProxyRunState.ProxyMismatch)
            {
                _detailTone = DetailTone.Warning;
            }
            else if (!st.DesktopFound)
            {
                _detailTone = DetailTone.Danger;
            }
            else
            {
                _detailTone = DetailTone.Muted;
            }
            ApplyDetailTone();
        }

        private void ApplyDetailTone()
        {
            switch (_detailTone)
            {
                case DetailTone.Success:
                    _lblClientDetail.ForeColor = IosTheme.GreenText;
                    _lblClientDetail.DotColor = IosTheme.Green;
                    break;
                case DetailTone.Warning:
                    _lblClientDetail.ForeColor = IosTheme.OrangeText;
                    _lblClientDetail.DotColor = IosTheme.Orange;
                    break;
                case DetailTone.Danger:
                    _lblClientDetail.ForeColor = IosTheme.RedText;
                    _lblClientDetail.DotColor = IosTheme.Red;
                    break;
                default:
                    _lblClientDetail.ForeColor = IosTheme.TextSecondary;
                    _lblClientDetail.DotColor = IosTheme.TextTertiary;
                    break;
            }
        }

        private static void SetBadge(IosPillBadge badge, string text, Color back, Color fore)
        {
            badge.Text = text;
            badge.PillBackColor = back;
            badge.PillForeColor = fore;
        }

        // ------------------------------------------------------------------ Card 1 actions
        private void OnChooseExeClick(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择 " + _displayName + " 桌面端可执行程序";
                dlg.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                if (!string.IsNullOrEmpty(_loadedConfig.ClientTarget))
                {
                    try { dlg.InitialDirectory = Path.GetDirectoryName(_loadedConfig.ClientTarget); } catch { }
                }
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK)
                {
                    return;
                }
                ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
                next.ClientTarget = dlg.FileName;
                string err;
                if (!SaveHostConfig(next, out err))
                {
                    MessageBox.Show(FindForm(), "保存程序路径失败: " + err, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                AppLogger.Info(_logTag, "已手动指定桌面端程序: " + next.ClientTarget);
                RefreshStatusAsync();
            }
        }

        private void OnSwitchCandidateClick(object sender, EventArgs e)
        {
            if (_lastStatus == null || _lastStatus.DetectedDesktopCandidates == null || _lastStatus.DetectedDesktopCandidates.Count == 0)
            {
                return;
            }
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new IosMenuRenderer();
            menu.Font = _fontHint;
            for (int i = 0; i < _lastStatus.DetectedDesktopCandidates.Count; i++)
            {
                string cand = _lastStatus.DetectedDesktopCandidates[i];
                string tag = AppProxyManager.IsMsixAliasPath(cand) ? "[MSIX] " : "[桌面版] ";
                ToolStripMenuItem item = new ToolStripMenuItem(tag + cand);
                item.Checked = string.Equals(cand, _lastStatus.DesktopTargetPath, StringComparison.OrdinalIgnoreCase);
                string captured = cand;
                item.Click += delegate
                {
                    ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
                    next.ClientTarget = captured;
                    string err;
                    if (!SaveHostConfig(next, out err))
                    {
                        MessageBox.Show(FindForm(), "切换版本失败: " + err, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }
                    RefreshStatusAsync();
                };
                menu.Items.Add(item);
            }
            menu.Show(_btnSwitchCandidate, new Point(0, _btnSwitchCandidate.Height));
        }

        private void OnRedetectClick(object sender, EventArgs e)
        {
            ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
            next.ClientTarget = string.Empty;
            string err;
            SaveHostConfig(next, out err);
            RefreshStatusAsync();
        }

        private void OnLaunchRestartClick(object sender, EventArgs e)
        {
            if (Interlocked.CompareExchange(ref _busyRestart, 1, 0) != 0)
            {
                return;
            }
            ExternalAppProxyConfig cfg = _loadedConfig.CloneNormalized();
            if (cfg.ProxyPort <= 0)
            {
                DialogResult ans = MessageBox.Show(
                    FindForm(),
                    "当前代理端口为 0（未启用代理），是否以直连方式启动/重启 " + _displayName + "？",
                    "确认启动",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);
                if (ans != DialogResult.Yes)
                {
                    Interlocked.Exchange(ref _busyRestart, 0);
                    return;
                }
            }
            NodeGuardConfig host = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            _btnLaunchRestart.Enabled = false;
            _btnLaunchRestart.Text = "正在启动...";
            _manager.LaunchOrRestartWithProxyAsync(_ctx.Kind, cfg, host, delegate(bool ok, string err)
            {
                Interlocked.Exchange(ref _busyRestart, 0);
                Post(delegate
                {
                    _btnLaunchRestart.Enabled = true;
                    if (ok)
                    {
                        _lblTestResult.Text = "已通过代理启动 " + _displayName;
                        _lblTestResult.ForeColor = IosTheme.GreenText;
                        AppLogger.Info(_logTag, "已通过代理启动/重启桌面端: " + cfg.BuildChromiumProxyServer());
                    }
                    else
                    {
                        _lblTestResult.Text = "启动失败: " + (err != null ? err : "未知错误");
                        _lblTestResult.ForeColor = IosTheme.RedText;
                        MessageBox.Show(FindForm(), err != null ? err : "启动失败", "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    RefreshStatusAsync();
                });
            });
        }

        private void OnCreateShortcutClick(object sender, EventArgs e)
        {
            NodeGuardConfig host = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            AppProxyStatus st = _manager.GetStatus(_ctx.Kind, _loadedConfig, host);
            string err;
            if (!_manager.CreateDesktopShortcut(_ctx.Kind, _loadedConfig, st, out err))
            {
                MessageBox.Show(FindForm(), "创建桌面快捷方式失败: " + err, "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            AppLogger.Info(_logTag, "已创建/更新桌面快捷方式: " + AppProxyPaths.GetDesktopShortcutPath(_ctx.Kind));
            _lblTestResult.Text = "已创建桌面快捷方式";
            _lblTestResult.ForeColor = IosTheme.GreenText;
            RefreshStatusAsync();
        }

        private void OnSyncCliClick(object sender, EventArgs e)
        {
            ExternalAppProxyConfig cfg = _loadedConfig.CloneNormalized();
            if (cfg.ProxyPort <= 0)
            {
                MessageBox.Show(FindForm(), "请先填写大于 0 的代理端口并保存。", "无法同步", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            cfg.SyncCliEnabled = true;
            AppProxyCliResult res = _manager.SyncCliProxy(_ctx.Kind, cfg, false);
            if (!res.Ok)
            {
                MessageBox.Show(FindForm(), "同步 CLI 失败: " + res.Error, "同步失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            AppLogger.Info(_logTag, res.Message + " (" + res.TargetPath + ")");
            _lblTestResult.Text = res.Message;
            _lblTestResult.ForeColor = IosTheme.GreenText;
            RefreshStatusAsync();
        }

        private void OnClearCliClick(object sender, EventArgs e)
        {
            AppProxyCliResult res = _manager.SyncCliProxy(_ctx.Kind, _loadedConfig, true);
            if (!res.Ok)
            {
                MessageBox.Show(FindForm(), "清除 CLI 代理失败: " + res.Error, "操作失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            AppLogger.Info(_logTag, res.Message + " (" + res.TargetPath + ")");
            _lblTestResult.Text = res.Message;
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
            RefreshStatusAsync();
        }

        private void OnOpenCliClick(object sender, EventArgs e)
        {
            string target = _ctx.Kind == AppProxyKind.Claude
                ? AppProxyManager.ResolveClaudeSettingsPath(_loadedConfig.CliPathOverride)
                : AppProxyManager.ResolveCodexShimDir(_loadedConfig.CliPathOverride);
            if (string.IsNullOrEmpty(target) || (!File.Exists(target) && !Directory.Exists(target)))
            {
                MessageBox.Show(FindForm(), "未找到 CLI 配置或目录: " + target, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(target);
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), "无法打开: " + ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OnOpenLogClick(object sender, EventArgs e)
        {
            if (_ctx.OpenLogViewer != null)
            {
                _ctx.OpenLogViewer();
            }
        }

        private void OnOptionToggleChanged(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
            next.GuardEnabled = _chkGuardEnabled.Checked;
            next.SyncCliEnabled = _chkSyncCliEnabled.Checked;
            string err;
            if (!SaveHostConfig(next, out err))
            {
                MessageBox.Show(FindForm(), "保存选项失败: " + err, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            RefreshStatusAsync();
        }

        // ------------------------------------------------------------------ Card 2: proxy form
        private void LoadProxyForm(ExternalAppProxyConfig cfg)
        {
            _suppressEvents = true;
            try
            {
                ExternalAppProxyConfig c = (cfg != null ? cfg : new ExternalAppProxyConfig()).CloneNormalized();
                _segType.SelectedIndex = AntigravityConfigStore.NormalizeProxyType(c.ProxyType) == "http" ? 1 : 0;
                _txtHost.Text = c.ProxyHost;
                _txtPort.Text = c.ProxyPort.ToString(CultureInfo.InvariantCulture);
                _txtBypass.Text = c.BypassList;
                _txtUser.Text = c.ProxyUsername;
                _txtPass.Text = c.ProxyPassword;
                _chkGuardEnabled.Checked = c.GuardEnabled;
                _chkSyncCliEnabled.Checked = c.SyncCliEnabled;
                _chkFeatureEnabled.Checked = c.Enabled;
            }
            finally
            {
                _suppressEvents = false;
            }
            UpdatePortHint();
        }

        private bool TryReadForm(out string host, out int port, out string type, out string error)
        {
            host = _txtHost.Text != null ? _txtHost.Text.Trim() : string.Empty;
            type = _segType.SelectedIndex == 1 ? "http" : "socks5";
            port = 0;
            error = null;
            if (host.Length == 0)
            {
                error = "代理地址不能为空";
                return false;
            }
            string rawPort = _txtPort.Text != null ? _txtPort.Text.Trim() : "0";
            if (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port < 0 || port > 65535)
            {
                error = "端口需在 0-65535 之间（0 表示禁用代理）";
                return false;
            }
            return true;
        }

        private void OnTypeSegmentChanged(object sender, EventArgs e)
        {
            if (!_suppressEvents)
            {
                UpdatePortHint();
            }
        }

        private void OnProxyFormChanged(object sender, EventArgs e)
        {
            if (!_suppressEvents)
            {
                UpdatePortHint();
            }
        }

        private void UpdatePortHint()
        {
            string raw = _txtPort.Text != null ? _txtPort.Text.Trim() : string.Empty;
            int p;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out p) && p == 0)
            {
                _lblPortNote.Text = "当前端口为 0（禁用代理）。保存后会移除启动脚本里的代理参数，并同步清除 CLI 代理环境变量。";
            }
            else
            {
                _lblPortNote.Text = "端口填 0 表示禁用代理。保存时会更新启动脚本并同步 CLI；127.0.0.1 / localhost / ::1 会自动保留在绕过列表中以保护本地中转与 MCP。";
            }
        }

        private void OnShowPasswordClick(object sender, EventArgs e)
        {
            _passwordVisible = !_passwordVisible;
            _txtPass.UseSystemPasswordChar = !_passwordVisible;
            _btnShowPass.Text = _passwordVisible ? "隐藏" : "显示";
        }

        private void OnTestClick(object sender, EventArgs e)
        {
            if (Interlocked.CompareExchange(ref _busyTest, 1, 0) != 0)
            {
                return;
            }
            string host;
            int port;
            string type;
            string err;
            if (!TryReadForm(out host, out port, out type, out err))
            {
                Interlocked.Exchange(ref _busyTest, 0);
                _lblTestResult.Text = err;
                _lblTestResult.ForeColor = IosTheme.RedText;
                return;
            }
            if (port <= 0)
            {
                Interlocked.Exchange(ref _busyTest, 0);
                _lblTestResult.Text = "端口为 0（已禁用），无需测试";
                _lblTestResult.ForeColor = IosTheme.TextSecondary;
                return;
            }
            string user = _txtUser.Text;
            string pass = _txtPass.Text;
            _btnTest.Enabled = false;
            _lblTestResult.Text = "测试中...";
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                ProxyProbeResult r = null;
                try
                {
                    r = ProxyProber.Probe(host, port, type, user, pass, 6000);
                }
                catch (Exception ex)
                {
                    r = new ProxyProbeResult();
                    r.Ok = false;
                    r.Message = ex.Message;
                }
                finally
                {
                    Interlocked.Exchange(ref _busyTest, 0);
                }
                Post(delegate
                {
                    _btnTest.Enabled = true;
                    if (r.Ok)
                    {
                        _lblTestResult.Text = "✓ " + r.Message + " (" + r.LatencyMs.ToString(CultureInfo.InvariantCulture) + " ms)";
                        _lblTestResult.ForeColor = IosTheme.GreenText;
                    }
                    else
                    {
                        _lblTestResult.Text = "✗ " + r.Message;
                        _lblTestResult.ForeColor = IosTheme.RedText;
                    }
                });
            });
        }

        private void OnSaveProxyClick(object sender, EventArgs e)
        {
            string host;
            int port;
            string type;
            string err;
            if (!TryReadForm(out host, out port, out type, out err))
            {
                _lblTestResult.Text = err;
                _lblTestResult.ForeColor = IosTheme.RedText;
                return;
            }

            ExternalAppProxyConfig next = _loadedConfig.CloneNormalized();
            next.ProxyType = type;
            next.ProxyHost = host;
            next.ProxyPort = port;
            next.ProxyUsername = _txtUser.Text;
            next.ProxyPassword = _txtPass.Text;
            next.BypassList = string.IsNullOrWhiteSpace(_txtBypass.Text)
                ? ExternalAppProxyConfig.DefaultBypassList
                : _txtBypass.Text.Trim();
            next.GuardEnabled = _chkGuardEnabled.Checked;
            next.SyncCliEnabled = _chkSyncCliEnabled.Checked;

            string saveErr;
            if (!SaveHostConfig(next, out saveErr))
            {
                _lblTestResult.Text = "保存失败: " + saveErr;
                _lblTestResult.ForeColor = IosTheme.RedText;
                return;
            }

            // Regenerate launcher script/link when desktop client exists
            NodeGuardConfig hostCfg = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            AppProxyStatus st = _manager.GetStatus(_ctx.Kind, next, hostCfg);
            if (st.DesktopFound)
            {
                string launchErr;
                if (!_manager.EnsureLauncherFiles(_ctx.Kind, next, st, out launchErr))
                {
                    AppLogger.Warn(_logTag, "更新启动脚本失败: " + launchErr);
                }
            }

            // Sync or clear CLI according to toggle and port
            string cliMsg = string.Empty;
            if (next.SyncCliEnabled || port == 0)
            {
                AppProxyCliResult cliRes = _manager.SyncCliProxy(_ctx.Kind, next, port == 0);
                if (!cliRes.Ok)
                {
                    cliMsg = "（CLI 同步失败: " + cliRes.Error + "）";
                    AppLogger.Warn(_logTag, cliRes.Error);
                }
                else if (cliRes.Changed)
                {
                    cliMsg = "，已同步 CLI";
                    AppLogger.Info(_logTag, cliRes.Message);
                }
            }

            AppLogger.Info(_logTag, "代理配置已保存: " + type + " " + host + ":" + port.ToString(CultureInfo.InvariantCulture));
            if (st.RunningMainPid > 0)
            {
                _lblTestResult.Text = "已保存" + cliMsg + "；点击「以代理重启」让运行中的桌面端生效";
                _lblTestResult.ForeColor = IosTheme.OrangeText;
            }
            else
            {
                _lblTestResult.Text = "已保存" + cliMsg;
                _lblTestResult.ForeColor = IosTheme.GreenText;
            }
            RefreshStatusAsync();
        }

        private void OnRevertClick(object sender, EventArgs e)
        {
            if (_loadedConfig == null)
            {
                return;
            }
            LoadProxyForm(_loadedConfig);
            _lblTestResult.Text = "已还原为已保存的配置";
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
        }

        // ------------------------------------------------------------------ scan card
        private void OnScanClick(object sender, EventArgs e)
        {
            if (Interlocked.CompareExchange(ref _busyScan, 1, 0) != 0)
            {
                return;
            }
            string host;
            int port;
            string type;
            string err;
            if (!TryReadForm(out host, out port, out type, out err))
            {
                host = _txtHost.Text;
                port = 0;
                type = "socks5";
            }
            ProxyScanInput input = new ProxyScanInput();
            input.CurrentHost = host;
            input.CurrentPort = port;
            input.CurrentType = type;
            input.CurrentUsername = _txtUser.Text;
            input.CurrentPassword = _txtPass.Text;

            _btnScan.Enabled = false;
            _btnScan.Text = "扫描中...";
            _lblScanStatus.Text = "正在扫描本机代理（最长约 10 秒）...";
            _lblScanStatus.ForeColor = IosTheme.TextSecondary;
            _scanFlow.Controls.Clear();

            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                List<ProxyScanCandidate> list = null;
                try
                {
                    list = ProxyScanner.Scan(input, 800, 4000);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn(_logTag, "扫描本机代理失败: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _busyScan, 0);
                }
                Post(delegate
                {
                    _btnScan.Enabled = true;
                    _btnScan.Text = "扫描本机代理";
                    if (list == null)
                    {
                        _lblScanStatus.Text = "扫描失败，请查看日志。";
                        _lblScanStatus.ForeColor = IosTheme.RedText;
                        return;
                    }
                    if (list.Count == 0)
                    {
                        _lblScanStatus.Text = "未发现可用的本地代理。";
                        _lblScanStatus.ForeColor = IosTheme.TextSecondary;
                        return;
                    }
                    _lblScanStatus.Text = "发现 " + list.Count.ToString(CultureInfo.InvariantCulture) + " 个可用代理，点击填入表单（不会自动保存）：";
                    _lblScanStatus.ForeColor = IosTheme.GreenText;
                    for (int i = 0; i < list.Count; i++)
                    {
                        AddScanChip(list[i]);
                    }
                });
            });
        }

        private void AddScanChip(ProxyScanCandidate c)
        {
            string sourceText = FormatSources(c.Sources);
            string typeText = c.Type == "http" ? "HTTP" : "SOCKS5";
            IosButton chip = new IosButton();
            chip.Text = c.Host + ":" + c.Port.ToString(CultureInfo.InvariantCulture) +
                " · " + typeText + " · " + sourceText +
                " · " + c.LatencyMs.ToString(CultureInfo.InvariantCulture) + " ms";
            chip.ButtonStyle = IosButtonStyle.Tinted;
            chip.Padding = new Padding(10, 4, 10, 4);
            chip.Margin = new Padding(0, 0, 6, 6);
            chip.Tag = c;
            _toolTip.SetToolTip(chip, c.Message != null ? c.Message : string.Empty);
            chip.Click += delegate(object sender, EventArgs e)
            {
                IosButton b = sender as IosButton;
                ProxyScanCandidate cand = b != null ? b.Tag as ProxyScanCandidate : null;
                if (cand == null)
                {
                    return;
                }
                _suppressEvents = true;
                try
                {
                    _txtHost.Text = cand.Host;
                    _txtPort.Text = cand.Port.ToString(CultureInfo.InvariantCulture);
                    _segType.SelectedIndex = cand.Type == "http" ? 1 : 0;
                }
                finally
                {
                    _suppressEvents = false;
                }
                UpdatePortHint();
                _lblTestResult.Text = "已填入扫描结果（尚未保存）";
                _lblTestResult.ForeColor = IosTheme.TextSecondary;
            };
            _scanFlow.Controls.Add(chip);
        }

        private static string FormatSources(List<string> sources)
        {
            if (sources == null || sources.Count == 0)
            {
                return "未知";
            }
            List<string> labels = new List<string>();
            for (int i = 0; i < sources.Count; i++)
            {
                string s = sources[i];
                if (s == "current") labels.Add("当前配置");
                else if (s == "system") labels.Add("系统代理");
                else if (s == "env") labels.Add("环境变量");
                else if (s == "port") labels.Add("常用端口");
                else labels.Add(s);
            }
            return string.Join("/", labels.ToArray());
        }

        // ------------------------------------------------------------------ theme / lifecycle
        private void OnThemeChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)ApplyTheme); } catch { }
                return;
            }
            ApplyTheme();
        }

        private void OnVisibleChanged(object sender, EventArgs e)
        {
            if (IsDisposed)
            {
                return;
            }
            if (!Visible || _loadedConfig == null || !_loadedConfig.Enabled)
            {
                _statusTimer.Stop();
            }
            else if (!_statusTimer.Enabled)
            {
                _statusTimer.Start();
            }
        }

        private void OnStatusTimerTick(object sender, EventArgs e)
        {
            if (!Visible || IsDisposed || _loadedConfig == null || !_loadedConfig.Enabled)
            {
                return;
            }
            RefreshStatusAsync();
        }

        public void ApplyTheme()
        {
            if (IsDisposed)
            {
                return;
            }
            BackColor = IosTheme.CanvasBg;
            _scroll.ApplyTheme(IosTheme.CanvasBg);
            _cards.BackColor = IosTheme.CanvasBg;

            ApplyCardTheme(_featureCard);
            ApplyCardTheme(_clientCard);
            ApplyCardTheme(_proxyCard);
            ApplyCardTheme(_scanCard);

            _featureHeaderRow.BackColor = IosTheme.CardBg;
            _featureToggleFlow.BackColor = IosTheme.CardBg;
            ApplyLabelTheme(_lblFeatureSub, IosTheme.TextTertiary, IosTheme.CardBg);
            _chkFeatureEnabled.BackColor = Color.Transparent;
            _chkFeatureEnabled.TextColor = IosTheme.TextPrimary;
            _chkFeatureEnabled.Invalidate();
            UpdateFeatureBadge();
            _disabledBanner.OuterBackColor = IosTheme.CanvasBg;
            _disabledBanner.Invalidate();

            ApplyLabelTheme(_lblClientHeader, IosTheme.TextPrimary, IosTheme.CardBg);
            ApplyLabelTheme(_lblProxyHeader, IosTheme.TextPrimary, IosTheme.CardBg);
            ApplyLabelTheme(_lblScanHeader, IosTheme.TextPrimary, IosTheme.CardBg);
            ApplyLabelTheme(_lblClientTarget, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblTypeCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblHostCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblPortCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblBypassCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblUserCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblPassCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblPortNote, IosTheme.TextTertiary, IosTheme.CardBg);
            ApplyLabelTheme(_lblTestResult, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblScanStatus, IosTheme.TextSecondary, IosTheme.CardBg);

            _clientDirRow.BackColor = IosTheme.CardBg;
            _clientDirButtons.BackColor = IosTheme.CardBg;
            _clientBadgeFlow.BackColor = IosTheme.CardBg;
            _clientActions.BackColor = IosTheme.CardBg;
            _proxyMainFlow.BackColor = IosTheme.CardBg;
            _presetFlow.BackColor = IosTheme.CardBg;
            _bypassRow.BackColor = IosTheme.CardBg;
            _authFlow.BackColor = IosTheme.CardBg;
            _proxyActionFlow.BackColor = IosTheme.CardBg;
            _scanTopFlow.BackColor = IosTheme.CardBg;
            _scanFlow.BackColor = IosTheme.CardBg;

            _txtHost.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtPort.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtBypass.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtUser.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtPass.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);

            _lblClientDetail.BackColor = Color.Transparent;
            ReapplyStatusColors();
            Invalidate(true);
        }

        private static void ApplyCardTheme(IosCardLayoutPanel card)
        {
            card.OuterBackColor = IosTheme.CanvasBg;
            card.CardBackColor = IosTheme.CardBg;
            card.BorderColor = IosTheme.CardBorder;
        }

        private static void ApplyLabelTheme(Label lbl, Color fore, Color back)
        {
            lbl.ForeColor = fore;
            lbl.BackColor = back;
        }

        private void Post(Action action)
        {
            if (IsDisposed)
            {
                return;
            }
            try
            {
                if (IsHandleCreated)
                {
                    BeginInvoke(action);
                }
                else
                {
                    action();
                }
            }
            catch
            {
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { IosTheme.ThemeChanged -= OnThemeChanged; } catch { }
                try
                {
                    _statusTimer.Stop();
                    _statusTimer.Dispose();
                }
                catch
                {
                }
                try { _toolTip.Dispose(); } catch { }
                try
                {
                    if (_fontTitle != null) _fontTitle.Dispose();
                    if (_fontBold != null) _fontBold.Dispose();
                    if (_fontHint != null) _fontHint.Dispose();
                    if (_fontBadge != null) _fontBadge.Dispose();
                }
                catch
                {
                }
            }
            base.Dispose(disposing);
        }
    }
}
