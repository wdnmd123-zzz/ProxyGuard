using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ProxyGuard
{
    internal sealed class AntigravityPanelContext
    {
        public string ConfigPath;
        public string InitialClientDir;
        public bool FeatureEnabled = true;
        public bool PatchGuardEnabled;
        public Func<NodeGuardConfig> LoadConfig;
        public Action<NodeGuardConfig> OnConfigApplied;
        public Action<int> OnProxyPortChanged;
        public Action OpenLogViewer;
    }

    /// <summary>
    /// Panel 2 of the control panel: Antigravity client / patch management, proxy
    /// connection editing and local proxy scanning. All controls follow IosTheme.
    /// </summary>
    internal sealed class AntigravityPanel : TableLayoutPanel
    {
        private const int StatusRefreshMs = 6000;

        private readonly AntigravityPanelContext _ctx;
        private readonly AntigravityProxyManager _manager = new AntigravityProxyManager();
        private readonly ToolTip _toolTip = new ToolTip();
        private readonly Font _fontTitle;
        private readonly Font _fontBold;
        private readonly Font _fontHint;
        private readonly Font _fontBadge;
        private readonly System.Windows.Forms.Timer _statusTimer;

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

        // ---- Card 1: client & patch management
        private readonly IosCardLayoutPanel _clientCard;
        private readonly Label _lblClientHeader;
        private readonly TableLayoutPanel _clientDirRow;
        private readonly Label _lblClientDir;
        private readonly FlowLayoutPanel _clientDirButtons;
        private readonly IosButton _btnChooseDir;
        private readonly IosButton _btnRedetect;
        private readonly FlowLayoutPanel _clientBadgeFlow;
        private readonly IosPillBadge _badgePatch;
        private readonly IosPillBadge _badgeRestart;
        private readonly IosPillBadge _badgeConfig;
        private readonly IosDotStatusLabel _lblClientDetail;
        private readonly FlowLayoutPanel _clientActions;
        private readonly IosButton _btnDeploy;
        private readonly IosButton _btnUpdateDll;
        private readonly IosButton _btnRestart;
        private readonly IosButton _btnOpenConfig;
        private readonly IosButton _btnOpenLog;
        private readonly IosToggleSwitch _chkPatchGuard;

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
        private readonly IosButton _btnCreateDefault;

        // ---- Card 3: local proxy scan
        private readonly IosCardLayoutPanel _scanCard;
        private readonly Label _lblScanHeader;
        private readonly FlowLayoutPanel _scanTopFlow;
        private readonly IosButton _btnScan;
        private readonly Label _lblScanStatus;
        private readonly FlowLayoutPanel _scanFlow;

        // Semantic tone of the detail line, kept so the color can be re-derived after a
        // light/dark theme switch without touching the (possibly transient) text.
        private enum DetailTone
        {
            Muted,
            SuccessDot,
            Success,
            Attention,
            DangerDot,
            Warning,
            Danger
        }

        private AntigravityPatchStatus _lastStatus;
        private AntigravityProxySettings _loadedSettings;
        private string _clientDir;
        private volatile bool _featureEnabled;
        private bool _suppressEvents;
        private bool _pendingRestart;
        // PID of the client that was running when _pendingRestart was raised. Used to
        // distinguish "still the old process" from "user restarted and the new process
        // already loaded the patched DLL".
        private int _pendingRestartPid;
        private DetailTone _detailTone = DetailTone.Muted;
        private bool _passwordVisible;
        private int _busyStatus;
        private int _busyScan;
        private int _busyDeploy;
        private int _busyUpdate;
        private int _busyRestart;
        private int _busyTest;

        public AntigravityPanel(AntigravityPanelContext context)
        {
            _ctx = context != null ? context : new AntigravityPanelContext();
            _clientDir = _ctx.InitialClientDir != null ? _ctx.InitialClientDir : string.Empty;
            _featureEnabled = _ctx.FeatureEnabled;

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
            _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _cards.RowStyles.Add(new RowStyle(SizeType.AutoSize));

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
            _chkFeatureEnabled.Text = "启用 Antigravity Proxy";
            _chkFeatureEnabled.Font = _fontTitle;
            _chkFeatureEnabled.Compact = false;
            _chkFeatureEnabled.Checked = _featureEnabled;
            _chkFeatureEnabled.Margin = new Padding(0, 1, 10, 0);
            _chkFeatureEnabled.ConfirmToggle = OnConfirmToggleFeature;
            _chkFeatureEnabled.CheckedChanged += OnFeatureToggle;

            _lblFeatureSub = new Label();
            _lblFeatureSub.Text = "管理客户端补丁、代理配置与后台自动补丁守护";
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
            _disabledBanner.Text = "Antigravity Proxy 已关闭：已停止后台补丁守护与页面操作（不会删除已部署的补丁文件）";
            _disabledBanner.Tone = IosStatusTone.Warning;
            _disabledBanner.OuterBackColor = IosTheme.CanvasBg;
            _disabledBanner.Height = 34;
            _disabledBanner.Dock = DockStyle.Fill;
            _disabledBanner.Visible = !_featureEnabled;
            _disabledBanner.Margin = _featureEnabled ? Padding.Empty : new Padding(0, 0, 0, 7);
            _toolTip.SetToolTip(_disabledBanner,
                "已停止页面管理操作、状态自动刷新与后台自动补丁守护。\r\n" +
                "客户端目录中已部署的 version.dll / config.json 未被删除或修改。\r\n" +
                "如需彻底停用客户端代理，请在开启状态下将代理端口设为 0 并保存，\r\n" +
                "或手动删除客户端目录中的 version.dll，然后重启 Antigravity 客户端。");
            _cards.Controls.Add(_disabledBanner, 0, 1);

            // ================= Card 1: client & patch management =================
            _clientCard = new IosCardLayoutPanel();
            _clientCard.Dock = DockStyle.Fill;
            _clientCard.AutoSize = true;
            _clientCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientCard.ColumnCount = 1;
            _clientCard.RowCount = 6;
            _clientCard.DividerAfterRows = new int[] { 0 };
            _clientCard.Padding = new Padding(14, 8, 14, 10);
            _clientCard.Margin = new Padding(0, 0, 0, 7);
            _clientCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 6; i++)
            {
                _clientCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }

            _lblClientHeader = new Label();
            _lblClientHeader.Text = "Antigravity 客户端与补丁";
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

            _lblClientDir = new Label();
            _lblClientDir.Text = "客户端目录: 正在检测...";
            _lblClientDir.AutoSize = false;
            _lblClientDir.Height = 29;
            _lblClientDir.Dock = DockStyle.Fill;
            _lblClientDir.TextAlign = ContentAlignment.MiddleLeft;
            _lblClientDir.AutoEllipsis = true;
            _lblClientDir.Font = _fontHint;
            _lblClientDir.ForeColor = IosTheme.TextSecondary;
            _lblClientDir.BackColor = IosTheme.CardBg;
            _lblClientDir.Margin = new Padding(0, 0, 8, 0);

            _clientDirButtons = new FlowLayoutPanel();
            _clientDirButtons.AutoSize = true;
            _clientDirButtons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientDirButtons.WrapContents = false;
            _clientDirButtons.Anchor = AnchorStyles.Left;
            _clientDirButtons.BackColor = IosTheme.CardBg;
            _clientDirButtons.Margin = new Padding(0);

            _btnChooseDir = new IosButton();
            _btnChooseDir.Text = "选择目录...";
            _btnChooseDir.ButtonStyle = IosButtonStyle.Secondary;
            _btnChooseDir.Padding = new Padding(10, 4, 10, 4);
            _btnChooseDir.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnChooseDir, "手动指定包含 Antigravity.exe 的客户端目录");
            _btnChooseDir.Click += OnChooseDirClick;

            _btnRedetect = new IosButton();
            _btnRedetect.Text = "重新检测";
            _btnRedetect.ButtonStyle = IosButtonStyle.Tinted;
            _btnRedetect.Padding = new Padding(10, 4, 10, 4);
            _btnRedetect.Margin = new Padding(0);
            _toolTip.SetToolTip(_btnRedetect, "重新扫描默认安装位置并刷新补丁状态");
            _btnRedetect.Click += OnRedetectClick;

            _clientDirButtons.Controls.Add(_btnChooseDir);
            _clientDirButtons.Controls.Add(_btnRedetect);
            _clientDirRow.Controls.Add(_lblClientDir, 0, 0);
            _clientDirRow.Controls.Add(_clientDirButtons, 1, 0);

            _clientBadgeFlow = new FlowLayoutPanel();
            _clientBadgeFlow.AutoSize = true;
            _clientBadgeFlow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _clientBadgeFlow.Anchor = AnchorStyles.Left;
            _clientBadgeFlow.BackColor = IosTheme.CardBg;
            _clientBadgeFlow.Margin = new Padding(0, 0, 0, 4);

            _badgePatch = new IosPillBadge();
            _badgePatch.Text = "补丁: 检测中...";
            _badgePatch.Font = _fontBadge;
            _badgePatch.PillBackColor = IosTheme.SecondaryFill;
            _badgePatch.PillForeColor = IosTheme.TextSecondary;
            _badgePatch.Margin = new Padding(0, 0, 6, 0);

            _badgeRestart = new IosPillBadge();
            _badgeRestart.Text = "待重启生效";
            _badgeRestart.Font = _fontBadge;
            _badgeRestart.PillBackColor = IosTheme.OrangeSoft;
            _badgeRestart.PillForeColor = IosTheme.OrangeText;
            _badgeRestart.Visible = false;
            _badgeRestart.Margin = new Padding(0, 0, 6, 0);

            _badgeConfig = new IosPillBadge();
            _badgeConfig.Text = "配置: 检测中...";
            _badgeConfig.Font = _fontBadge;
            _badgeConfig.PillBackColor = IosTheme.SecondaryFill;
            _badgeConfig.PillForeColor = IosTheme.TextSecondary;
            _badgeConfig.Margin = new Padding(0);

            _clientBadgeFlow.Controls.Add(_badgePatch);
            _clientBadgeFlow.Controls.Add(_badgeRestart);
            _clientBadgeFlow.Controls.Add(_badgeConfig);

            _lblClientDetail = new IosDotStatusLabel();
            _lblClientDetail.Text = "正在读取客户端状态...";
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

            _btnDeploy = new IosButton();
            _btnDeploy.Text = "一键修复/部署";
            _btnDeploy.ButtonStyle = IosButtonStyle.Primary;
            _btnDeploy.Padding = new Padding(12, 4, 12, 4);
            _btnDeploy.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnDeploy, "补齐缺失的 version.dll 与 config.json（不覆盖已存在且有效的文件）");
            _btnDeploy.Click += OnDeployClick;

            _btnUpdateDll = new IosButton();
            _btnUpdateDll.Text = "更新 DLL";
            _btnUpdateDll.ButtonStyle = IosButtonStyle.Secondary;
            _btnUpdateDll.Padding = new Padding(12, 4, 12, 4);
            _btnUpdateDll.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnUpdateDll, "用内置的最新 version.dll 覆盖客户端目录（旧文件备份为 version.dll.agp-old-时间戳，保留 3 份）");
            _btnUpdateDll.Click += OnUpdateDllClick;

            _btnRestart = new IosButton();
            _btnRestart.Text = "重启客户端";
            _btnRestart.ButtonStyle = IosButtonStyle.Tinted;
            _btnRestart.Padding = new Padding(12, 4, 12, 4);
            _btnRestart.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnRestart, "正常关闭客户端窗口（不强制结束进程），等待退出后重新启动，使补丁生效");
            _btnRestart.Click += OnRestartClick;

            _btnOpenConfig = new IosButton();
            _btnOpenConfig.Text = "打开配置";
            _btnOpenConfig.ButtonStyle = IosButtonStyle.Ghost;
            _btnOpenConfig.Padding = new Padding(12, 4, 12, 4);
            _btnOpenConfig.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnOpenConfig, "用默认编辑器打开客户端 config.json");
            _btnOpenConfig.Click += OnOpenConfigClick;

            _btnOpenLog = new IosButton();
            _btnOpenLog.Text = "打开日志";
            _btnOpenLog.ButtonStyle = IosButtonStyle.Ghost;
            _btnOpenLog.Padding = new Padding(12, 4, 12, 4);
            _btnOpenLog.Margin = new Padding(0);
            _btnOpenLog.Click += OnOpenLogClick;

            _clientActions.Controls.Add(_btnDeploy);
            _clientActions.Controls.Add(_btnUpdateDll);
            _clientActions.Controls.Add(_btnRestart);
            _clientActions.Controls.Add(_btnOpenConfig);
            _clientActions.Controls.Add(_btnOpenLog);

            _chkPatchGuard = new IosToggleSwitch();
            _chkPatchGuard.Text = "后台自动补丁守护 (每 10 秒检查，客户端更新后自动恢复补丁)";
            _chkPatchGuard.Compact = true;
            _chkPatchGuard.Checked = _ctx.PatchGuardEnabled;
            _chkPatchGuard.Anchor = AnchorStyles.Left;
            _chkPatchGuard.Margin = new Padding(0);
            _toolTip.SetToolTip(_chkPatchGuard, "后台低频检测 Antigravity 客户端：补丁缺失时自动恢复并提示重启；补丁完好时静默刷新配置快照。关闭后不再自动检测。");
            _chkPatchGuard.CheckedChanged += OnPatchGuardToggle;

            _clientCard.Controls.Add(_lblClientHeader, 0, 0);
            _clientCard.Controls.Add(_clientDirRow, 0, 1);
            _clientCard.Controls.Add(_clientBadgeFlow, 0, 2);
            _clientCard.Controls.Add(_lblClientDetail, 0, 3);
            _clientCard.Controls.Add(_clientActions, 0, 4);
            _clientCard.Controls.Add(_chkPatchGuard, 0, 5);
            _cards.Controls.Add(_clientCard, 0, 2);

            // ================= Card 2: proxy connection =================
            _proxyCard = new IosCardLayoutPanel();
            _proxyCard.Dock = DockStyle.Fill;
            _proxyCard.AutoSize = true;
            _proxyCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _proxyCard.ColumnCount = 1;
            _proxyCard.RowCount = 6;
            _proxyCard.DividerAfterRows = new int[] { 0 };
            _proxyCard.Padding = new Padding(14, 8, 14, 10);
            _proxyCard.Margin = new Padding(0, 0, 0, 7);
            _proxyCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            for (int i = 0; i < 6; i++)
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
            _txtHost.Text = "127.0.0.1";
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
            _txtPort.Text = "0";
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
            _presetFlow.Margin = new Padding(0, 0, 0, 4);

            AddPresetButton("7890 Clash", 7890, "socks5");
            AddPresetButton("7897 Clash Verge", 7897, "socks5");
            AddPresetButton("10808 v2rayN", 10808, "socks5");
            AddPresetButton("1080 SOCKS", 1080, "socks5");

            _lblPortNote = new Label();
            _lblPortNote.Text = "端口填 0 表示禁用代理。保存后需重启客户端生效。";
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
            _toolTip.SetToolTip(_btnTest, "通过该代理访问 www.gstatic.com:443 验证连通性（SOCKS5 握手 / HTTP CONNECT）");
            _btnTest.Click += OnTestClick;

            _lblTestResult = new Label();
            _lblTestResult.Text = string.Empty;
            _lblTestResult.AutoSize = true;
            _lblTestResult.Font = _fontHint;
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
            _lblTestResult.BackColor = IosTheme.CardBg;
            _lblTestResult.Margin = new Padding(0, 8, 16, 0);

            _btnSaveProxy = new IosButton();
            _btnSaveProxy.Text = "保存代理配置";
            _btnSaveProxy.ButtonStyle = IosButtonStyle.Primary;
            _btnSaveProxy.Font = _fontBold;
            _btnSaveProxy.Padding = new Padding(14, 4, 14, 4);
            _btnSaveProxy.Margin = new Padding(0, 0, 6, 0);
            _btnSaveProxy.Click += OnSaveProxyClick;

            _btnRevert = new IosButton();
            _btnRevert.Text = "还原";
            _btnRevert.ButtonStyle = IosButtonStyle.Secondary;
            _btnRevert.Padding = new Padding(12, 4, 12, 4);
            _btnRevert.Margin = new Padding(0, 0, 6, 0);
            _toolTip.SetToolTip(_btnRevert, "放弃当前编辑，恢复为 config.json 中已保存的值");
            _btnRevert.Click += OnRevertClick;

            _btnCreateDefault = new IosButton();
            _btnCreateDefault.Text = "创建默认配置";
            _btnCreateDefault.ButtonStyle = IosButtonStyle.Secondary;
            _btnCreateDefault.Padding = new Padding(12, 4, 12, 4);
            _btnCreateDefault.Margin = new Padding(0);
            _toolTip.SetToolTip(_btnCreateDefault, "config.json 缺失时按官方默认模板生成（与插件 defaultForm 一致）");
            _btnCreateDefault.Click += OnCreateDefaultClick;

            _proxyActionFlow.Controls.Add(_btnTest);
            _proxyActionFlow.Controls.Add(_lblTestResult);
            _proxyActionFlow.Controls.Add(_btnSaveProxy);
            _proxyActionFlow.Controls.Add(_btnRevert);
            _proxyActionFlow.Controls.Add(_btnCreateDefault);

            _proxyCard.Controls.Add(_lblProxyHeader, 0, 0);
            _proxyCard.Controls.Add(_proxyMainFlow, 0, 1);
            _proxyCard.Controls.Add(_presetFlow, 0, 2);
            _proxyCard.Controls.Add(_lblPortNote, 0, 3);
            _proxyCard.Controls.Add(_authFlow, 0, 4);
            _proxyCard.Controls.Add(_proxyActionFlow, 0, 5);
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
            _toolTip.SetToolTip(_btnScan, "扫描当前配置、Windows 系统代理、环境变量与常见本地端口，逐个验证 SOCKS5 / HTTP CONNECT");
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

            IosTheme.ThemeChanged += OnThemeChanged;
            VisibleChanged += OnVisibleChanged;
            ApplyFeatureEnabledState(false);
            ApplyTheme();
        }

        public bool HasUnsavedChanges
        {
            get
            {
                if (!_featureEnabled)
                {
                    return false;
                }
                AntigravityProxySettings loaded = _loadedSettings;
                if (loaded == null)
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
                if (!string.Equals(host, loaded.Host, StringComparison.Ordinal))
                {
                    return true;
                }
                if (port != loaded.Port)
                {
                    return true;
                }
                if (!string.Equals(type, AntigravityConfigStore.NormalizeProxyType(loaded.Type), StringComparison.Ordinal))
                {
                    return true;
                }
                if (!string.Equals(_txtUser.Text, loaded.Username, StringComparison.Ordinal))
                {
                    return true;
                }
                if (!string.Equals(_txtPass.Text, loaded.Password, StringComparison.Ordinal))
                {
                    return true;
                }
                return false;
            }
        }

        public void ActivatePanel()
        {
            if (IsDisposed || !_featureEnabled)
            {
                return;
            }
            if (Visible && !_statusTimer.Enabled)
            {
                _statusTimer.Start();
            }
            // Defer the status probe so the current tab-switch frame paints first. First
            // activation loads and shows the "reading status" hint; later switches keep the
            // existing text and refresh silently in the background.
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!IsDisposed && Visible && _featureEnabled)
                    {
                        RefreshStatusAsync(_lastStatus == null);
                    }
                });
            }
            catch
            {
                RefreshStatusAsync(_lastStatus == null);
            }
        }

        // ------------------------------------------------------------------ feature switch
        private bool OnConfirmToggleFeature(bool nextChecked)
        {
            if (nextChecked)
            {
                return true;
            }
            string msg = "确认关闭 Antigravity Proxy？\r\n\r\n" +
                "1. 关闭后将立即停止 Antigravity Proxy 页面的管理操作、状态自动刷新及后台自动补丁守护，不再自动恢复补丁或弹出重启提醒。\r\n\r\n" +
                "2. 不会自动删除或修改 Antigravity 客户端目录中已部署的 version.dll 与 config.json，客户端现有补丁与代理配置保持原样。\r\n\r\n" +
                "3. 如需彻底停用客户端代理，请在开启状态下将代理端口设为 0 并保存（或手动删除客户端目录中的 version.dll），然后重启 Antigravity 客户端。";
            if (HasUnsavedChanges)
            {
                msg += "\r\n\r\n当前代理连接表单中存在未保存的修改，关闭后将还原为已保存的值。";
            }
            return MessageBox.Show(FindForm(), msg, "确认关闭 Antigravity Proxy",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void OnFeatureToggle(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            bool enabled = _chkFeatureEnabled.Checked;
            NodeGuardConfig cfg = _ctx.LoadConfig != null ? _ctx.LoadConfig() : null;
            NodeGuardConfig next = (cfg != null ? cfg : new NodeGuardConfig()).CloneNormalized();
            next.AntigravityProxyEnabled = enabled;
            if (string.IsNullOrEmpty(next.AntigravityClientDir) && !string.IsNullOrEmpty(_clientDir))
            {
                next.AntigravityClientDir = _clientDir;
            }
            try
            {
                if (!string.IsNullOrEmpty(_ctx.ConfigPath))
                {
                    NodeGuardConfigStore.Save(_ctx.ConfigPath, next);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AGP", "保存 Antigravity Proxy 总开关失败: " + ex.Message);
                _suppressEvents = true;
                try
                {
                    _chkFeatureEnabled.Checked = _featureEnabled;
                }
                finally
                {
                    _suppressEvents = false;
                }
                MessageBox.Show(FindForm(), "无法保存 Antigravity Proxy 总开关，已保留原状态。\r\n" + ex.Message,
                    "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _featureEnabled = enabled;
            if (_ctx.OnConfigApplied != null)
            {
                _ctx.OnConfigApplied(next);
            }
            ApplyFeatureEnabledState(true);
            AppLogger.Info("AGP", enabled ? "Antigravity Proxy 已启用" : "Antigravity Proxy 已关闭，已停止页面操作与后台自动补丁守护");
        }

        public void SyncFromConfig(NodeGuardConfig cfg)
        {
            if (IsDisposed || cfg == null)
            {
                return;
            }
            string clientDir = cfg.AntigravityClientDir != null ? cfg.AntigravityClientDir : string.Empty;
            bool refreshStatus = _featureEnabled != cfg.AntigravityProxyEnabled ||
                !string.Equals(_clientDir, clientDir, StringComparison.OrdinalIgnoreCase);
            _suppressEvents = true;
            try
            {
                _featureEnabled = cfg.AntigravityProxyEnabled;
                _chkFeatureEnabled.Checked = _featureEnabled;
                _chkPatchGuard.Checked = cfg.AntigravityPatchGuardEnabled;
                _clientDir = clientDir;
                ApplyFeatureEnabledState(refreshStatus);
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void ApplyFeatureEnabledState(bool refreshStatus)
        {
            UpdateFeatureBadge();
            _disabledBanner.Visible = !_featureEnabled;
            _disabledBanner.Margin = _featureEnabled ? Padding.Empty : new Padding(0, 0, 0, 7);
            _clientCard.Enabled = _featureEnabled;
            _proxyCard.Enabled = _featureEnabled;
            _scanCard.Enabled = _featureEnabled;
            if (!_featureEnabled)
            {
                _statusTimer.Stop();
                if (_lastStatus == null)
                {
                    _lblClientDir.Text = string.IsNullOrEmpty(_clientDir)
                        ? "客户端目录: 未检测（功能已关闭）" : ("客户端目录: " + _clientDir);
                    _toolTip.SetToolTip(_lblClientDir, string.IsNullOrEmpty(_clientDir)
                        ? "Antigravity Proxy 已关闭，开启上方总开关后将自动检测客户端目录" : _clientDir);
                    SetBadge(_badgePatch, "补丁: 已停用", IosTheme.SecondaryFill, IosTheme.TextSecondary);
                    SetBadge(_badgeConfig, "配置: 已停用", IosTheme.SecondaryFill, IosTheme.TextSecondary);
                    _lblClientDetail.Text = "Antigravity Proxy 已关闭，开启上方总开关后将读取客户端状态";
                    SetDetailTone(DetailTone.Muted);
                }
                // HasUnsavedChanges intentionally reports false while disabled.
                // Reload the saved values directly, including after a config hot reload.
                if (_loadedSettings != null)
                {
                    LoadProxyForm(_loadedSettings);
                }
            }
            else if (Visible && refreshStatus)
            {
                _statusTimer.Start();
                RefreshStatusAsync(true);
            }
        }

        private void UpdateFeatureBadge()
        {
            SetBadge(_badgeFeatureState, _featureEnabled ? "已启用" : "已关闭",
                _featureEnabled ? IosTheme.GreenSoft : IosTheme.SecondaryFill,
                _featureEnabled ? IosTheme.GreenText : IosTheme.TextSecondary);
        }

        // ------------------------------------------------------------------ presets
        private void AddPresetButton(string text, int port, string type)
        {
            IosButton btn = new IosButton();
            btn.Text = text;
            btn.ButtonStyle = IosButtonStyle.Tinted;
            btn.Padding = new Padding(9, 3, 9, 3);
            btn.Margin = new Padding(0, 0, 6, 0);
            btn.Tag = new int[] { port };
            btn.Click += OnPresetClick;
            _presetFlow.Controls.Add(btn);
        }

        private void OnPresetClick(object sender, EventArgs e)
        {
            IosButton btn = sender as IosButton;
            if (btn == null || !(btn.Tag is int[]))
            {
                return;
            }
            int[] data = (int[])btn.Tag;
            _txtPort.Text = data[0].ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(_txtHost.Text))
            {
                _txtHost.Text = "127.0.0.1";
            }
        }

        // ------------------------------------------------------------------ client card
        private string ResolveDir()
        {
            string dir = _manager.ResolveClientDir(_clientDir);
            if (!string.IsNullOrEmpty(dir))
            {
                _clientDir = dir;
            }
            return dir;
        }

        private void RefreshStatusAsync(bool manual)
        {
            if (IsDisposed || !_featureEnabled)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _busyStatus, 1, 0) != 0)
            {
                return;
            }
            if (manual)
            {
                _lblClientDetail.Text = "正在读取客户端状态...";
                SetDetailTone(DetailTone.Muted);
            }
            string clientDir = _clientDir;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                AntigravityPatchStatus st = null;
                AntigravityProxySettings ps = null;
                string dir = null;
                try
                {
                    if (!_featureEnabled || IsDisposed)
                    {
                        return;
                    }
                    dir = _manager.ResolveClientDir(clientDir);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        st = _manager.GetStatus(dir);
                        ps = new AntigravityConfigStore(dir).Read();
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("AGP", "读取 Antigravity 状态失败: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _busyStatus, 0);
                }
                Post(delegate
                {
                    if (!_featureEnabled || !string.Equals(_clientDir, clientDir, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    if (!string.IsNullOrEmpty(dir))
                    {
                        _clientDir = dir;
                    }
                    ApplyStatus(dir, st, ps);
                });
            });
        }

        private void ApplyStatus(string dir, AntigravityPatchStatus st, AntigravityProxySettings ps)
        {
            if (IsDisposed || !_featureEnabled)
            {
                return;
            }
            _lastStatus = st;
            bool hasDir = !string.IsNullOrEmpty(dir) && st != null;
            _lblClientDir.Text = hasDir ? ("客户端目录: " + dir) : "客户端目录: 未检测到（请点击「选择目录...」）";
            _toolTip.SetToolTip(_lblClientDir, hasDir ? dir : "未在默认位置找到包含 Antigravity.exe 的目录");

            if (!hasDir)
            {
                SetBadge(_badgePatch, "补丁: 未检测到客户端", IosTheme.SecondaryFill, IosTheme.TextSecondary);
                SetBadge(_badgeConfig, "配置: -", IosTheme.SecondaryFill, IosTheme.TextSecondary);
                _lblClientDetail.Text = "未找到 Antigravity 客户端目录";
                SetDetailTone(DetailTone.Muted);
                _badgeRestart.Visible = false;
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
                _btnDeploy.Enabled = false;
                _btnUpdateDll.Enabled = false;
                _btnRestart.Enabled = false;
                _btnOpenConfig.Enabled = false;
                return;
            }

            _btnDeploy.Enabled = true;
            _btnUpdateDll.Enabled = true;
            _btnRestart.Enabled = true;
            _btnOpenConfig.Enabled = true;

            // Patch badge
            bool running = st.RunningPid > 0;

            // Resolve a pending restart BEFORE painting the badges. A pending restart must
            // survive status refreshes until the client really restarts: the same PID that
            // was running when we raised the flag is still the OLD process holding the old
            // DLL/config, even though it reports DllLoaded == true.
            if (_pendingRestart)
            {
                if (st.RunningPid <= 0)
                {
                    // Client exited — the next launch picks up the new DLL/config.
                    ClearPendingRestart();
                }
                else if (st.DllLoaded == true && st.RunningPid != _pendingRestartPid)
                {
                    // A different process (new PID) has loaded the DLL — the restart really
                    // happened, so the "needs restart" state can be cleared.
                    ClearPendingRestart();
                }
            }

            if (st.DllStatus == AntigravityDllStatus.NoPayload)
            {
                SetBadge(_badgePatch, "补丁: 无内置 DLL", IosTheme.RedSoft, IosTheme.RedText);
            }
            else if (st.DllStatus == AntigravityDllStatus.Missing)
            {
                SetBadge(_badgePatch, "补丁: 未安装", IosTheme.RedSoft, IosTheme.RedText);
            }
            else if (st.DllStatus == AntigravityDllStatus.Different)
            {
                SetBadge(_badgePatch, "补丁: 有新版本 DLL", IosTheme.BlueSoft, IosTheme.BlueText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Primary);
            }
            else if (_pendingRestart)
            {
                SetBadge(_badgePatch, "补丁: 需重启客户端", IosTheme.OrangeSoft, IosTheme.OrangeText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
            }
            else if (st.DllLoaded == true)
            {
                SetBadge(_badgePatch, "补丁: 已加载", IosTheme.GreenSoft, IosTheme.GreenText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
            }
            else if (st.DllLoaded == false)
            {
                SetBadge(_badgePatch, "补丁: 需重启客户端", IosTheme.OrangeSoft, IosTheme.OrangeText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
                MarkPendingRestart();
            }
            else if (running)
            {
                SetBadge(_badgePatch, "补丁: 已就位", IosTheme.GreenSoft, IosTheme.GreenText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
            }
            else
            {
                SetBadge(_badgePatch, "补丁: 就绪", IosTheme.GreenSoft, IosTheme.GreenText);
                SetButtonStyle(_btnUpdateDll, IosButtonStyle.Secondary);
            }

            // Config badge
            if (!st.ConfigExists)
            {
                SetBadge(_badgeConfig, "配置: 缺失", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (!st.ConfigValid)
            {
                SetBadge(_badgeConfig, "配置: 解析失败", IosTheme.RedSoft, IosTheme.RedText);
            }
            else
            {
                SetBadge(_badgeConfig, "配置: 正常", IosTheme.GreenSoft, IosTheme.GreenText);
            }

            _badgeRestart.Visible = _pendingRestart;
            SetButtonStyle(_btnRestart, _pendingRestart ? IosButtonStyle.Primary : IosButtonStyle.Tinted);

            // Detail line
            List<string> parts = new List<string>();
            if (running)
            {
                parts.Add("客户端运行中 (PID " + st.RunningPid.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")");
            }
            else
            {
                parts.Add("客户端未运行");
            }
            parts.Add("架构 " + AntigravityProxyManager.MachineToArch(st.ExeMachine));
            if (st.DllExists && st.DllMachine.HasValue && st.ExeMachine.HasValue && st.DllMachine.Value != st.ExeMachine.Value)
            {
                parts.Add("DLL 架构不匹配");
            }
            if (!st.ConfigExists)
            {
                parts.Add("config.json 不存在");
            }
            else if (!st.ConfigValid)
            {
                parts.Add("config.json 解析失败");
            }
            _lblClientDetail.Text = string.Join(" · ", parts.ToArray());
            bool good = st.DllStatus == AntigravityDllStatus.Same && st.ConfigValid && !(_pendingRestart);
            if (good)
            {
                SetDetailTone(DetailTone.Success);
            }
            else if (st.DllStatus == AntigravityDllStatus.Missing)
            {
                SetDetailTone(DetailTone.DangerDot);
            }
            else
            {
                SetDetailTone(DetailTone.Attention);
            }

            // Proxy settings load (do not clobber unsaved edits while focused/edited)
            if (ps != null)
            {
                bool userEdited = HasUnsavedChanges;
                _loadedSettings = ps;
                if (!userEdited)
                {
                    LoadProxyForm(ps);
                }
            }
            else
            {
                _loadedSettings = null;
            }
            SetButtonStyle(_btnCreateDefault, ps != null && !ps.Exists ? IosButtonStyle.Primary : IosButtonStyle.Secondary);
        }

        private void SetBadge(IosPillBadge badge, string text, Color back, Color fore)
        {
            badge.Text = text;
            badge.PillBackColor = back;
            badge.PillForeColor = fore;
        }

        /// <summary>
        /// Raises the "restart required" state and remembers which client PID was running
        /// at that moment, so a later status poll cannot mistake that same old process for
        /// a freshly restarted one.
        /// </summary>
        private void MarkPendingRestart()
        {
            _pendingRestart = true;
            _pendingRestartPid = _lastStatus != null ? _lastStatus.RunningPid : 0;
        }

        private void ClearPendingRestart()
        {
            _pendingRestart = false;
            _pendingRestartPid = 0;
        }

        private void SetDetailTone(DetailTone tone)
        {
            _detailTone = tone;
            ApplyDetailTone();
        }

        /// <summary>Re-derives the detail line colors from the current theme.</summary>
        private void ApplyDetailTone()
        {
            Color fore;
            Color dot;
            switch (_detailTone)
            {
                case DetailTone.SuccessDot:
                    fore = IosTheme.TextSecondary;
                    dot = IosTheme.Green;
                    break;
                case DetailTone.Success:
                    fore = IosTheme.GreenText;
                    dot = IosTheme.Green;
                    break;
                case DetailTone.Attention:
                    fore = IosTheme.TextSecondary;
                    dot = IosTheme.Orange;
                    break;
                case DetailTone.DangerDot:
                    fore = IosTheme.TextSecondary;
                    dot = IosTheme.Red;
                    break;
                case DetailTone.Warning:
                    fore = IosTheme.OrangeText;
                    dot = IosTheme.Orange;
                    break;
                case DetailTone.Danger:
                    fore = IosTheme.RedText;
                    dot = IosTheme.Red;
                    break;
                default:
                    fore = IosTheme.TextSecondary;
                    dot = IosTheme.TextTertiary;
                    break;
            }
            _lblClientDetail.ForeColor = fore;
            _lblClientDetail.DotColor = dot;
        }

        /// <summary>
        /// Re-applies the last status badge / detail colors after a light/dark switch,
        /// without touching any user-typed proxy form values.
        /// </summary>
        private void ReapplyStatusColors()
        {
            AntigravityPatchStatus st = _lastStatus;
            if (st == null)
            {
                // No status yet — only recolor the neutral placeholders, keep their text.
                _badgePatch.PillBackColor = IosTheme.SecondaryFill;
                _badgePatch.PillForeColor = IosTheme.TextSecondary;
                _badgeConfig.PillBackColor = IosTheme.SecondaryFill;
                _badgeConfig.PillForeColor = IosTheme.TextSecondary;
                SetDetailTone(DetailTone.Muted);
                return;
            }

            if (st.DllStatus == AntigravityDllStatus.NoPayload)
            {
                SetBadge(_badgePatch, "补丁: 无内置 DLL", IosTheme.RedSoft, IosTheme.RedText);
            }
            else if (st.DllStatus == AntigravityDllStatus.Missing)
            {
                SetBadge(_badgePatch, "补丁: 未安装", IosTheme.RedSoft, IosTheme.RedText);
            }
            else if (st.DllStatus == AntigravityDllStatus.Different)
            {
                SetBadge(_badgePatch, "补丁: 有新版本 DLL", IosTheme.BlueSoft, IosTheme.BlueText);
            }
            else if (_pendingRestart)
            {
                SetBadge(_badgePatch, "补丁: 需重启客户端", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (st.DllLoaded == true)
            {
                SetBadge(_badgePatch, "补丁: 已加载", IosTheme.GreenSoft, IosTheme.GreenText);
            }
            else if (st.DllLoaded == false)
            {
                SetBadge(_badgePatch, "补丁: 需重启客户端", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (st.RunningPid > 0)
            {
                SetBadge(_badgePatch, "补丁: 已就位", IosTheme.GreenSoft, IosTheme.GreenText);
            }
            else
            {
                SetBadge(_badgePatch, "补丁: 就绪", IosTheme.GreenSoft, IosTheme.GreenText);
            }

            if (!st.ConfigExists)
            {
                SetBadge(_badgeConfig, "配置: 缺失", IosTheme.OrangeSoft, IosTheme.OrangeText);
            }
            else if (!st.ConfigValid)
            {
                SetBadge(_badgeConfig, "配置: 解析失败", IosTheme.RedSoft, IosTheme.RedText);
            }
            else
            {
                SetBadge(_badgeConfig, "配置: 正常", IosTheme.GreenSoft, IosTheme.GreenText);
            }

            ApplyDetailTone();
        }

        private static void SetButtonStyle(IosButton btn, IosButtonStyle style)
        {
            if (btn.ButtonStyle != style)
            {
                btn.ButtonStyle = style;
            }
        }

        private void OnChooseDirClick(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择包含 Antigravity.exe 的客户端目录";
                dlg.ShowNewFolderButton = false;
                string current = ResolveDir();
                if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
                {
                    dlg.SelectedPath = current;
                }
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
                {
                    return;
                }
                string picked = dlg.SelectedPath.Trim();
                if (!AntigravityProxyManager.IsClientDir(picked))
                {
                    MessageBox.Show(
                        FindForm(),
                        "该目录中未找到 " + AntigravityPaths.ClientExeName + "，请选择 Antigravity 的安装目录。",
                        "目录无效",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
                _clientDir = picked;
                PersistClientDir(picked);
                _lblClientDir.Text = "客户端目录: " + picked;
                RefreshStatusAsync(true);
            }
        }

        private void OnRedetectClick(object sender, EventArgs e)
        {
            _clientDir = string.Empty;
            string dir = ResolveDir();
            if (!string.IsNullOrEmpty(dir))
            {
                PersistClientDir(dir);
            }
            RefreshStatusAsync(true);
        }

        private void PersistClientDir(string dir)
        {
            if (_ctx.LoadConfig == null)
            {
                return;
            }
            NodeGuardConfig cfg = _ctx.LoadConfig();
            if (cfg == null)
            {
                return;
            }
            NodeGuardConfig next = cfg.CloneNormalized();
            next.AntigravityClientDir = dir != null ? dir : string.Empty;
            try
            {
                if (!string.IsNullOrEmpty(_ctx.ConfigPath))
                {
                    NodeGuardConfigStore.Save(_ctx.ConfigPath, next);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AGP", "保存 Antigravity 客户端目录失败: " + ex.Message);
            }
            if (_ctx.OnConfigApplied != null)
            {
                _ctx.OnConfigApplied(next);
            }
        }

        private void OnPatchGuardToggle(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            bool enabled = _chkPatchGuard.Checked;
            if (_ctx.LoadConfig == null)
            {
                return;
            }
            NodeGuardConfig cfg = _ctx.LoadConfig();
            if (cfg == null)
            {
                return;
            }
            NodeGuardConfig next = cfg.CloneNormalized();
            next.AntigravityPatchGuardEnabled = enabled;
            if (string.IsNullOrEmpty(next.AntigravityClientDir) && !string.IsNullOrEmpty(_clientDir))
            {
                next.AntigravityClientDir = _clientDir;
            }
            try
            {
                if (!string.IsNullOrEmpty(_ctx.ConfigPath))
                {
                    NodeGuardConfigStore.Save(_ctx.ConfigPath, next);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AGP", "保存后台补丁守护开关失败: " + ex.Message);
            }
            if (_ctx.OnConfigApplied != null)
            {
                _ctx.OnConfigApplied(next);
            }
            _lblClientDetail.Text = enabled ? "后台自动补丁守护已启用" : "后台自动补丁守护已关闭";
            SetDetailTone(enabled ? DetailTone.SuccessDot : DetailTone.Muted);
        }

        private void OnDeployClick(object sender, EventArgs e)
        {
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(FindForm(), "未找到 Antigravity 客户端目录。", "无法部署", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Interlocked.CompareExchange(ref _busyDeploy, 1, 0) != 0)
            {
                return;
            }
            _btnDeploy.Enabled = false;
            _btnDeploy.Text = "部署中...";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                AntigravityDeployResult r;
                try
                {
                    r = _manager.DeployOrRepair(dir);
                }
                catch (Exception ex)
                {
                    r = new AntigravityDeployResult();
                    r.Ok = false;
                    r.Reason = "exception";
                    r.Error = ex.Message;
                }
                finally
                {
                    Interlocked.Exchange(ref _busyDeploy, 0);
                }
                Post(delegate
                {
                    _btnDeploy.Enabled = true;
                    _btnDeploy.Text = "一键修复/部署";
                    if (r.Ok)
                    {
                        if (r.Restored.Count > 0)
                        {
                            MarkPendingRestart();
                            _lblClientDetail.Text = "已恢复: " + string.Join(", ", r.Restored.ToArray()) + "（需重启客户端生效）";
                            SetDetailTone(DetailTone.Warning);
                            AppLogger.Info("AGP", "手动部署已恢复: " + string.Join(", ", r.Restored.ToArray()));
                        }
                        else
                        {
                            _lblClientDetail.Text = "补丁已完整，无需修复";
                            SetDetailTone(DetailTone.Success);
                        }
                        RefreshStatusAsync(false);
                    }
                    else
                    {
                        string msg = "部署失败: " + DescribeDeployReason(r.Reason) +
                            (string.IsNullOrEmpty(r.Error) ? string.Empty : "（" + r.Error + "）");
                        _lblClientDetail.Text = msg;
                        SetDetailTone(DetailTone.Danger);
                        AppLogger.Error("AGP", msg);
                    }
                });
            });
        }

        private void OnUpdateDllClick(object sender, EventArgs e)
        {
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(FindForm(), "未找到 Antigravity 客户端目录。", "无法更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Interlocked.CompareExchange(ref _busyUpdate, 1, 0) != 0)
            {
                return;
            }
            _btnUpdateDll.Enabled = false;
            _btnUpdateDll.Text = "更新中...";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                AntigravityUpdateResult r;
                try
                {
                    r = _manager.UpdateDll(dir);
                }
                catch (Exception ex)
                {
                    r = new AntigravityUpdateResult();
                    r.Ok = false;
                    r.Reason = "exception";
                    r.Error = ex.Message;
                }
                finally
                {
                    Interlocked.Exchange(ref _busyUpdate, 0);
                }
                Post(delegate
                {
                    _btnUpdateDll.Enabled = true;
                    _btnUpdateDll.Text = "更新 DLL";
                    if (r.Ok)
                    {
                        if (r.Changed)
                        {
                            MarkPendingRestart();
                            _lblClientDetail.Text = "version.dll 已更新" +
                                (string.IsNullOrEmpty(r.BackupPath) ? string.Empty : "（旧文件已备份）") +
                                "，需重启客户端生效";
                            SetDetailTone(DetailTone.Warning);
                            AppLogger.Info("AGP", "version.dll 已手动更新: " + dir);
                        }
                        else
                        {
                            _lblClientDetail.Text = "version.dll 已是最新，无需更新";
                            SetDetailTone(DetailTone.Success);
                        }
                        RefreshStatusAsync(false);
                    }
                    else
                    {
                        string msg = "更新失败: " + DescribeDeployReason(r.Reason) +
                            (string.IsNullOrEmpty(r.Error) ? string.Empty : "（" + r.Error + "）");
                        _lblClientDetail.Text = msg;
                        SetDetailTone(DetailTone.Danger);
                        AppLogger.Error("AGP", msg);
                    }
                });
            });
        }

        private void OnRestartClick(object sender, EventArgs e)
        {
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _busyRestart, 1, 0) != 0)
            {
                return;
            }
            _btnRestart.Enabled = false;
            _btnRestart.Text = "重启中...";
            _lblClientDetail.Text = "正在关闭客户端并等待退出（最长 30 秒）...";
            SetDetailTone(DetailTone.Attention);
            _manager.RestartClientAsync(dir, delegate(bool ok, string error)
            {
                Interlocked.Exchange(ref _busyRestart, 0);
                Post(delegate
                {
                    _btnRestart.Enabled = true;
                    _btnRestart.Text = "重启客户端";
                    if (ok)
                    {
                        ClearPendingRestart();
                        _lblClientDetail.Text = "客户端已重新启动";
                        SetDetailTone(DetailTone.Success);
                        AppLogger.Info("AGP", "已重启 Antigravity 客户端");
                        RefreshStatusAsync(false);
                    }
                    else
                    {
                        _lblClientDetail.Text = "重启失败: " + (error != null ? error : "未知错误");
                        SetDetailTone(DetailTone.Danger);
                    }
                });
            });
        }

        private void OnOpenConfigClick(object sender, EventArgs e)
        {
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                return;
            }
            string path = Path.Combine(dir, AntigravityPaths.ConfigFileName);
            if (!File.Exists(path))
            {
                MessageBox.Show(FindForm(), "config.json 不存在，请先点击「一键修复/部署」或「创建默认配置」。", "无法打开", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            OpenPath(path);
        }

        private void OnOpenLogClick(object sender, EventArgs e)
        {
            if (_ctx.OpenLogViewer != null)
            {
                _ctx.OpenLogViewer();
            }
        }

        private static void OpenPath(string path)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = path;
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法打开: " + path + "\n" + ex.Message, "打开失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string DescribeDeployReason(string reason)
        {
            if (reason == "noClientDir") return "未找到客户端目录";
            if (reason == "noDllSource") return "内置 version.dll 不可用";
            if (reason == "noConfigSource") return "没有可用的 config.json";
            if (reason == "archMismatch") return "version.dll 与客户端架构不一致";
            if (reason == "io") return "写入客户端目录失败（权限不足或文件被占用）";
            return string.IsNullOrEmpty(reason) ? "未知原因" : reason;
        }

        // ------------------------------------------------------------------ proxy card
        private void LoadProxyForm(AntigravityProxySettings ps)
        {
            if (ps == null)
            {
                return;
            }
            bool wasSuppressed = _suppressEvents;
            _suppressEvents = true;
            try
            {
                _txtHost.Text = string.IsNullOrEmpty(ps.Host) ? "127.0.0.1" : ps.Host;
                _txtPort.Text = ps.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                _segType.SelectedIndex = AntigravityConfigStore.NormalizeProxyType(ps.Type) == "http" ? 1 : 0;
                _txtUser.Text = ps.Username != null ? ps.Username : string.Empty;
                _txtPass.Text = ps.Password != null ? ps.Password : string.Empty;
            }
            finally
            {
                _suppressEvents = wasSuppressed;
            }
            UpdatePortHint();
        }

        private void OnTypeSegmentChanged(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            UpdatePortHint();
        }

        private void OnProxyFormChanged(object sender, EventArgs e)
        {
            if (_suppressEvents)
            {
                return;
            }
            UpdatePortHint();
        }

        private void UpdatePortHint()
        {
            string host;
            int port;
            string type;
            string err;
            if (TryReadForm(out host, out port, out type, out err))
            {
                if (port == 0)
                {
                    _lblPortNote.Text = "端口为 0：代理已禁用。保存后需重启客户端生效。";
                    _lblPortNote.ForeColor = IosTheme.TextTertiary;
                }
                else
                {
                    _lblPortNote.Text = "将使用 " + host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                        " (" + (type == "http" ? "HTTP" : "SOCKS5") + ")。保存后需重启客户端生效。";
                    _lblPortNote.ForeColor = IosTheme.TextSecondary;
                }
            }
            else
            {
                _lblPortNote.Text = err;
                _lblPortNote.ForeColor = IosTheme.RedText;
            }
        }

        private bool TryReadForm(out string host, out int port, out string type, out string error)
        {
            error = null;
            host = _txtHost.Text != null ? _txtHost.Text.Trim() : string.Empty;
            type = _segType.SelectedIndex == 1 ? "http" : "socks5";
            port = 0;
            if (host.Length == 0)
            {
                error = "代理地址不能为空";
                return false;
            }
            string portText = _txtPort.Text != null ? _txtPort.Text.Trim() : string.Empty;
            if (portText.Length == 0)
            {
                error = "端口不能为空（0 表示禁用代理）";
                return false;
            }
            if (!int.TryParse(portText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out port))
            {
                error = "端口必须是 0-65535 的整数";
                return false;
            }
            if (port < 0 || port > 65535)
            {
                error = "端口需在 0-65535 之间（0 表示禁用代理）";
                return false;
            }
            return true;
        }

        private void OnShowPasswordClick(object sender, EventArgs e)
        {
            _passwordVisible = !_passwordVisible;
            _txtPass.UseSystemPasswordChar = !_passwordVisible;
            _btnShowPass.Text = _passwordVisible ? "隐藏" : "显示";
        }

        private void OnTestClick(object sender, EventArgs e)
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
            if (port == 0)
            {
                _lblTestResult.Text = "代理已禁用（端口为 0）";
                _lblTestResult.ForeColor = IosTheme.TextSecondary;
                return;
            }
            if (Interlocked.CompareExchange(ref _busyTest, 1, 0) != 0)
            {
                return;
            }
            string user = _txtUser.Text;
            string pass = _txtPass.Text;
            _btnTest.Enabled = false;
            _btnTest.Text = "测试中...";
            _lblTestResult.Text = "正在测试 " + host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ...";
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                ProxyProbeResult r;
                try
                {
                    r = ProxyProber.Probe(host, port, type, user, pass, ProxyProber.DefaultTimeoutMs);
                }
                catch (Exception ex)
                {
                    r = new ProxyProbeResult();
                    r.Ok = false;
                    r.Stage = "error";
                    r.Message = ex.Message;
                }
                finally
                {
                    Interlocked.Exchange(ref _busyTest, 0);
                }
                Post(delegate
                {
                    _btnTest.Enabled = true;
                    _btnTest.Text = "测试连接";
                    if (r.Ok)
                    {
                        _lblTestResult.Text = "连接正常 · " + r.LatencyMs.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";
                        _lblTestResult.ForeColor = IosTheme.GreenText;
                    }
                    else
                    {
                        _lblTestResult.Text = "连接失败 (" + DescribeProbeStage(r.Stage) + "): " + r.Message;
                        _lblTestResult.ForeColor = IosTheme.RedText;
                    }
                });
            });
        }

        private static string DescribeProbeStage(string stage)
        {
            if (stage == "config") return "配置";
            if (stage == "tcp") return "TCP";
            if (stage == "handshake") return "握手";
            if (stage == "auth") return "认证";
            if (stage == "tunnel") return "隧道";
            return "未知";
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
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(FindForm(), "未找到 Antigravity 客户端目录。", "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            AntigravityConfigStore store = new AntigravityConfigStore(dir);
            string user = _txtUser.Text != null ? _txtUser.Text.Trim() : string.Empty;
            string pass = _txtPass.Text != null ? _txtPass.Text : string.Empty;
            string saveErr;
            if (!store.SaveProxy(host, port, type, user, pass, out saveErr))
            {
                _lblTestResult.Text = "保存失败: " + saveErr;
                _lblTestResult.ForeColor = IosTheme.RedText;
                AppLogger.Error("AGP", "保存代理配置失败: " + saveErr);
                return;
            }

            AntigravityProxySettings saved = store.Read();
            _loadedSettings = saved;
            bool running = false;
            if (_lastStatus != null)
            {
                running = _lastStatus.RunningPid > 0;
            }
            if (running)
            {
                MarkPendingRestart();
                _lblTestResult.Text = "已保存，重启客户端后生效";
                _lblTestResult.ForeColor = IosTheme.OrangeText;
            }
            else
            {
                _lblTestResult.Text = "已保存";
                _lblTestResult.ForeColor = IosTheme.GreenText;
            }
            SetButtonStyle(_btnCreateDefault, IosButtonStyle.Secondary);
            AppLogger.Info("AGP", "代理配置已保存: " + type + " " + host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (_ctx.OnProxyPortChanged != null)
            {
                _ctx.OnProxyPortChanged(port);
            }
            RefreshStatusAsync(false);
        }

        private void OnRevertClick(object sender, EventArgs e)
        {
            if (_loadedSettings == null)
            {
                return;
            }
            LoadProxyForm(_loadedSettings);
            _lblTestResult.Text = "已还原为已保存的配置";
            _lblTestResult.ForeColor = IosTheme.TextSecondary;
        }

        private void OnCreateDefaultClick(object sender, EventArgs e)
        {
            string dir = ResolveDir();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(FindForm(), "未找到 Antigravity 客户端目录。", "无法创建", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            AntigravityConfigStore store = new AntigravityConfigStore(dir);
            string err;
            if (!store.CreateDefault(out err))
            {
                _lblTestResult.Text = "创建默认配置失败: " + err;
                _lblTestResult.ForeColor = IosTheme.RedText;
                return;
            }
            AppLogger.Info("AGP", "已创建默认 config.json: " + dir);
            RefreshStatusAsync(true);
            _lblTestResult.Text = "已创建默认 config.json";
            _lblTestResult.ForeColor = IosTheme.GreenText;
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
                    AppLogger.Warn("AGP", "扫描本机代理失败: " + ex.Message);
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
                    _lblScanStatus.Text = "发现 " + list.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 个可用代理，点击填入表单（不会自动保存）：";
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
            chip.Text = c.Host + ":" + c.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " · " + typeText + " · " + sourceText +
                " · " + c.LatencyMs.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms";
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
                    _txtPort.Text = cand.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
            if (!Visible || !_featureEnabled)
            {
                _statusTimer.Stop();
            }
            else if (!_statusTimer.Enabled)
            {
                // Activation is driven by ActivatePanel(); starting the timer here only
                // covers the case where the panel becomes visible without an explicit call.
                _statusTimer.Start();
            }
        }

        private void OnStatusTimerTick(object sender, EventArgs e)
        {
            if (!Visible || IsDisposed || !_featureEnabled)
            {
                return;
            }
            RefreshStatusAsync(false);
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
            ApplyLabelTheme(_lblClientDir, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblTypeCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblHostCaption, IosTheme.TextSecondary, IosTheme.CardBg);
            ApplyLabelTheme(_lblPortCaption, IosTheme.TextSecondary, IosTheme.CardBg);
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
            _authFlow.BackColor = IosTheme.CardBg;
            _proxyActionFlow.BackColor = IosTheme.CardBg;
            _scanTopFlow.BackColor = IosTheme.CardBg;
            _scanFlow.BackColor = IosTheme.CardBg;

            _txtHost.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtPort.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtUser.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);
            _txtPass.ApplyTheme(IosTheme.CardBg, IosTheme.InputWhiteBg);

            _badgeRestart.PillBackColor = IosTheme.OrangeSoft;
            _badgeRestart.PillForeColor = IosTheme.OrangeText;

            _lblClientDetail.BackColor = Color.Transparent;

            // Badge pills and the detail label hold concrete Color values captured from the
            // previous theme. Re-derive them from the last status so a light/dark switch is
            // reflected immediately, without touching user-entered proxy form values.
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
                try
                {
                    IosTheme.ThemeChanged -= OnThemeChanged;
                }
                catch
                {
                }
                try
                {
                    _statusTimer.Stop();
                    _statusTimer.Dispose();
                }
                catch
                {
                }
                try
                {
                    _toolTip.Dispose();
                }
                catch
                {
                }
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
