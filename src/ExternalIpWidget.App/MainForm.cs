using System.Net.NetworkInformation;
using ExternalIpWidget.Core;
using Microsoft.Win32;

namespace ExternalIpWidget;

public sealed class MainForm : Form
{
    private const int RetryAfterErrorMs = 30_000;

    private readonly OptionalEnvironmentProxy _environmentProxy;
    private readonly HttpClient _http;
    private readonly PublicIpLookup _lookup;
    private readonly GeoIpLookup _geo;
    private readonly WidgetSettings _settings = SettingsStore.Load();
    private readonly Icon _icon = WidgetIcon.Create();
    private readonly NotifyIcon _tray = new();
    private readonly ToolTip _toolTip = new();
    private readonly System.Windows.Forms.Timer _refreshTimer = new();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 400 };
    // Смена сети приходит пачкой событий: адаптер VPN поднимается, получает адрес, меняется маршрут.
    // Проверяем один раз, когда всё успокоится.
    private readonly System.Windows.Forms.Timer _networkTimer = new() { Interval = 3000 };
    // Сервис обычно двигают на несколько позиций подряд: проверяем один раз, когда щелчки закончились.
    private readonly System.Windows.Forms.Timer _orderTimer = new() { Interval = 700 };
    private readonly Font _ipFontLarge;
    private readonly Font _ipFontCompact;
    private readonly Font _eyebrowFont;
    private readonly Font _geoFont;

    private readonly Label _ipLabel;
    private readonly Label _geoLabel;
    private readonly Label _sourceLabel;
    private readonly Label _status;
    private readonly Label _versionLabel;
    private readonly Label _copyrightLabel;
    private readonly LinkLabel _repoLink;
    private readonly Label _proxyReference;
    private readonly Button _refreshButton;
    private readonly Button _copyButton;
    private readonly Button _logButton;
    private readonly CheckBox _alwaysOnTop;
    private readonly CheckBox _showOnTaskbar;
    private readonly CheckBox _taskbarTwoLines;
    private readonly ComboBox _taskbarFontSize;
    private readonly FlowLayoutPanel _taskbarRow;
    private readonly CheckBox _startWithWindows;
    private readonly ComboBox _proxyMode;
    private readonly TextBox _customProxy;
    private readonly FlowLayoutPanel _customProxyRow;
    private readonly Label _customProxyHint;
    private readonly Button _orderButton;
    private readonly RequestLogForm _log = new();
    private readonly ServiceOrderForm _serviceOrder;
    private readonly TaskbarIpBand _taskbarBand;
    private readonly NumericUpDown _interval;

    private CancellationTokenSource? _lookupCts;
    private int _generation;
    private bool _busy;
    private bool _loading = true;
    private bool _ready;
    private bool _hiding;
    private bool _exitRequested;
    private uint _showMessage;
    private string? _currentAddress;
    private GeoIpInfo? _geoInfo;
    // Порядок GeoIP поменяли: место того же адреса нужно спросить заново, уже в новом порядке.
    private bool _geoStale;
    private string? _appliedCustomProxy;
    private string? _refreshReason;

    public MainForm()
    {
        _settings.Normalize();
        _environmentProxy = new OptionalEnvironmentProxy
        {
            Mode = _settings.ProxyMode,
            CustomProxy = _settings.CustomProxy,
        };
        _http = PublicIpLookup.CreateHttpClient(_environmentProxy, AppVersion());
        _lookup = new PublicIpLookup(
            _http,
            ProviderOrder.Arrange(_settings.PublicIpOrder, PublicIpLookup.DefaultProviders),
            environmentProxy: _environmentProxy);
        _geo = new GeoIpLookup(_http, ProviderOrder.Arrange(_settings.GeoIpOrder, GeoIpLookup.DefaultProviders));
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = CreateUiFont("Segoe UI", 9.75f, FontStyle.Regular);
        _ipFontLarge = CreateUiFont(Font.FontFamily.Name, 22f, FontStyle.Bold);
        _ipFontCompact = CreateUiFont(Font.FontFamily.Name, 13f, FontStyle.Bold);
        _eyebrowFont = CreateUiFont(Font.FontFamily.Name, 8.5f, FontStyle.Bold);
        _geoFont = CreateUiFont(Font.FontFamily.Name, 11f, FontStyle.Regular);

        Text = WindowTitle();
        BackColor = Color.FromArgb(244, 247, 251);
        ForeColor = Color.FromArgb(15, 23, 42);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        Icon = _icon;
        KeyPreview = true;

        _ipLabel = new Label
        {
            Text = "…",
            Font = _ipFontLarge,
            AutoSize = true,
            ForeColor = Color.FromArgb(15, 23, 42),
            BackColor = Color.White,
            Margin = new Padding(0, 2, 0, 0),
            Padding = new Padding(6, 2, 6, 2),
            MaximumSize = new Size(400, 0),
        };
        _geoLabel = new Label
        {
            Text = "Определение местоположения…",
            Font = _geoFont,
            AutoSize = true,
            MaximumSize = new Size(400, 0),
            ForeColor = Color.FromArgb(15, 23, 42),
            Margin = new Padding(0, 6, 0, 0),
        };
        _sourceLabel = new Label
        {
            Text = "Запрос к внешнему сервису…",
            AutoSize = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Margin = new Padding(0, 4, 0, 0),
        };
        _status = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(100, 116, 139),
            Margin = new Padding(0, 10, 0, 0),
            Text = "Ожидание ответа сервиса",
        };
        _versionLabel = new Label
        {
            Text = "Версия " + AppVersion(),
            AutoSize = true,
            ForeColor = Color.FromArgb(148, 163, 184),
            Margin = new Padding(0, 8, 0, 0),
        };
        _copyrightLabel = new Label
        {
            Text = "(C) Владимир Гуменников",
            AutoSize = true,
            ForeColor = Color.FromArgb(148, 163, 184),
            Margin = new Padding(0, 2, 0, 0),
        };
        _repoLink = new LinkLabel
        {
            Text = "github.com/vovainfo/ExternalIP",
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 0),
            LinkColor = Color.FromArgb(37, 99, 235),
            ActiveLinkColor = Color.FromArgb(29, 78, 216),
            LinkBehavior = LinkBehavior.HoverUnderline,
        };
        _repoLink.LinkClicked += (_, _) => OpenRepository();
        _refreshButton = CreateButton("Обновить", "Обновление…", primary: true);
        _copyButton = CreateButton("Копировать", "Скопировано", primary: false);
        _copyButton.Enabled = false;
        _logButton = CreateButton("Журнал запросов", "Журнал запросов", primary: false);
        _logButton.Margin = Padding.Empty;
        _alwaysOnTop = new CheckBox
        {
            Text = "Поверх всех окон",
            AutoSize = true,
            Margin = new Padding(0, 6, 16, 0),
        };
        _showOnTaskbar = new CheckBox
        {
            Text = "На панели задач",
            AutoSize = true,
            Margin = new Padding(0, 6, 16, 0),
        };
        _taskbarTwoLines = new CheckBox
        {
            Text = "Две строки",
            AutoSize = true,
            Margin = new Padding(0, 6, 16, 0),
        };
        _taskbarFontSize = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 72,
            Margin = new Padding(0, 4, 0, 0),
        };
        _taskbarFontSize.Items.Add("Авто");
        for (var px = TaskbarLabelStyle.MinimumCustomFontPx; px <= TaskbarLabelStyle.MaximumCustomFontPx; px++)
            _taskbarFontSize.Items.Add(px.ToString());
        _startWithWindows = new CheckBox
        {
            Text = "Запускать с Windows",
            AutoSize = true,
            Margin = new Padding(0, 6, 16, 0),
        };
        _proxyMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 320,
            Margin = new Padding(0, 4, 0, 0),
        };
        _proxyMode.Items.AddRange(["Без прокси", "Переменная окружения HTTP_PROXY", "Системный прокси", "Заданный прокси"]);
        _proxyReference = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(436, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 6, 0, 0),
            Visible = false,
        };
        _customProxy = new TextBox
        {
            Width = 280,
            Margin = new Padding(0, 4, 0, 0),
        };
        _customProxyRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Visible = false,
            Margin = new Padding(0, 6, 0, 0),
        };
        _customProxyRow.Controls.Add(new Label
        {
            Text = "Адрес",
            AutoSize = true,
            Margin = new Padding(0, 8, 8, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
        });
        _customProxyRow.Controls.Add(_customProxy);
        _customProxyHint = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(436, 0),
            ForeColor = Color.FromArgb(100, 116, 139),
            Margin = new Padding(0, 4, 0, 0),
            Visible = false,
            Text = "Формат: хост:порт или http://хост:порт. Например, 127.0.0.1:8080.",
        };
        _interval = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 120,
            Width = 64,
            Margin = new Padding(0, 4, 6, 0),
            TextAlign = HorizontalAlignment.Center,
        };
        _orderButton = CreateButton("Порядок опроса", "Порядок опроса", primary: false);
        _orderButton.Margin = new Padding(0, 10, 0, 0);
        _serviceOrder = new ServiceOrderForm(
            ProviderOrder.Names(null, PublicIpLookup.DefaultProviders),
            ProviderOrder.Names(null, GeoIpLookup.DefaultProviders),
            ApplyServiceOrder);

        var card = new FlowLayoutPanel
        {
            BackColor = Color.White,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16, 14, 16, 14),
            Margin = new Padding(0, 0, 0, 4),
            MinimumSize = new Size(436, 0),
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        card.Controls.Add(Eyebrow());
        card.Controls.Add(_ipLabel);
        card.Controls.Add(_geoLabel);
        card.Controls.Add(_sourceLabel);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 12, 0, 0),
        };
        buttons.Controls.Add(_refreshButton);
        buttons.Controls.Add(_copyButton);
        buttons.Controls.Add(_logButton);

        var options = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            MaximumSize = new Size(436, 0),
            Margin = new Padding(0, 8, 0, 0),
        };
        options.Controls.Add(_alwaysOnTop);
        options.Controls.Add(_startWithWindows);
        options.SetFlowBreak(_startWithWindows, true);
        options.Controls.Add(new Label
        {
            Text = "Интервал, мин",
            AutoSize = true,
            Margin = new Padding(0, 8, 8, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
        });
        options.Controls.Add(_interval);

        // Настройки плашки стоят под своей галкой с отступом и выключаются вместе с ней.
        _taskbarRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(20, 0, 0, 0),
        };
        _taskbarRow.Controls.Add(_taskbarTwoLines);
        _taskbarRow.Controls.Add(new Label
        {
            Text = "Размер шрифта",
            AutoSize = true,
            Margin = new Padding(0, 8, 8, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
        });
        _taskbarRow.Controls.Add(_taskbarFontSize);

        var taskbarBlock = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 0),
        };
        taskbarBlock.Controls.Add(_showOnTaskbar);
        taskbarBlock.Controls.Add(_taskbarRow);

        var proxyBlock = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            MaximumSize = new Size(436, 0),
            Margin = new Padding(0, 8, 0, 0),
        };
        var proxyRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0),
        };
        proxyRow.Controls.Add(new Label
        {
            Text = "Прокси",
            AutoSize = true,
            Margin = new Padding(0, 8, 8, 0),
            ForeColor = Color.FromArgb(71, 85, 105),
        });
        proxyRow.Controls.Add(_proxyMode);
        proxyBlock.Controls.Add(proxyRow);
        proxyBlock.Controls.Add(_proxyReference);
        proxyBlock.Controls.Add(_customProxyRow);
        proxyBlock.Controls.Add(_customProxyHint);

        var root = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(16, 14, 16, 14),
        };
        root.Controls.Add(card);
        root.Controls.Add(buttons);
        root.Controls.Add(options);
        root.Controls.Add(taskbarBlock);
        root.Controls.Add(proxyBlock);
        root.Controls.Add(_orderButton);
        root.Controls.Add(_status);
        root.Controls.Add(_versionLabel);
        root.Controls.Add(_copyrightLabel);
        root.Controls.Add(_repoLink);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Controls.Add(root);
        MinimumSize = new Size(420, 220);
        ResumeLayout(true);

        _toolTip.SetToolTip(_ipLabel, "Адрес, который видит внешний сервис.");
        _toolTip.SetToolTip(_geoLabel, "Приблизительное местоположение внешнего IP по базе GeoIP. Это не координаты компьютера.");
        _toolTip.SetToolTip(_alwaysOnTop, "Держать окно виджета поверх остальных.");
        _toolTip.SetToolTip(_showOnTaskbar, "Показывать внешний IP на панели задач, слева от часов. Плашку можно перетащить.");
        _toolTip.SetToolTip(_taskbarTwoLines, "Показывать IP на панели задач в две строки. Если снять флажок, адрес будет в одну строку.");
        _toolTip.SetToolTip(_taskbarFontSize, "Размер шрифта IP на панели задач в пикселях. «Авто» подбирает его по высоте панели.");
        _toolTip.SetToolTip(_startWithWindows, "Добавить ярлык в папку автозагрузки Windows.");
        _toolTip.SetToolTip(_proxyMode, "Как виджет подключается к сервисам при проверке адреса.");
        _toolTip.SetToolTip(_customProxy, "Хост и порт: 127.0.0.1:8080 или http://хост:порт.");
        _toolTip.SetToolTip(_interval, "Как часто снова спрашивать внешний сервис.");
        _toolTip.SetToolTip(_logButton, "Открыть журнал последнего запроса: прокси, DNS, подключение и ответ сервиса.");
        _toolTip.SetToolTip(_orderButton, "В каком порядке спрашивать сервисы внешнего IP и GeoIP.");

        _taskbarBand = new TaskbarIpBand(
            ShowFromTray,
            BeginRefresh,
            BeginCopy,
            () => _showOnTaskbar.Checked = false,
            RequestExit,
            nudge =>
            {
                _settings.TaskbarNudge = nudge;
                ScheduleSave();
            },
            _settings.TaskbarNudge);
        ConfigureTray();
        BindActions();
        ApplySettings();
        _loading = false;
        _ready = true;

        _refreshTimer.Tick += (_, _) =>
        {
            if (!_busy)
                BeginRefresh();
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            TrySave();
        };
        _networkTimer.Tick += (_, _) =>
        {
            _networkTimer.Stop();
            BeginRefresh();
        };
        _orderTimer.Tick += (_, _) =>
        {
            _orderTimer.Stop();
            _refreshReason = "изменён порядок сервисов";
            BeginRefresh();
        };
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        ApplyInterval();

        Shown += (_, _) =>
        {
            EnsureOnScreen();
            BeginRefresh();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SingleInstance.Mark(Handle);
        _showMessage = SingleInstance.RegisterShowMessage();
    }

    protected override void WndProc(ref Message m)
    {
        const int wmSysCommand = 0x0112;
        const int scMinimize = 0xF020;

        // Скрываем окно до того, как Windows свернёт его в отдельную строку заголовка.
        if (m.Msg == wmSysCommand && (m.WParam & 0xFFF0) == scMinimize)
        {
            HideToTray();
            return;
        }

        if (_showMessage != 0 && m.Msg == (int)_showMessage)
        {
            ShowFromTray();
            return;
        }

        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        RememberLocation();
        TrySave();
        _log.ForceClose();
        _serviceOrder.ForceClose();
        base.OnFormClosing(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // При сворачивании без WM_SYSCOMMAND даём Windows завершить смену состояния.
        if (Visible && WindowState == FormWindowState.Minimized)
        {
            BeginInvoke(() =>
            {
                if (Visible && WindowState == FormWindowState.Minimized)
                    HideToTray();
            });
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.F5)
        {
            BeginRefresh();
            return true;
        }

        if (keyData == (Keys.Control | Keys.C) && ActiveControl is not TextBoxBase and not NumericUpDown)
        {
            BeginCopy();
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _lookupCts?.Cancel();
            _lookupCts?.Dispose();
            _refreshTimer.Dispose();
            _saveTimer.Dispose();
            _networkTimer.Dispose();
            _orderTimer.Dispose();
            _log.ForceClose();
            _log.Dispose();
            _serviceOrder.ForceClose();
            _serviceOrder.Dispose();
            _taskbarBand.Dispose();
            _tray.Visible = false;
            _tray.Icon = null;
            _tray.Dispose();
            Icon = null;
            _icon.Dispose();
            _http.Dispose();
            _toolTip.Dispose();
            _ipFontLarge.Dispose();
            _ipFontCompact.Dispose();
            _eyebrowFont.Dispose();
            _geoFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private Label Eyebrow()
    {
        return new Label
        {
            Text = "EXTERNAL IP",
            AutoSize = true,
            Font = _eyebrowFont,
            ForeColor = Color.FromArgb(37, 99, 235),
        };
    }

    private static Font CreateUiFont(string family, float size, FontStyle style)
    {
        try
        {
            return new Font(family, size, style, GraphicsUnit.Point);
        }
        catch (ArgumentException)
        {
            return new Font(FontFamily.GenericSansSerif, size, style, GraphicsUnit.Point);
        }
    }

    private Button CreateButton(string text, string widestText, bool primary)
    {
        const int height = 36;
        var button = new Button
        {
            Text = text,
            AutoSize = false,
            Font = Font,
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(12, 0, 12, 0),
            Margin = new Padding(0, 0, 8, 0),
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            UseCompatibleTextRendering = false,
        };
        button.FlatAppearance.BorderSize = 1;
        if (primary)
        {
            button.BackColor = Color.FromArgb(37, 99, 235);
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = Color.FromArgb(37, 99, 235);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(29, 78, 216);
        }
        else
        {
            button.BackColor = Color.White;
            button.ForeColor = Color.FromArgb(15, 23, 42);
            button.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(226, 232, 240);
        }

        // Плоская кнопка рисует текст с переносом в поле уже, чем ширина минус Padding: без запаса
        // длинная надпись уходит на вторую строку, а она обрезается по высоте кнопки.
        // MeasureText уже учитывает DPI экрана. До ResumeLayout все размеры заданы для 96 DPI.
        var textWidth = (int)Math.Ceiling(TextRenderer.MeasureText(widestText, button.Font).Width * 96d / DeviceDpi);
        var width = Math.Max(120, textWidth + button.Padding.Horizontal + 16);
        button.Size = new Size(width, height);
        button.MinimumSize = new Size(width, height);
        button.MaximumSize = new Size(width, height);
        return button;
    }

    private void ConfigureTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Показать", null, (_, _) => ShowFromTray());
        menu.Items.Add("Обновить", null, (_, _) => BeginRefresh());
        menu.Items.Add("Копировать IP", null, (_, _) => BeginCopy());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => RequestExit());

        _tray.Icon = _icon;
        _tray.Text = "External IP: определение…";
        _tray.Visible = true;
        _tray.ContextMenuStrip = menu;
        _tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ShowFromTray();
        };
    }

    private void BindActions()
    {
        _refreshButton.Click += (_, _) => BeginRefresh();
        _copyButton.Click += (_, _) => BeginCopy();
        _logButton.Click += (_, _) => _log.Present();
        _orderButton.Click += (_, _) => _serviceOrder.Present(TopMost);
        _alwaysOnTop.CheckedChanged += (_, _) =>
        {
            TopMost = _alwaysOnTop.Checked;
            if (_loading)
                return;
            _settings.AlwaysOnTop = _alwaysOnTop.Checked;
            ScheduleSave();
        };
        _showOnTaskbar.CheckedChanged += (_, _) =>
        {
            _taskbarBand.SetEnabled(_showOnTaskbar.Checked);
            _taskbarRow.Enabled = _showOnTaskbar.Checked;
            if (_loading)
                return;
            _settings.ShowOnTaskbar = _showOnTaskbar.Checked;
            ScheduleSave();
        };
        _taskbarTwoLines.CheckedChanged += (_, _) =>
        {
            ApplyTaskbarLayout();
            if (_loading)
                return;
            _settings.TaskbarTwoLines = _taskbarTwoLines.Checked;
            ScheduleSave();
        };
        _taskbarFontSize.SelectedIndexChanged += (_, _) =>
        {
            ApplyTaskbarLayout();
            if (_loading)
                return;
            _settings.TaskbarFontPx = SelectedTaskbarFontPx();
            ScheduleSave();
        };
        _startWithWindows.CheckedChanged += (_, _) => ToggleStartup();
        _proxyMode.SelectedIndexChanged += (_, _) =>
        {
            var mode = SelectedProxyMode();
            _environmentProxy.Mode = mode;
            UpdateProxyDetails();
            if (_loading)
                return;
            _settings.ProxyMode = mode;
            _settings.ProxyChoiceSaved = true;
            ScheduleSave();
            BeginRefresh();
        };
        _customProxy.TextChanged += (_, _) =>
        {
            _environmentProxy.CustomProxy = _customProxy.Text;
            if (_loading)
                return;
            _settings.CustomProxy = _customProxy.Text;
            ScheduleSave();
        };
        _customProxy.Leave += (_, _) => ApplyCustomProxy(refresh: true);
        _customProxy.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || SelectedProxyMode() != ProxyMode.Custom)
                return;
            e.SuppressKeyPress = true;
            ApplyCustomProxy(refresh: true);
        };
        _interval.ValueChanged += (_, _) =>
        {
            if (_loading)
                return;
            _settings.RefreshMinutes = (int)_interval.Value;
            ApplyInterval();
            ScheduleSave();
        };
        LocationChanged += (_, _) =>
        {
            if (!_ready || _hiding || WindowState != FormWindowState.Normal)
                return;
            RememberLocation();
            ScheduleSave();
        };
    }

    private void ApplySettings()
    {
        _alwaysOnTop.Checked = _settings.AlwaysOnTop;
        TopMost = _settings.AlwaysOnTop;
        _taskbarTwoLines.Checked = _settings.TaskbarTwoLines;
        _taskbarFontSize.SelectedIndex = TaskbarFontIndex(_settings.TaskbarFontPx);
        ApplyTaskbarLayout();
        _showOnTaskbar.Checked = _settings.ShowOnTaskbar;
        _taskbarRow.Enabled = _settings.ShowOnTaskbar;
        _customProxy.Text = _settings.CustomProxy;
        _environmentProxy.CustomProxy = _settings.CustomProxy;
        _appliedCustomProxy = _settings.CustomProxy.Trim();
        _environmentProxy.Mode = _settings.ProxyMode;
        _proxyMode.SelectedIndex = ProxyIndex(_settings.ProxyMode);
        UpdateProxyDetails();
        _serviceOrder.SetOrders(_settings.PublicIpOrder, _settings.GeoIpOrder);
        _interval.Value = Math.Clamp(_settings.RefreshMinutes, (int)_interval.Minimum, (int)_interval.Maximum);
        _startWithWindows.Checked = StartupShortcut.Exists();
        _settings.StartWithWindows = _startWithWindows.Checked;
        try
        {
            StartupShortcut.RetargetToCurrent();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Автозапуск останется на прежнем exe; работе виджета это не мешает.
        }

        if (_settings.WindowX is int x && _settings.WindowY is int y)
        {
            StartPosition = FormStartPosition.Manual;
            var window = new PixelRect(x, y, Math.Max(Width, MinimumSize.Width), Math.Max(Height, MinimumSize.Height));
            var placed = WindowPlacement.MoveIntoView(window, WorkAreas());
            Location = new Point(placed.X, placed.Y);
        }
    }

    private void ApplyServiceOrder(IReadOnlyList<string> publicIp, IReadOnlyList<string> geoIp)
    {
        var publicNames = ProviderOrder.Names(publicIp, PublicIpLookup.DefaultProviders);
        var geoNames = ProviderOrder.Names(geoIp, GeoIpLookup.DefaultProviders);
        var publicChanged = !publicNames.SequenceEqual(_settings.PublicIpOrder);
        var geoChanged = !geoNames.SequenceEqual(_settings.GeoIpOrder);
        if (!publicChanged && !geoChanged)
            return;

        _settings.PublicIpOrder = publicNames;
        _settings.GeoIpOrder = geoNames;
        _lookup.Providers = ProviderOrder.Arrange(publicNames, PublicIpLookup.DefaultProviders);
        _geo.Providers = ProviderOrder.Arrange(geoNames, GeoIpLookup.DefaultProviders);
        ScheduleSave();
        if (geoChanged)
            _geoStale = true;
        _orderTimer.Stop();
        _orderTimer.Start();
    }

    private void ApplyTaskbarLayout()
    {
        _taskbarBand.SetLayout(_taskbarTwoLines.Checked, SelectedTaskbarFontPx());
    }

    private int SelectedTaskbarFontPx()
    {
        return _taskbarFontSize.SelectedIndex <= 0
            ? TaskbarLabelStyle.AutoFontPx
            : TaskbarLabelStyle.MinimumCustomFontPx + _taskbarFontSize.SelectedIndex - 1;
    }

    private static int TaskbarFontIndex(int fontPx)
    {
        fontPx = TaskbarLabelStyle.NormalizeCustomFontPx(fontPx);
        return fontPx == TaskbarLabelStyle.AutoFontPx ? 0 : fontPx - TaskbarLabelStyle.MinimumCustomFontPx + 1;
    }

    private void ApplyInterval()
    {
        _refreshTimer.Stop();
        _refreshTimer.Interval = _settings.RefreshMinutes * 60 * 1000;
        _refreshTimer.Start();
    }

    /// <summary>Пока адрес не получен, спрашиваем чаще, чем по обычному интервалу.</summary>
    private void RetrySoon()
    {
        if (_settings.RefreshMinutes * 60 * 1000 <= RetryAfterErrorMs || _refreshTimer.Interval == RetryAfterErrorMs)
            return;
        _refreshTimer.Stop();
        _refreshTimer.Interval = RetryAfterErrorMs;
        _refreshTimer.Start();
    }

    // NetworkChange вызывает обработчики в потоке пула, поэтому переходим в поток окна.
    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(() => RefreshAfter("изменилась сеть"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
            return;
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke(() => RefreshAfter("компьютер вышел из сна"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void RefreshAfter(string reason)
    {
        if (IsDisposed || _exitRequested)
            return;
        _refreshReason = reason;
        _networkTimer.Stop();
        _networkTimer.Start();
    }

    private async void BeginRefresh()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            if (IsDisposed || ex is OperationCanceledException)
                return;
            AppendTrace(ex.GetType().Name + ": " + ex.Message);
            ShowStatus("Ошибка обновления: " + ex.Message, error: true);
        }
    }

    private async Task RefreshAsync()
    {
        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        _lookupCts = new CancellationTokenSource();
        var token = _lookupCts.Token;
        var generation = ++_generation;

        _busy = true;
        _refreshButton.Enabled = false;
        _refreshButton.Text = "Обновление…";
        if (_currentAddress is null)
            _sourceLabel.Text = "Запрос к внешнему сервису…";

        try
        {
            _log.Clear();
            if (_refreshReason is not null)
            {
                AppendTrace($"{DateTimeOffset.Now:HH:mm:ss.fff} проверка: {_refreshReason}");
                _refreshReason = null;
            }

            UpdateProxyDetails();
            if (SelectedProxyMode() == ProxyMode.Custom)
                _appliedCustomProxy = _customProxy.Text.Trim();
            var progress = new Progress<string>(name =>
            {
                if (generation != _generation || IsDisposed)
                    return;
                // Пока адреса нет, ход запроса виден в подписи источника. При повторной проверке
                // подпись не трогаем, иначе она мигает при каждом обновлении: прогресс идёт в строку статуса.
                if (_currentAddress is null)
                    _sourceLabel.Text = $"Запрос к {name}…";
                else
                    ShowStatus($"Запрос к {name}…", error: false);
            });
            var trace = new Progress<string>(line =>
            {
                if (generation == _generation && !IsDisposed)
                    AppendTrace(line);
            });
            var result = await _lookup.GetAsync(token, progress, trace);
            if (generation != _generation || IsDisposed)
                return;
            if (ShowResult(result, out var keepPlaceText))
                await ShowGeoAsync(result, generation, token, replacePlaceText: !keepPlaceText);
        }
        catch (OperationCanceledException) when (generation != _generation || token.IsCancellationRequested)
        {
        }
        catch (PublicIpLookupException ex) when (generation == _generation && !IsDisposed)
        {
            ShowLookupError(ex);
        }
        finally
        {
            if (generation == _generation && !IsDisposed)
            {
                _busy = false;
                _refreshButton.Enabled = true;
                _refreshButton.Text = "Обновить";
            }
        }
    }

    private bool ShowResult(PublicIpResult result, out bool keepPlaceText)
    {
        var addressChanged = !string.Equals(_currentAddress, result.Address, StringComparison.OrdinalIgnoreCase);
        var knownPlace = !GeoRefreshPolicy.ShouldQuery(_geoInfo, result.Address);
        var lookupGeo = !knownPlace || _geoStale;
        keepPlaceText = lookupGeo && _geoInfo is not null;
        _currentAddress = result.Address;
        if (!knownPlace)
            _geoInfo = null;

        if (_refreshTimer.Interval == RetryAfterErrorMs)
            ApplyInterval();
        ShowStatus($"Обновлено в {result.RetrievedAt.LocalDateTime:HH:mm:ss}", error: false);

        // Адрес тот же и место уже известно: GeoIP не запрашивается, а адрес, место и подсветка
        // остаются как были, чтобы окно не мигало при каждой проверке. Строка источника меняется,
        // только если адрес сообщил другой сервис (не ответил прежний или изменён порядок).
        if (!addressChanged && !lookupGeo && _geoInfo is not null)
        {
            ShowSource(result, _geoInfo);
            keepPlaceText = true;
            return false;
        }

        _ipLabel.Text = result.Address;
        if (addressChanged)
            ApplyAddressHighlight(false);
        _ipLabel.Font = result.Address.Length > 15 ? _ipFontCompact : _ipFontLarge;
        _copyButton.Enabled = true;
        Text = WindowTitle(result.Address);
        _taskbarBand.SetAddress(result.Address);

        if (!lookupGeo && _geoInfo is not null)
        {
            ShowGeo(result, _geoInfo);
            keepPlaceText = true;
            return false;
        }

        if (!keepPlaceText)
        {
            _geoLabel.Text = "Определение местоположения…";
            _geoLabel.ForeColor = Color.FromArgb(100, 116, 139);
        }

        if (addressChanged || !keepPlaceText)
        {
            _sourceLabel.Text = $"Источник: {result.ProviderName}";
            _toolTip.SetToolTip(_sourceLabel, result.ProviderUrl);
            SetTrayText("External IP: " + result.Address);
        }

        return true;
    }

    private async Task ShowGeoAsync(PublicIpResult result, int generation, CancellationToken token, bool replacePlaceText)
    {
        var progress = new Progress<string>(name =>
        {
            if (generation != _generation || IsDisposed)
                return;
            var line = $"Запрос к {name}…";
            if (replacePlaceText)
                _geoLabel.Text = line;
            else
                ShowStatus(line, error: false);
        });

        try
        {
            var geo = await _geo.LookupAsync(result.Address, token, progress);
            if (generation != _generation || IsDisposed)
                return;

            _geoStale = false;
            _geoInfo = geo;
            ShowGeo(result, geo);
            ShowStatus($"Обновлено в {result.RetrievedAt.LocalDateTime:HH:mm:ss}", error: false);
        }
        catch (OperationCanceledException) when (generation != _generation || token.IsCancellationRequested)
        {
        }
        catch (GeoIpLookupException ex) when (generation == _generation && !IsDisposed)
        {
            _geoStale = false;
            var details = ex.Attempts.Count == 0 ? ex.Message : string.Join(Environment.NewLine, ex.Attempts);
            // Повторный запрос того же адреса не удался: прежнее место (и красная подсветка) остаются в силе.
            if (_geoInfo is { } known && !GeoRefreshPolicy.ShouldQuery(known, result.Address))
            {
                ShowGeo(result, known);
                _toolTip.SetToolTip(_status, details);
                ShowStatus($"Обновлено в {result.RetrievedAt.LocalDateTime:HH:mm:ss}, GeoIP не ответил", error: false);
                return;
            }

            _geoInfo = null;
            _geoLabel.Text = "Местоположение не определено";
            _geoLabel.ForeColor = Color.FromArgb(100, 116, 139);
            _toolTip.SetToolTip(_geoLabel, details);
            ShowStatus($"Обновлено в {result.RetrievedAt.LocalDateTime:HH:mm:ss}", error: false);
        }
    }

    private void ShowGeo(PublicIpResult result, GeoIpInfo geo)
    {
        var place = geo.FormatPlace();
        if (_geoLabel.Text != place)
            _geoLabel.Text = place;
        _geoLabel.ForeColor = Color.FromArgb(15, 23, 42);
        ApplyAddressHighlight(geo.BelongsToRussia());
        _taskbarBand.SetRussia(geo.BelongsToRussia());
        _toolTip.SetToolTip(_geoLabel, geo.FormatDetails());
        ShowSource(result, geo);
        SetTrayText($"External IP: {result.Address} · {place}");
    }

    private void ShowSource(PublicIpResult result, GeoIpInfo geo)
    {
        var source = $"Источник: {result.ProviderName} · GeoIP: {geo.ProviderName}";
        if (_sourceLabel.Text != source)
            _sourceLabel.Text = source;
        _toolTip.SetToolTip(_sourceLabel, result.ProviderUrl + Environment.NewLine + geo.ProviderUrl);
    }

    private void ShowLookupError(PublicIpLookupException ex)
    {
        var details = ex.Attempts.Count == 0 ? ex.Message : string.Join(Environment.NewLine, ex.Attempts);
        _currentAddress = null;
        _geoInfo = null;
        _copyButton.Enabled = false;
        _ipLabel.Text = "Не удалось обновить адрес";
        _ipLabel.Font = _ipFontCompact;
        ApplyAddressHighlight(false);
        _sourceLabel.Text = ex.Attempts.Count == 0
            ? "Проверка не выполнена"
            : "Внешний сервис не ответил";
        _geoLabel.Text = "Местоположение не определено";
        _geoLabel.ForeColor = Color.FromArgb(100, 116, 139);
        Text = WindowTitle("Не удалось обновить адрес");
        SetTrayText("External IP: не удалось обновить адрес");
        _taskbarBand.SetRussia(false);
        _taskbarBand.SetAddress("Error");
        _toolTip.SetToolTip(_status, details);
        _toolTip.SetToolTip(_ipLabel, details);
        ShowStatus("Не удалось обновить адрес", error: true);
        // Без попыток значит, что неверно задан прокси: повтор ничего не даст, пока его не исправят.
        if (ex.Attempts.Count > 0)
            RetrySoon();
    }

    private async void BeginCopy()
    {
        if (string.IsNullOrEmpty(_currentAddress))
            return;

        try
        {
            Clipboard.SetText(_currentAddress);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowStatus("Не удалось скопировать адрес в буфер обмена.", error: true);
            return;
        }

        var caption = _copyButton.Text;
        _copyButton.Text = "Скопировано";
        try
        {
            await Task.Delay(1200);
        }
        finally
        {
            if (!IsDisposed)
                _copyButton.Text = caption;
        }
    }

    private void ToggleStartup()
    {
        if (_loading)
            return;

        try
        {
            StartupShortcut.SetEnabled(_startWithWindows.Checked);
            _settings.StartWithWindows = _startWithWindows.Checked;
            ScheduleSave();
        }
        catch (Exception ex)
        {
            _loading = true;
            _startWithWindows.Checked = StartupShortcut.Exists();
            _loading = false;
            ShowStatus("Не удалось изменить автозапуск: " + ex.Message, error: true);
        }
    }

    private void RequestExit()
    {
        _exitRequested = true;
        Close();
    }

    private void HideToTray()
    {
        if (_hiding || _exitRequested)
            return;

        _hiding = true;
        try
        {
            RememberLocation();
            Hide();
            if (!_settings.TrayHintShown)
            {
                _tray.ShowBalloonTip(
                    4000,
                    "External IP",
                    "Виджет свёрнут в трей. Чтобы закрыть его, выберите «Выход» в меню значка.",
                    ToolTipIcon.Info);
                _settings.TrayHintShown = true;
                TrySave();
            }
        }
        finally
        {
            _hiding = false;
        }
    }

    private void ShowFromTray()
    {
        // Свёрнутое системной командой окно восстанавливаем только после Show().
        Show();
        if (WindowState != FormWindowState.Normal)
            WindowState = FormWindowState.Normal;

        EnsureOnScreen();

        var stayOnTop = _settings.AlwaysOnTop;
        TopMost = true;
        Activate();
        BringToFront();
        TopMost = stayOnTop;
    }

    private void ApplyAddressHighlight(bool russia)
    {
        if (russia)
        {
            _ipLabel.BackColor = Color.FromArgb(204, 32, 32);
            _ipLabel.ForeColor = Color.White;
            return;
        }

        _ipLabel.BackColor = Color.White;
        _ipLabel.ForeColor = Color.FromArgb(15, 23, 42);
    }

    private void AppendTrace(string line)
    {
        if (IsDisposed)
            return;
        _log.AppendLine(line);
    }

    private ProxyMode SelectedProxyMode()
    {
        return ProxyIndexMode(_proxyMode.SelectedIndex);
    }

    private static int ProxyIndex(ProxyMode mode)
    {
        return mode switch
        {
            ProxyMode.Environment => 1,
            ProxyMode.System => 2,
            ProxyMode.Custom => 3,
            _ => 0,
        };
    }

    private static ProxyMode ProxyIndexMode(int index)
    {
        return index switch
        {
            1 => ProxyMode.Environment,
            2 => ProxyMode.System,
            3 => ProxyMode.Custom,
            _ => ProxyMode.None,
        };
    }

    private void ApplyCustomProxy(bool refresh)
    {
        if (_loading || IsDisposed || SelectedProxyMode() != ProxyMode.Custom)
            return;

        var text = _customProxy.Text.Trim();
        _environmentProxy.CustomProxy = text;
        _settings.CustomProxy = text;
        ScheduleSave();
        if (!refresh || string.Equals(text, _appliedCustomProxy, StringComparison.Ordinal))
            return;

        _appliedCustomProxy = text;
        BeginRefresh();
    }

    private void UpdateProxyDetails()
    {
        var mode = SelectedProxyMode();
        var showReference = mode is ProxyMode.Environment or ProxyMode.System;
        var custom = mode == ProxyMode.Custom;
        _customProxyRow.Visible = custom;
        _customProxyHint.Visible = custom;
        _proxyReference.Visible = showReference;
        if (!showReference)
            return;

        _proxyReference.Text = _environmentProxy.ReferenceText(new Uri("https://api.ipify.org/"));
    }

    private void OpenRepository()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/vovainfo/ExternalIP/")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowStatus("Не удалось открыть ссылку.", error: true);
        }
    }

    private static string AppVersion()
    {
        var informational = Application.ProductVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return "";
        var plus = informational.IndexOf('+');
        return plus >= 0 ? informational[..plus] : informational;
    }

    private static string WindowTitle(string? prefix = null)
    {
        var version = AppVersion();
        var name = string.IsNullOrEmpty(version) ? "External IP" : "External IP " + version;
        return string.IsNullOrEmpty(prefix) ? name : prefix + " — " + name;
    }

    private void ShowStatus(string text, bool error)
    {
        _status.Text = text;
        _status.ForeColor = error ? Color.FromArgb(185, 28, 28) : Color.FromArgb(100, 116, 139);
    }

    private void SetTrayText(string text)
    {
        _tray.Text = text.Length <= 63 ? text : text[..63];
    }

    private void RememberLocation()
    {
        if (!Visible || WindowState != FormWindowState.Normal)
            return;

        var window = CurrentRect();
        if (!WorkAreas().Any(area => WindowPlacement.HasUsefulOverlap(window, area)))
            return;

        _settings.WindowX = Location.X;
        _settings.WindowY = Location.Y;
    }

    private void EnsureOnScreen()
    {
        var placed = WindowPlacement.MoveIntoView(CurrentRect(), WorkAreas());
        if (placed.X == Location.X && placed.Y == Location.Y)
            return;

        StartPosition = FormStartPosition.Manual;
        Location = new Point(placed.X, placed.Y);
        if (!_ready || _hiding || !Visible || WindowState != FormWindowState.Normal)
            return;

        RememberLocation();
        ScheduleSave();
    }

    private PixelRect CurrentRect()
    {
        var width = Width > 0 ? Width : MinimumSize.Width;
        var height = Height > 0 ? Height : MinimumSize.Height;
        return new PixelRect(Location.X, Location.Y, width, height);
    }

    private static IReadOnlyList<PixelRect> WorkAreas()
    {
        var screens = Screen.AllScreens;
        if (screens.Length == 0)
            return [];

        // FromPoint создаёт новый объект Screen, поэтому сравнение только через Equals (по монитору).
        var current = Screen.FromPoint(Cursor.Position);
        return screens
            .OrderByDescending(screen => screen.Equals(current))
            .Select(screen =>
            {
                var area = screen.WorkingArea;
                return new PixelRect(area.X, area.Y, area.Width, area.Height);
            })
            .ToArray();
    }

    private void ScheduleSave()
    {
        if (!_ready)
            return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void TrySave()
    {
        try
        {
            SettingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus("Не удалось сохранить настройки.", error: true);
        }
    }

}
