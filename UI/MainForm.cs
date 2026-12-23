using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using WifiPrinterGuard.Models;
using WifiPrinterGuard.Services;

namespace WifiPrinterGuard.UI;

public class MainForm : Form
{
    private const uint MsgfltAllow = 1;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr pChangeFilterStruct);

    private readonly PrinterService _printerService;
    private readonly NetworkWatchdog _watchdog;
    private readonly ScannerService _scannerService;
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;

    private readonly Action<PrinterInfo?> _onStatusUpdated;
    private readonly Action<string, string, ToolTipIcon> _showBalloon;
    private readonly Action _exitApplication;

    private uint _wmShowDashboard;

    // Header banner
    private Label _lblTopWifiBanner = null!;
    private Label _lblTopAdminBadge = null!;

    // Monitor Tab controls
    private ComboBox _cmbPrinters = null!;
    private Button _btnRefreshPrinters = null!;
    private Label _lblPrinterStatus = null!;
    private Label _lblWifiStatus = null!;
    private Label _lblPortStatus = null!;
    private Button _btnFixOffline = null!;
    private Button _btnOptimizePort = null!;
    private Button _btnFindByMac = null!;
    private Button _btnCheckPorts = null!;
    private Button _btnRestartSpooler = null!;
    private Button _btnForceClearSpooler = null!;
    private Button _btnTestPrint = null!;
    private DataGridView _dgvJobs = null!;
    private Button _btnCancelJob = null!;
    private Button _btnClearAllJobs = null!;

    // Scanner Tab controls
    private ComboBox _cmbScanners = null!;
    private Button _btnRefreshScanners = null!;
    private Label _lblScannerCaps = null!;
    private ComboBox _cmbDpi = null!;
    private ComboBox _cmbColor = null!;
    private ComboBox _cmbSource = null!;
    private CheckBox _chkDuplex = null!;
    private CheckBox _chkManualMultiPage = null!;
    private ComboBox _cmbPaperSize = null!;
    private ComboBox _cmbFormat = null!;
    private ComboBox _cmbFileGrouping = null!;
    private TextBox _txtScanFolder = null!;
    private Button _btnBrowseFolder = null!;
    private Button _btnOpenFolder = null!;
    private Button _btnScanNow = null!;
    private Button _btnCancelScan = null!;
    private Button _btnOpenLastScan = null!;
    private Label _lblScanStatus = null!;
    private string? _lastScannedFile;
    private CancellationTokenSource? _scanCts;

    // Settings & Log Tab controls
    private Label _lblProfilePrinterTitle = null!;
    private TextBox _txtManualIp = null!;
    private TextBox _txtMacAddress = null!;
    private NumericUpDown _numInterval = null!;
    private CheckBox _chkAutoHeal = null!;
    private CheckBox _chkAutoTrackMac = null!;
    private CheckBox _chkAutoSyncPort = null!;
    private CheckBox _chkAutoSpooler = null!;
    private NumericUpDown _numStuckTimeout = null!;
    private CheckBox _chkTrayNotify = null!;
    private CheckBox _chkStartup = null!;
    private Button _btnSaveSettings = null!;
    private Label _lblAdminStatus = null!;
    private Button _btnInstallPermAdmin = null!;
    private Button _btnRemovePermAdmin = null!;
    private Button _btnOptimizeWifiPower = null!;
    private Button _btnOpenLogFile = null!;
    private TextBox _txtLog = null!;

    private TabControl _tabs = null!;
    private readonly System.Windows.Forms.Timer _monitorTimer;
    private bool _isRefreshing;
    private bool _isSyncingCombo;
    private PrinterHealthState _lastNotifiedState = PrinterHealthState.Unknown;
    private readonly Dictionary<uint, (DateTime FirstSeen, uint LastPages, string LastStatus)> _jobWatch = new();
    private DateTime _lastAutoSpoolerRestart = DateTime.MinValue;
    private DateTime _lastAutoMacSweep = DateTime.MinValue;
    private DateTime _lastWifiRefresh = DateTime.MinValue;
    private int _consecutivePingFailures;
    private WifiStatusInfo _cachedWifi = new();
    private List<PrinterInfo> _currentPrinters = [];
    private int _logLineCount;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool AllowExit { get; set; }

    public MainForm(
        PrinterService printerService,
        NetworkWatchdog watchdog,
        ScannerService scannerService,
        SettingsService settingsService,
        AppSettings settings,
        Action<PrinterInfo?> onStatusUpdated,
        Action<string, string, ToolTipIcon> showBalloon,
        Action exitApplication)
    {
        _printerService = printerService;
        _watchdog = watchdog;
        _scannerService = scannerService;
        _settingsService = settingsService;
        _settings = settings;
        _onStatusUpdated = onStatusUpdated;
        _showBalloon = showBalloon;
        _exitApplication = exitApplication;

        InitializeUi();
        LoadSettingsToUi();
        UpdateAdminStatusUi();

        _monitorTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Max(3, _settings.CheckIntervalSeconds) * 1000
        };
        _monitorTimer.Tick += async (_, _) => await RefreshMonitorAsync();
        _monitorTimer.Start();

        Shown += async (_, _) =>
        {
            await RefreshMonitorAsync();
            await RefreshScannersAsync();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _wmShowDashboard = Program.RegisterWindowMessage(Program.ShowWindowMessageName);
        if (_wmShowDashboard != 0)
        {
            // Allow non-elevated second instance to wake elevated tray dashboard
            ChangeWindowMessageFilterEx(Handle, _wmShowDashboard, MsgfltAllow, IntPtr.Zero);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (_wmShowDashboard != 0 && m.Msg == (int)_wmShowDashboard)
        {
            ShowTab(0);
            return;
        }
        base.WndProc(ref m);
    }

    private void InitializeUi()
    {
        var adminTitle = AdminPrivilegeService.IsRunningAsAdmin() ? " [Administrator]" : string.Empty;
        Text = $"WiFi Printer & Scanner Guard v2.0{adminTitle}";
        Size = new Size(980, 700);
        MinimumSize = new Size(880, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.FromArgb(248, 250, 252);
        Icon = TrayIconFactory.CreateStatusIcon(PrinterHealthState.Ready);

        var outer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 2,
            ColumnCount = 1
        };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Top global status strip (WiFi + Admin Mode)
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            BackColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(12, 7, 12, 7),
            Margin = new Padding(0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));

        _lblTopWifiBanner = new Label
        {
            Text = L10n.T("WiFi: Memeriksa...", "WiFi: Checking..."),
            ForeColor = Color.FromArgb(226, 232, 240),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = new Font("Segoe UI Semibold", 9f)
        };
        _lblTopAdminBadge = new Label
        {
            Text = string.Empty,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Font = new Font("Segoe UI Semibold", 9f)
        };
        header.Controls.Add(_lblTopWifiBanner, 0, 0);
        header.Controls.Add(_lblTopAdminBadge, 1, 0);
        outer.Controls.Add(header, 0, 0);

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(14, 6)
        };

        _tabs.TabPages.Add(BuildMonitorTab());
        _tabs.TabPages.Add(BuildScannerTab());
        _tabs.TabPages.Add(BuildSettingsTab());

        outer.Controls.Add(_tabs, 0, 1);
        Controls.Add(outer);
    }

    private TabPage BuildMonitorTab()
    {
        var page = new TabPage(L10n.T("Monitor & Antrean Print", "Monitor & Print Queue"))
        {
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(12)
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 5,
            ColumnCount = 1
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Row 0: Printer selector
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 0, 0, 8)
        };
        topBar.Controls.Add(new Label
        {
            Text = L10n.T("Pilih Printer:", "Select Printer:"),
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 8, 0),
            Font = new Font("Segoe UI Semibold", 9.5f)
        });
        _cmbPrinters = new ComboBox
        {
            Width = 460,
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        _cmbPrinters.SelectedIndexChanged += async (_, _) =>
        {
            if (_isSyncingCombo) return;
            if (_cmbPrinters.SelectedItem is string selected)
            {
                _settings.SelectedPrinterName = selected;
                _consecutivePingFailures = 0;
                _settingsService.Save(_settings, updateStartupRegistry: false);
                LoadSelectedPrinterProfileToUi();
                await RefreshMonitorAsync();
            }
        };
        _btnRefreshPrinters = CreateButton("Refresh", Color.FromArgb(51, 65, 85), Color.White);
        _btnRefreshPrinters.Click += async (_, _) => await RefreshMonitorAsync();

        topBar.Controls.Add(_cmbPrinters);
        topBar.Controls.Add(_btnRefreshPrinters);
        root.Controls.Add(topBar, 0, 0);

        // Row 1: 3 Status Cards
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));

        _lblPrinterStatus = CreateStatusCard(cards, 0, L10n.T("Status Printer Windows", "Windows Printer Status"), L10n.T("Memuat...", "Loading..."));
        _lblWifiStatus = CreateStatusCard(cards, 1, L10n.T("Stabilitas WiFi & Ping", "WiFi & Ping Stability"), L10n.T("Memeriksa...", "Checking..."));
        _lblPortStatus = CreateStatusCard(cards, 2, L10n.T("Port & Auto-Track MAC", "Port & MAC Auto-Track"), L10n.T("Memeriksa...", "Checking..."));
        root.Controls.Add(cards, 0, 1);

        // Row 2: Action buttons
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        _btnFixOffline = CreateButton("Fix Offline / Reconnect", Color.FromArgb(22, 163, 74), Color.White);
        _btnFixOffline.Click += async (_, _) => await FixOfflineNowAsync();

        _btnOptimizePort = CreateButton(L10n.T("Optimalkan Port (TCP/IP)", "Optimize Port (TCP/IP)"), Color.FromArgb(37, 99, 235), Color.White);
        _btnOptimizePort.Click += async (_, _) => await OptimizePortAsync();

        _btnFindByMac = CreateButton(L10n.T("Cari IP (MAC/LAN)", "Find IP (MAC/LAN)"), Color.FromArgb(14, 116, 144), Color.White);
        _btnFindByMac.Click += async (_, _) => await FindPrinterByMacNowAsync();

        _btnCheckPorts = CreateButton(L10n.T("Cek Port Diagnostik", "Port Diagnostic"), Color.FromArgb(71, 85, 105), Color.White);
        _btnCheckPorts.Click += async (_, _) => await RunPortDiagnosticAsync();

        _btnRestartSpooler = CreateButton("Restart Spooler", Color.FromArgb(217, 119, 6), Color.White);
        _btnRestartSpooler.Click += async (_, _) => await RestartSpoolerWithUiAsync();

        _btnForceClearSpooler = CreateButton(L10n.T("Bersihkan Paksa Spooler", "Force Clear Spooler"), Color.FromArgb(180, 83, 9), Color.White);
        _btnForceClearSpooler.Click += async (_, _) => await ForceClearSpoolerWithUiAsync();

        _btnTestPrint = CreateButton("Test Print", Color.FromArgb(51, 65, 85), Color.White);
        _btnTestPrint.Click += (_, _) => SendTestPage();

        actions.Controls.AddRange([
            _btnFixOffline,
            _btnOptimizePort,
            _btnFindByMac,
            _btnCheckPorts,
            _btnRestartSpooler,
            _btnForceClearSpooler,
            _btnTestPrint
        ]);
        root.Controls.Add(actions, 0, 2);

        // Row 3: Print Queue DataGridView
        _dgvJobs = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            RowHeadersVisible = false
        };
        _dgvJobs.Columns.Add("JobId", "ID");
        _dgvJobs.Columns["JobId"]!.FillWeight = 10;
        _dgvJobs.Columns.Add("Document", L10n.T("Dokumen", "Document"));
        _dgvJobs.Columns["Document"]!.FillWeight = 34;
        _dgvJobs.Columns.Add("Owner", L10n.T("User", "Owner"));
        _dgvJobs.Columns["Owner"]!.FillWeight = 16;
        _dgvJobs.Columns.Add("Status", "Status");
        _dgvJobs.Columns["Status"]!.FillWeight = 18;
        _dgvJobs.Columns.Add("Pages", L10n.T("Halaman", "Pages"));
        _dgvJobs.Columns["Pages"]!.FillWeight = 10;
        _dgvJobs.Columns.Add("Size", L10n.T("Ukuran", "Size"));
        _dgvJobs.Columns["Size"]!.FillWeight = 12;
        root.Controls.Add(_dgvJobs, 0, 3);

        // Row 4: Queue actions
        var queueActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 0)
        };
        _btnCancelJob = CreateButton(L10n.T("Batalkan Job Terpilih", "Cancel Selected Job"), Color.FromArgb(220, 38, 38), Color.White);
        _btnCancelJob.Click += async (_, _) => await CancelSelectedJobAsync();

        _btnClearAllJobs = CreateButton(L10n.T("Bersihkan Semua Antrean", "Clear All Jobs"), Color.FromArgb(153, 27, 27), Color.White);
        _btnClearAllJobs.Click += async (_, _) => await ClearAllJobsAsync();

        queueActions.Controls.AddRange([_btnCancelJob, _btnClearAllJobs]);
        root.Controls.Add(queueActions, 0, 4);

        page.Controls.Add(root);
        return page;
    }

    private TabPage BuildScannerTab()
    {
        var page = new TabPage("WiFi Scanner")
        {
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(14),
            AutoScroll = true
        };

        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            Padding = new Padding(6)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        int row = 0;
        void AddRow(string labelText, Control control)
        {
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.Controls.Add(new Label
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 9, 8, 9),
                Font = new Font("Segoe UI Semibold", 9.5f)
            }, 0, row);
            control.Margin = new Padding(0, 5, 0, 5);
            panel.Controls.Add(control, 1, row);
            row++;
        }

        var scannerRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _cmbScanners = new ComboBox { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbScanners.SelectedIndexChanged += (_, _) => SyncScannerCapabilityControls();
        _btnRefreshScanners = CreateButton("Refresh Scanner", Color.FromArgb(51, 65, 85), Color.White);
        _btnRefreshScanners.Click += async (_, _) => await RefreshScannersAsync();
        scannerRow.Controls.AddRange([_cmbScanners, _btnRefreshScanners]);
        AddRow(L10n.T("Perangkat Scanner:", "Scanner Device:"), scannerRow);

        _lblScannerCaps = new Label
        {
            AutoSize = true,
            Text = L10n.T("Klik 'Refresh Scanner' untuk mendeteksi semua scanner WiFi (eSCL/AirScan) & Windows WIA.", "Click 'Refresh Scanner' to discover WiFi (eSCL/AirScan) & Windows WIA scanners."),
            ForeColor = Color.FromArgb(71, 85, 105),
            Font = new Font("Segoe UI", 8.5f)
        };
        AddRow(L10n.T("Kemampuan Scanner:", "Scanner Info:"), _lblScannerCaps);

        var sourcePanel = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        var sourceRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        _cmbSource = new ComboBox { Width = 355, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbSource.Items.AddRange([
            L10n.T("Otomatis (Tray Atas/ADF jika ada kertas, selain itu Kaca)", "Auto (Top ADF Tray if paper loaded, else Flatbed)"),
            L10n.T("Kaca / Flatbed (Manual Satu-Satu)", "Flatbed Glass (Manual One-by-One)"),
            L10n.T("Tray Atas / ADF (Tarik Banyak Kertas Otomatis)", "Top Feeder / ADF (Auto Multi-Sheet)")
        ]);
        _cmbSource.SelectedIndex = 0;
        _cmbSource.SelectedIndexChanged += (_, _) => SyncScannerCapabilityControls();

        _chkDuplex = new CheckBox
        {
            Text = L10n.T("Bolak-Balik (Duplex)", "Two-Sided (Duplex)"),
            AutoSize = true,
            Enabled = false,
            Margin = new Padding(10, 4, 0, 0)
        };
        sourceRow.Controls.AddRange([_cmbSource, _chkDuplex]);

        _chkManualMultiPage = new CheckBox
        {
            Text = L10n.T("Mode Multi-Halaman Manual di Kaca (tanya tambah halaman berikutnya setelah tiap scan)", "Manual Multi-Page on Flatbed (ask to scan next page after each sheet)"),
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 0)
        };
        sourcePanel.Controls.Add(sourceRow);
        sourcePanel.Controls.Add(_chkManualMultiPage);
        AddRow(L10n.T("Sumber Kertas:", "Paper Source:"), sourcePanel);

        _cmbDpi = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        PopulateDpiChoices([100, 200, 300, 600], 300);
        AddRow(L10n.T("Resolusi (DPI):", "Resolution (DPI):"), _cmbDpi);

        _cmbPaperSize = new ComboBox { Width = 240, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbPaperSize.Items.AddRange([
            "A4 (210 x 297 mm)",
            "F4 / Folio (215 x 330 mm)",
            "A3 (297 x 420 mm)",
            "Letter (8.5 x 11 in)",
            "Legal (8.5 x 14 in)",
            L10n.T("Area Penuh (Full Bed)", "Full Scanner Area")
        ]);
        _cmbPaperSize.SelectedIndex = 0;
        AddRow(L10n.T("Ukuran Kertas:", "Paper Size:"), _cmbPaperSize);

        _cmbColor = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbColor.Items.AddRange([
            L10n.T("Color (Warna)", "Color"),
            L10n.T("Grayscale (Abu-abu)", "Grayscale"),
            L10n.T("Black & White (Hitam Putih)", "Black & White")
        ]);
        _cmbColor.SelectedIndex = 0;
        AddRow(L10n.T("Mode Warna:", "Color Mode:"), _cmbColor);

        var formatRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _cmbFormat = new ComboBox { Width = 175, DropDownStyle = ComboBoxStyle.DropDownList };
        _cmbFormat.Items.AddRange([
            "PDF (.pdf)",
            "JPEG (.jpg)",
            "PNG (.png)"
        ]);
        _cmbFormat.SelectedIndex = 0;
        _cmbFormat.SelectedIndexChanged += (_, _) =>
        {
            _cmbFileGrouping.Enabled = _cmbFormat.SelectedIndex == 0;
        };

        _cmbFileGrouping = new ComboBox { Width = 285, DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(8, 3, 0, 0) };
        _cmbFileGrouping.Items.AddRange([
            L10n.T("Gabung jadi 1 File PDF (Multi-halaman)", "Merge into 1 PDF (Multi-page)"),
            L10n.T("Pisah Banyak File (1 Halaman = 1 File PDF)", "Separate Files (1 Page = 1 PDF File)")
        ]);
        _cmbFileGrouping.SelectedIndex = 0;
        formatRow.Controls.AddRange([_cmbFormat, _cmbFileGrouping]);
        AddRow(L10n.T("Format & Simpan:", "Format & Output:"), formatRow);

        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _txtScanFolder = new TextBox { Width = 360 };
        _btnBrowseFolder = CreateButton(L10n.T("Pilih...", "Browse..."), Color.FromArgb(71, 85, 105), Color.White);
        _btnBrowseFolder.Click += (_, _) => BrowseScanFolder();
        _btnOpenFolder = CreateButton(L10n.T("Buka Folder", "Open Folder"), Color.FromArgb(51, 65, 85), Color.White);
        _btnOpenFolder.Click += (_, _) => OpenScanFolder();
        folderRow.Controls.AddRange([_txtScanFolder, _btnBrowseFolder, _btnOpenFolder]);
        AddRow(L10n.T("Folder Simpan:", "Output Folder:"), folderRow);

        var scanActionRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        _btnScanNow = CreateButton(L10n.T("Scan Sekarang", "Scan Now"), Color.FromArgb(37, 99, 235), Color.White);
        _btnScanNow.Size = new Size(155, 38);
        _btnScanNow.Font = new Font("Segoe UI Semibold", 10f);
        _btnScanNow.Click += async (_, _) => await RunScanAsync();

        _btnCancelScan = CreateButton(L10n.T("Batal Scan", "Cancel Scan"), Color.FromArgb(220, 38, 38), Color.White);
        _btnCancelScan.Size = new Size(125, 38);
        _btnCancelScan.Enabled = false;
        _btnCancelScan.Click += (_, _) => _scanCts?.Cancel();

        _btnOpenLastScan = CreateButton(L10n.T("Buka Hasil Terakhir", "Open Last Scan"), Color.FromArgb(22, 163, 74), Color.White);
        _btnOpenLastScan.Size = new Size(165, 38);
        _btnOpenLastScan.Enabled = false;
        _btnOpenLastScan.Click += (_, _) => OpenLastScanFile();

        scanActionRow.Controls.AddRange([_btnScanNow, _btnCancelScan, _btnOpenLastScan]);
        AddRow(L10n.T("Aksi:", "Action:"), scanActionRow);

        _lblScanStatus = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(680, 0),
            Text = L10n.T("Siap melakukan scan via WiFi (eSCL / AirScan) atau Windows WIA.", "Ready to scan via WiFi (eSCL / AirScan) or Windows WIA."),
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 8, 0, 0)
        };
        AddRow(L10n.T("Status Scan:", "Scan Status:"), _lblScanStatus);

        page.Controls.Add(panel);
        return page;
    }

    private TabPage BuildSettingsTab()
    {
        var page = new TabPage(L10n.T("Pengaturan & Log", "Settings & Log"))
        {
            BackColor = Color.FromArgb(248, 250, 252),
            Padding = new Padding(10)
        };

        var split = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 3,
            ColumnCount = 1
        };
        split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 1. Settings form
        var form = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2
        };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 255));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        int r = 0;
        void AddSettingRow(string label, Control ctrl)
        {
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            form.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 5, 8, 5)
            }, 0, r);
            ctrl.Margin = new Padding(0, 3, 0, 3);
            form.Controls.Add(ctrl, 1, r);
            r++;
        }

        _lblProfilePrinterTitle = new Label
        {
            Text = L10n.T("Profil khusus printer: (pilih di tab Monitor)", "Per-printer profile: (select in Monitor tab)"),
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 9f),
            ForeColor = Color.FromArgb(37, 99, 235)
        };
        AddSettingRow(L10n.T("Profil Printer Aktif:", "Active Printer Profile:"), _lblProfilePrinterTitle);

        var ipMacRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _txtManualIp = new TextBox { Width = 175, PlaceholderText = L10n.T("IP Manual (opsional)", "Manual IP (optional)") };
        _txtMacAddress = new TextBox { Width = 175, PlaceholderText = "MAC (auto: XX-XX-XX-XX-XX-XX)" };
        ipMacRow.Controls.Add(_txtManualIp);
        ipMacRow.Controls.Add(new Label { Text = "MAC:", AutoSize = true, Margin = new Padding(10, 5, 4, 0) });
        ipMacRow.Controls.Add(_txtMacAddress);
        AddSettingRow(L10n.T("IP Manual & MAC Printer:", "Manual IP & Printer MAC:"), ipMacRow);

        var timingRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _numInterval = new NumericUpDown { Minimum = 3, Maximum = 60, Value = 5, Width = 65 };
        _numStuckTimeout = new NumericUpDown { Minimum = 20, Maximum = 600, Value = 90, Width = 70 };
        timingRow.Controls.Add(_numInterval);
        timingRow.Controls.Add(new Label { Text = L10n.T("detik   |   Timeout Job Macet:", "sec   |   Stuck Job Timeout:"), AutoSize = true, Margin = new Padding(4, 5, 6, 0) });
        timingRow.Controls.Add(_numStuckTimeout);
        timingRow.Controls.Add(new Label { Text = L10n.T("detik", "sec"), AutoSize = true, Margin = new Padding(4, 5, 0, 0) });
        AddSettingRow(L10n.T("Interval Watchdog:", "Watchdog Interval:"), timingRow);

        _chkAutoHeal = new CheckBox { Text = L10n.T("Auto-Heal: hapus WorkOffline & Resume printer otomatis saat WiFi tersambung", "Auto-Heal: clear WorkOffline & Resume automatically when WiFi is reachable"), AutoSize = true };
        AddSettingRow("Auto-Reconnect:", _chkAutoHeal);

        _chkAutoTrackMac = new CheckBox { Text = L10n.T("Auto-Lacak IP Printer via MAC Address (tahan jika router ganti IP DHCP)", "Auto-Track Printer IP by MAC Address (resilient to router DHCP IP changes)"), AutoSize = true };
        AddSettingRow("DHCP IP Guard:", _chkAutoTrackMac);

        _chkAutoSyncPort = new CheckBox { Text = L10n.T("Otomatis update Standard TCP/IP Port saat IP DHCP berubah (butuh mode Admin)", "Auto-update Standard TCP/IP Port when DHCP IP changes (requires Admin)"), AutoSize = true };
        AddSettingRow("Auto-Sync Port:", _chkAutoSyncPort);

        _chkAutoSpooler = new CheckBox { Text = L10n.T("Auto-Restart Spooler jika antrean macet (Error / Printing / Deleting tanpa progres)", "Auto-Restart Spooler if print queue freezes (Error / Printing / Deleting stalled)"), AutoSize = true };
        AddSettingRow("Spooler Guard:", _chkAutoSpooler);

        var miscRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        _chkTrayNotify = new CheckBox { Text = L10n.T("Notifikasi System Tray", "System Tray notifications"), AutoSize = true, Margin = new Padding(0, 3, 18, 0) };
        _chkStartup = new CheckBox { Text = L10n.T("Jalankan otomatis saat Windows nyala", "Start with Windows"), AutoSize = true, Margin = new Padding(0, 3, 0, 0) };
        miscRow.Controls.AddRange([_chkTrayNotify, _chkStartup]);
        AddSettingRow(L10n.T("Umum:", "General:"), miscRow);

        _btnSaveSettings = CreateButton(L10n.T("Simpan Pengaturan", "Save Settings"), Color.FromArgb(37, 99, 235), Color.White);
        _btnSaveSettings.Click += async (_, _) => await SaveSettingsFromUiAsync();
        AddSettingRow("", _btnSaveSettings);

        split.Controls.Add(form, 0, 0);

        // 2. Permanent Admin & WiFi Power Optimization Panel
        var sysGroup = new GroupBox
        {
            Text = L10n.T("Izin Administrator Permanen (Bebas Popup UAC) & Stabilitas WiFi Laptop", "Permanent Administrator Permission (No UAC) & Laptop WiFi Stability"),
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(10, 6, 10, 8),
            Margin = new Padding(0, 4, 0, 6)
        };
        var sysLayout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        _lblAdminStatus = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 9f),
            Margin = new Padding(0, 0, 0, 6)
        };
        var sysButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
        _btnInstallPermAdmin = CreateButton(L10n.T("Aktifkan Izin Admin Permanen (1x Setup)", "Enable Permanent Admin (1-Click Setup)"), Color.FromArgb(22, 163, 74), Color.White);
        _btnInstallPermAdmin.Click += async (_, _) => await InstallPermanentAdminAsync();

        _btnRemovePermAdmin = CreateButton(L10n.T("Hapus Task Admin", "Remove Admin Task"), Color.FromArgb(100, 116, 139), Color.White);
        _btnRemovePermAdmin.Click += async (_, _) => await RemovePermanentAdminAsync();

        _btnOptimizeWifiPower = CreateButton(L10n.T("Matikan WiFi Power Saving Laptop", "Disable Laptop WiFi Power Saving"), Color.FromArgb(14, 116, 144), Color.White);
        _btnOptimizeWifiPower.Click += async (_, _) => await OptimizeWifiPowerAsync();

        _btnOpenLogFile = CreateButton(L10n.T("Buka File Log", "Open Log File"), Color.FromArgb(51, 65, 85), Color.White);
        _btnOpenLogFile.Click += (_, _) => OpenLogFile();

        sysButtons.Controls.AddRange([_btnInstallPermAdmin, _btnRemovePermAdmin, _btnOptimizeWifiPower, _btnOpenLogFile]);
        sysLayout.Controls.Add(_lblAdminStatus);
        sysLayout.Controls.Add(sysButtons);
        sysGroup.Controls.Add(sysLayout);
        split.Controls.Add(sysGroup, 0, 1);

        // 3. Activity Log
        var logBox = new GroupBox
        {
            Text = L10n.T("Log Aktivitas (tersimpan otomatis ke app.log)", "Activity Log (auto-saved to app.log)"),
            Dock = DockStyle.Fill,
            Padding = new Padding(8)
        };
        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(226, 232, 240),
            Font = new Font("Consolas", 8.8f)
        };
        logBox.Controls.Add(_txtLog);
        split.Controls.Add(logBox, 0, 2);

        page.Controls.Add(split);
        return page;
    }

    private static Label CreateStatusCard(TableLayoutPanel parent, int col, string title, string initialValue)
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(10),
            Margin = new Padding(0, 0, col < 2 ? 8 : 0, 0),
            MinimumSize = new Size(0, 96)
        };

        var lblTitle = new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Font = new Font("Segoe UI Semibold", 8.5f),
            ForeColor = Color.FromArgb(100, 116, 139),
            AutoSize = true
        };

        var lblValue = new Label
        {
            Text = initialValue,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 9f),
            ForeColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(0, 5, 0, 0)
        };

        card.Controls.Add(lblValue);
        card.Controls.Add(lblTitle);
        parent.Controls.Add(card, col, 0);
        return lblValue;
    }

    private static Button CreateButton(string text, Color bg, Color fg)
    {
        return new Button
        {
            Text = text,
            BackColor = bg,
            ForeColor = fg,
            FlatStyle = FlatStyle.Flat,
            AutoSize = true,
            Padding = new Padding(9, 4, 9, 4),
            Margin = new Padding(0, 0, 6, 4),
            Cursor = Cursors.Hand
        };
    }

    private void LoadSettingsToUi()
    {
        _numInterval.Value = Math.Clamp(_settings.CheckIntervalSeconds, 3, 60);
        _chkAutoHeal.Checked = _settings.AutoHealEnabled;
        _chkAutoTrackMac.Checked = _settings.AutoTrackIpByMac;
        _chkAutoSyncPort.Checked = _settings.AutoSyncPortIpOnChange;
        _chkAutoSpooler.Checked = _settings.AutoRestartSpoolerOnStuck;
        _numStuckTimeout.Value = Math.Clamp(_settings.StuckJobTimeoutSeconds, 20, 600);
        _chkTrayNotify.Checked = _settings.ShowTrayNotifications;
        _chkStartup.Checked = _settings.StartWithWindows;
        _txtScanFolder.Text = _settings.ScanOutputFolder;
        LoadSelectedPrinterProfileToUi();
    }

    private void LoadSelectedPrinterProfileToUi()
    {
        var name = _cmbPrinters.SelectedItem as string ?? _settings.SelectedPrinterName;
        if (string.IsNullOrWhiteSpace(name))
        {
            _lblProfilePrinterTitle.Text = L10n.T("(Belum ada printer dipilih)", "(No printer selected)");
            _txtManualIp.Text = string.Empty;
            _txtMacAddress.Text = string.Empty;
            return;
        }

        _lblProfilePrinterTitle.Text = name;
        var profile = _settings.FindProfile(name);
        _txtManualIp.Text = profile?.ManualIp ?? string.Empty;
        _txtMacAddress.Text = profile?.MacAddress ?? string.Empty;
    }

    private void UpdateAdminStatusUi()
    {
        bool isAdmin = AdminPrivilegeService.IsRunningAsAdmin();
        bool taskInstalled = AdminPrivilegeService.IsPermanentAdminTaskInstalled();

        if (isAdmin)
        {
            _lblTopAdminBadge.Text = L10n.T("Mode: Administrator (Bebas UAC)", "Mode: Administrator (No UAC)");
            _lblTopAdminBadge.ForeColor = Color.FromArgb(74, 222, 128);
        }
        else
        {
            _lblTopAdminBadge.Text = taskInstalled
                ? L10n.T("Mode: User Biasa (Buka via Shortcut Admin)", "Mode: Standard (Use Admin Shortcut)")
                : L10n.T("Mode: User Biasa (Aktifkan Admin Permanen di Pengaturan)", "Mode: Standard (Enable Permanent Admin in Settings)");
            _lblTopAdminBadge.ForeColor = Color.FromArgb(251, 191, 36);
        }

        _lblAdminStatus.Text = isAdmin
            ? L10n.T(
                taskInstalled
                    ? "Status: Sedang berjalan sebagai Administrator | Task Permanen: AKTIF (Startup & Shortcut Desktop bebas popup UAC)."
                    : "Status: Sedang berjalan sebagai Administrator | Task Permanen: Belum dipasang (klik tombol di bawah agar permanen).",
                taskInstalled
                    ? "Status: Running as Administrator | Permanent Task: ACTIVE (Startup & Desktop shortcut run without UAC)."
                    : "Status: Running as Administrator | Permanent Task: Not installed yet (click below to make permanent).")
            : L10n.T(
                taskInstalled
                    ? "Status: Berjalan sebagai User Biasa | Task Permanen: SUDAH AKTIF — jalankan lewat shortcut 'WiFi Printer Guard (Admin)' di Desktop."
                    : "Status: Berjalan sebagai User Biasa | Klik 'Aktifkan Izin Admin Permanen' (1x popup UAC saja, setelah itu permanen tanpa UAC).",
                taskInstalled
                    ? "Status: Running as Standard User | Permanent Task: INSTALLED — launch via 'WiFi Printer Guard (Admin)' Desktop shortcut."
                    : "Status: Running as Standard User | Click 'Enable Permanent Admin' (one-time UAC prompt, then permanently UAC-free).");

        _lblAdminStatus.ForeColor = isAdmin ? Color.FromArgb(22, 163, 74) : Color.FromArgb(180, 83, 9);
    }

    private async Task SaveSettingsFromUiAsync()
    {
        var printerName = _cmbPrinters.SelectedItem as string ?? _settings.SelectedPrinterName;
        if (!string.IsNullOrWhiteSpace(printerName))
        {
            var profile = _settings.GetOrCreateProfile(printerName);
            profile.ManualIp = _txtManualIp.Text.Trim();
            profile.MacAddress = NetworkWatchdog.NormalizeMac(_txtMacAddress.Text.Trim()) ?? _txtMacAddress.Text.Trim();
            _watchdog.ResetPingHistory(printerName);
        }

        _settings.CheckIntervalSeconds = (int)_numInterval.Value;
        _settings.AutoHealEnabled = _chkAutoHeal.Checked;
        _settings.AutoTrackIpByMac = _chkAutoTrackMac.Checked;
        _settings.AutoSyncPortIpOnChange = _chkAutoSyncPort.Checked;
        _settings.AutoRestartSpoolerOnStuck = _chkAutoSpooler.Checked;
        _settings.StuckJobTimeoutSeconds = (int)_numStuckTimeout.Value;
        _settings.ShowTrayNotifications = _chkTrayNotify.Checked;
        _settings.StartWithWindows = _chkStartup.Checked;
        _settings.ScanOutputFolder = string.IsNullOrWhiteSpace(_txtScanFolder.Text)
            ? new AppSettings().ScanOutputFolder
            : _txtScanFolder.Text.Trim();

        _settingsService.Save(_settings);

        // If Permanent Admin Task Scheduler is installed and we are elevated, keep AutoStart task in sync silently
        if (AdminPrivilegeService.IsPermanentAdminTaskInstalled() && AdminPrivilegeService.IsRunningAsAdmin())
        {
            await AdminPrivilegeService.InstallPermanentAdminAsync(_settings.StartWithWindows, createShortcuts: false);
        }

        _monitorTimer.Interval = _settings.CheckIntervalSeconds * 1000;
        AppendLog(L10n.T("Pengaturan disimpan.", "Settings saved."));
        await RefreshMonitorAsync();
        MessageBox.Show(L10n.T("Pengaturan berhasil disimpan.", "Settings saved successfully."), "WiFi Printer Guard", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public async Task RefreshMonitorAsync()
    {
        if (_isRefreshing || IsDisposed || Disposing) return;
        _isRefreshing = true;

        try
        {
            // Refresh WiFi status every ~15 seconds (cheap, keeps header accurate without spawning netsh every 5s)
            if ((DateTime.Now - _lastWifiRefresh).TotalSeconds >= 15)
            {
                _lastWifiRefresh = DateTime.Now;
                _cachedWifi = await Task.Run(() => _watchdog.GetWifiStatus());
                UpdateWifiHeaderUi(_cachedWifi);
            }

            var printers = await Task.Run(() => _printerService.GetPrinters(_settings));
            if (IsDisposed || Disposing) return;
            _currentPrinters = printers;

            SyncPrinterComboBox(printers);

            var selected = GetSelectedPrinter(printers);
            if (selected == null)
            {
                _lblPrinterStatus.Text = L10n.T("Tidak ada printer terdeteksi.", "No printer detected.");
                _lblWifiStatus.Text = "-";
                _lblPortStatus.Text = "-";
                _dgvJobs.Rows.Clear();
                _onStatusUpdated(null);
                return;
            }

            // SAFE Watchdog: ICMP Ping ONLY (NEVER touch TCP port 9100/515 in the periodic loop!)
            if (!string.IsNullOrWhiteSpace(selected.IpAddress) && !selected.IsVirtualPrinter)
            {
                var (ok, rtt) = await _watchdog.PingAsync(selected.IpAddress);
                selected.PingOk = ok;
                selected.PingMs = rtt;
                _consecutivePingFailures = ok ? 0 : _consecutivePingFailures + 1;

                var (lossPct, avgMs, _) = _watchdog.RecordPingSample(selected.Name, ok, rtt);
                selected.PacketLossPercent = lossPct;
                selected.AvgPingMs = avgMs;

                // Auto-learn hardware MAC address on any live LAN printer (universal across all brands!)
                if (ok)
                {
                    await LearnPrinterMacAndIpAsync(selected);
                }
            }

            var jobs = await Task.Run(() => _printerService.GetPrintJobs(selected.Name));
            selected.JobCount = jobs.Count;

            await RunAutoHealIfNeededAsync(selected, jobs);
            if (IsDisposed || Disposing) return;

            UpdateMonitorUi(selected, jobs);
            _onStatusUpdated(selected);
            NotifyStateChangeIfNeeded(selected);
        }
        catch (Exception ex)
        {
            AppendLog($"Error monitor: {ex.Message}");
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private async Task LearnPrinterMacAndIpAsync(PrinterInfo printer)
    {
        var resolvedIp = await _watchdog.ResolveToIpAsync(printer.IpAddress);
        if (string.IsNullOrWhiteSpace(resolvedIp)) return;

        var learnedMac = printer.MacAddress;
        if (string.IsNullOrWhiteSpace(learnedMac))
        {
            learnedMac = await Task.Run(() => _watchdog.GetMacForIp(resolvedIp));
            if (!string.IsNullOrWhiteSpace(learnedMac))
            {
                printer.MacAddress = learnedMac;
            }
        }

        var profile = _settings.GetOrCreateProfile(printer.Name);
        bool dirty = false;

        if (!string.Equals(profile.LastKnownIp, resolvedIp, StringComparison.OrdinalIgnoreCase))
        {
            profile.LastKnownIp = resolvedIp;
            dirty = true;
        }

        if (!string.IsNullOrWhiteSpace(learnedMac)
            && !string.Equals(profile.MacAddress, learnedMac, StringComparison.OrdinalIgnoreCase))
        {
            profile.MacAddress = learnedMac;
            dirty = true;
            AppendLog(L10n.T(
                $"[Auto-MAC] MAC Address '{printer.Name}' tersimpan otomatis: {learnedMac} ({resolvedIp}).",
                $"[Auto-MAC] Learned MAC Address for '{printer.Name}': {learnedMac} ({resolvedIp})."));
        }

        if (dirty)
        {
            _settingsService.Save(_settings, updateStartupRegistry: false);
            if (!IsDisposed && string.Equals(_lblProfilePrinterTitle.Text, printer.Name, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(_txtMacAddress.Text) && !string.IsNullOrWhiteSpace(profile.MacAddress))
                    _txtMacAddress.Text = profile.MacAddress;
            }
        }
    }

    private void UpdateWifiHeaderUi(WifiStatusInfo wifi)
    {
        if (IsDisposed || Disposing) return;
        if (wifi.IsConnected && !string.IsNullOrWhiteSpace(wifi.Ssid))
        {
            var band = wifi.Channel > 14 ? "5/6GHz" : "2.4GHz";
            var ipPart = string.IsNullOrWhiteSpace(wifi.LocalIp) ? string.Empty : $" | IP: {wifi.LocalIp}";
            _lblTopWifiBanner.Text = $"WiFi: {wifi.Ssid}  ({wifi.SignalPercent}% | Ch {wifi.Channel} {band}{ipPart})";
            _lblTopWifiBanner.ForeColor = wifi.SignalPercent >= 50
                ? Color.FromArgb(226, 232, 240)
                : Color.FromArgb(251, 191, 36);
        }
        else
        {
            _lblTopWifiBanner.Text = L10n.T("WiFi: Tidak terhubung / menggunakan LAN Kabel", "WiFi: Disconnected / Wired Ethernet");
            _lblTopWifiBanner.ForeColor = Color.FromArgb(148, 163, 184);
        }
    }

    private void SyncPrinterComboBox(List<PrinterInfo> printers)
    {
        var names = printers.Select(p => p.Name).ToList();
        var currentItems = _cmbPrinters.Items.Cast<string>().ToList();

        _isSyncingCombo = true;
        try
        {
            if (!names.SequenceEqual(currentItems))
            {
                _cmbPrinters.BeginUpdate();
                _cmbPrinters.Items.Clear();
                foreach (var n in names) _cmbPrinters.Items.Add(n);
                _cmbPrinters.EndUpdate();
            }

            if (names.Count == 0) return;

            var target = names.FirstOrDefault(n => string.Equals(n, _settings.SelectedPrinterName, StringComparison.OrdinalIgnoreCase))
                ?? printers.FirstOrDefault(p => p.IsDefault)?.Name
                ?? names[0];

            if (!string.Equals(_cmbPrinters.SelectedItem as string, target, StringComparison.OrdinalIgnoreCase))
            {
                _cmbPrinters.SelectedItem = target;
                _settings.SelectedPrinterName = target;
                LoadSelectedPrinterProfileToUi();
            }
        }
        finally
        {
            _isSyncingCombo = false;
        }
    }

    private PrinterInfo? GetSelectedPrinter(List<PrinterInfo> printers)
    {
        var name = _cmbPrinters.SelectedItem as string ?? _settings.SelectedPrinterName;
        return printers.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault();
    }

    private async Task RunAutoHealIfNeededAsync(PrinterInfo printer, List<PrintJobInfo> jobs)
    {
        // 1. Auto-Track IP by Registry or MAC Address if current IP fails 3 consecutive checks (avoids sweeps on single WiFi sleep drops)
        if (_settings.AutoTrackIpByMac && printer.IsNetworkPrinter && printer.PingOk == false && _consecutivePingFailures >= 3)
        {
            if ((DateTime.Now - _lastAutoMacSweep).TotalSeconds >= 60)
            {
                _lastAutoMacSweep = DateTime.Now;
                await TryRecoverChangedIpAsync(printer, isManualTrigger: false);
            }
        }

        if (!_settings.AutoHealEnabled) return;

        // 2. If WiFi ping is OK (or local/unknown) but Windows marked WorkOffline or Paused -> clear automatically
        if ((printer.WorkOffline || printer.IsPaused) && printer.PingOk != false)
        {
            AppendLog(L10n.T(
                $"[Auto-Heal] Printer '{printer.Name}' terbaca Offline/Paused padahal WiFi aktif. Memulihkan...",
                $"[Auto-Heal] Printer '{printer.Name}' is Offline/Paused while WiFi is active. Recovering..."));
            var (cleared, msg) = await Task.Run(() => _printerService.ClearWorkOffline(printer.Name));
            if (cleared)
            {
                printer.WorkOffline = false;
                printer.PrinterState &= ~(0x01u | 0x80u);
                printer.StatusText = L10n.T("Ready (Pulih otomatis)", "Ready (Auto-recovered)");
                AppendLog($"[Auto-Heal] {msg}");
            }
            else
            {
                AppendLog($"[Auto-Heal] {msg}");
            }
        }

        // 3. Track stuck jobs (BOTH Error/Offline AND stalled Printing/Spooling/Deleting with zero page progress!)
        var activeIds = jobs.Select(j => j.JobId).ToHashSet();
        foreach (var staleId in _jobWatch.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            _jobWatch.Remove(staleId);
        }

        if (_settings.AutoRestartSpoolerOnStuck && jobs.Count > 0 && printer.PingOk != false)
        {
            var now = DateTime.Now;
            bool hasStuckJob = false;
            string stuckReason = string.Empty;

            foreach (var job in jobs)
            {
                var status = job.Status ?? string.Empty;
                bool isPotentiallyStuckState =
                    status.Contains("Error", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("Offline", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("Intervention", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("Deleting", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("Printing", StringComparison.OrdinalIgnoreCase)
                    || status.Contains("Spooling", StringComparison.OrdinalIgnoreCase);

                if (!isPotentiallyStuckState) continue;

                if (!_jobWatch.TryGetValue(job.JobId, out var prev))
                {
                    _jobWatch[job.JobId] = (now, job.PagesPrinted, status);
                }
                else if (job.PagesPrinted > prev.LastPages)
                {
                    // Job is actively printing pages -> reset timer
                    _jobWatch[job.JobId] = (now, job.PagesPrinted, status);
                }
                else if ((now - prev.FirstSeen).TotalSeconds >= _settings.StuckJobTimeoutSeconds)
                {
                    hasStuckJob = true;
                    stuckReason = $"Job #{job.JobId} ({job.Document}) macet di status '{status}' selama {(int)(now - prev.FirstSeen).TotalSeconds} dtk";
                    break;
                }
            }

            if (hasStuckJob && (now - _lastAutoSpoolerRestart).TotalMinutes >= 3)
            {
                _lastAutoSpoolerRestart = now;

                if (AdminPrivilegeService.IsRunningAsAdmin())
                {
                    AppendLog($"[Auto-Heal] {stuckReason}. Me-restart Print Spooler otomatis (mode Admin)...");
                    var (ok, msg) = await _printerService.RestartSpoolerAsync();
                    AppendLog($"[Auto-Heal] {msg}");
                    if (ok) _jobWatch.Clear();
                }
                else
                {
                    // Avoid unexpected background UAC popups when running as Standard User; notify cleanly instead!
                    AppendLog($"[Auto-Heal] {stuckReason}. Aktifkan 'Izin Admin Permanen' di Pengaturan agar Spooler bisa auto-restart tanpa popup UAC.");
                    if (_settings.ShowTrayNotifications)
                    {
                        _showBalloon(
                            L10n.T("Antrean Print Macet Terdeteksi", "Stuck Print Job Detected"),
                            L10n.T($"{stuckReason}. Klik Restart Spooler atau aktifkan Izin Admin Permanen.", $"{stuckReason}. Click Restart Spooler or enable Permanent Admin."),
                            ToolTipIcon.Warning);
                    }
                }
            }
        }
    }

    private async Task<bool> TryRecoverChangedIpAsync(PrinterInfo printer, bool isManualTrigger)
    {
        string? discoveredIp = null;

        // First: check if Windows registry (e.g. EpsonNet / WSD) already knows a newer live IP different from stale manual IP
        var regIp = await Task.Run(() => _printerService.GetRegistryDetectedIp(printer.PortName));
        if (!string.IsNullOrWhiteSpace(regIp)
            && !string.Equals(regIp, printer.IpAddress, StringComparison.OrdinalIgnoreCase))
        {
            var (ok, _) = await _watchdog.PingAsync(regIp, 900);
            if (ok)
            {
                discoveredIp = regIp;
                AppendLog(L10n.T(
                    $"[Auto-Track] IP baru ditemukan dari registry port '{printer.PortName}': {regIp} (menggantikan IP lama {printer.IpAddress}).",
                    $"[Auto-Track] New IP found from port registry '{printer.PortName}': {regIp} (replacing stale {printer.IpAddress})."));
            }
        }

        // Second: track via hardware MAC Address across ARP cache + fast LAN sweep
        if (discoveredIp == null && !string.IsNullOrWhiteSpace(printer.MacAddress))
        {
            AppendLog(L10n.T(
                $"[Auto-Track] Mencari IP baru untuk MAC {printer.MacAddress} di jaringan lokal...",
                $"[Auto-Track] Searching local network for MAC {printer.MacAddress}..."));
            discoveredIp = await _watchdog.FindIpByMacAsync(printer.MacAddress, allowSubnetSweep: true);
        }

        if (string.IsNullOrWhiteSpace(discoveredIp))
        {
            if (isManualTrigger)
            {
                AppendLog(L10n.T(
                    "[Auto-Track] Printer tidak ditemukan di jaringan lokal. Pastikan printer menyala & terhubung ke WiFi yang sama.",
                    "[Auto-Track] Printer not found on local network. Ensure printer is powered on & on the same WiFi."));
            }
            return false;
        }

        // Found live IP! Update profile & printer object immediately
        var oldIp = printer.IpAddress;
        printer.IpAddress = discoveredIp;
        var (pingOk, rtt) = await _watchdog.PingAsync(discoveredIp, 1000);
        printer.PingOk = pingOk;
        printer.PingMs = rtt;
        _watchdog.ResetPingHistory(printer.Name);
        if (pingOk)
        {
            var (loss, avg, _) = _watchdog.RecordPingSample(printer.Name, true, rtt);
            printer.PacketLossPercent = loss;
            printer.AvgPingMs = avg;
        }

        var profile = _settings.GetOrCreateProfile(printer.Name);
        profile.LastKnownIp = discoveredIp;
        if (!string.IsNullOrWhiteSpace(profile.ManualIp)
            && !string.Equals(profile.ManualIp, discoveredIp, StringComparison.OrdinalIgnoreCase))
        {
            // Clear stale manual IP so auto-discovery & MAC tracking stay in control
            profile.ManualIp = string.Empty;
        }
        if (string.IsNullOrWhiteSpace(profile.MacAddress))
        {
            profile.MacAddress = await Task.Run(() => _watchdog.GetMacForIp(discoveredIp));
            printer.MacAddress = profile.MacAddress;
        }
        _settingsService.Save(_settings, updateStartupRegistry: false);
        LoadSelectedPrinterProfileToUi();

        if (string.Equals(oldIp, discoveredIp, StringComparison.OrdinalIgnoreCase))
        {
            AppendLog(L10n.T(
                $"[Auto-Track] Printer '{printer.Name}' kembali merespons di IP {discoveredIp}{(pingOk ? $" (Ping {rtt} ms)" : "")}.",
                $"[Auto-Track] Printer '{printer.Name}' responded again at {discoveredIp}{(pingOk ? $" (Ping {rtt} ms)" : "")}."));
        }
        else
        {
            AppendLog(L10n.T(
                $"[Auto-Track] IP '{printer.Name}' diperbarui: {oldIp ?? "-"} -> {discoveredIp}{(pingOk ? $" (Ping {rtt} ms)" : "")}.",
                $"[Auto-Track] Updated IP for '{printer.Name}': {oldIp ?? "-"} -> {discoveredIp}{(pingOk ? $" (Ping {rtt} ms)" : "")}."));
        }

        // If printer uses a Standard TCP/IP Port bound to the OLD IP, auto-sync the Windows port!
        if (_settings.AutoSyncPortIpOnChange
            && printer.IsStandardTcpIpPort
            && !string.Equals(oldIp, discoveredIp, StringComparison.OrdinalIgnoreCase))
        {
            if (AdminPrivilegeService.IsRunningAsAdmin() || isManualTrigger)
            {
                int targetPort = await _watchdog.IsTcpPortOpenAsync(discoveredIp, 9100, 700) ? 9100 : 515;
                var (syncOk, syncMsg) = await _printerService.OptimizePortToTcpIpAsync(printer.Name, discoveredIp, targetPort);
                AppendLog($"[Auto-Sync Port] {syncMsg}");
                if (syncOk && _settings.ShowTrayNotifications)
                {
                    _showBalloon(
                        L10n.T("IP Printer Berubah & Otomatis Disinkronkan", "Printer IP Changed & Auto-Synced"),
                        $"{printer.Name}: {oldIp} -> {discoveredIp}",
                        ToolTipIcon.Info);
                }
            }
            else if (_settings.ShowTrayNotifications)
            {
                _showBalloon(
                    L10n.T("IP Printer Berubah (DHCP)", "Printer IP Changed (DHCP)"),
                    L10n.T(
                        $"{printer.Name} pindah ke {discoveredIp}. Klik 'Optimalkan Port' atau aktifkan Admin Permanen agar otomatis update.",
                        $"{printer.Name} moved to {discoveredIp}. Click 'Optimize Port' or enable Permanent Admin for auto-update."),
                    ToolTipIcon.Warning);
            }
        }

        return true;
    }

    private void UpdateMonitorUi(PrinterInfo printer, List<PrintJobInfo> jobs)
    {
        var qText = L10n.T($"Antrean: {jobs.Count} dokumen", $"Queue: {jobs.Count} job(s)");
        _lblPrinterStatus.Text = $"{printer.StatusText}\n{qText}\n{printer.DriverName}";
        _lblPrinterStatus.ForeColor = printer.HealthState switch
        {
            PrinterHealthState.OfflineOrError => Color.FromArgb(220, 38, 38),
            PrinterHealthState.Printing => Color.FromArgb(37, 99, 235),
            PrinterHealthState.Warning => Color.FromArgb(180, 83, 9),
            _ => Color.FromArgb(22, 163, 74)
        };

        var macLine = !string.IsNullOrWhiteSpace(printer.MacAddress) ? $"\nMAC: {printer.MacAddress}" : string.Empty;

        if (printer.IsVirtualPrinter || printer.PortKind == PrinterPortKind.UsbOrLocal)
        {
            _lblWifiStatus.Text = L10n.T(
                $"Printer Lokal / Virtual ({printer.PortName})\nTidak memakai jaringan WiFi.",
                $"Local / Virtual Printer ({printer.PortName})\nNot using WiFi network.");
            _lblWifiStatus.ForeColor = Color.FromArgb(71, 85, 105);
        }
        else if (string.IsNullOrWhiteSpace(printer.IpAddress))
        {
            _lblWifiStatus.Text = L10n.T(
                "IP belum terdeteksi.\nKlik 'Cari IP (MAC/LAN)' atau isi IP Manual di Pengaturan.",
                "IP not detected yet.\nClick 'Find IP (MAC/LAN)' or enter Manual IP in Settings.");
            _lblWifiStatus.ForeColor = Color.FromArgb(217, 119, 6);
        }
        else if (printer.PingOk == true)
        {
            var lossText = printer.PacketLossPercent > 0
                ? $" | Loss: {printer.PacketLossPercent:0}%"
                : " | Stabil (0% loss)";
            _lblWifiStatus.Text = $"IP: {printer.IpAddress} (Ping {printer.PingMs} ms, avg {printer.AvgPingMs:0} ms){lossText}{macLine}";
            _lblWifiStatus.ForeColor = printer.PacketLossPercent >= 20
                ? Color.FromArgb(217, 119, 6)
                : Color.FromArgb(22, 163, 74);
        }
        else
        {
            _lblWifiStatus.Text = L10n.T(
                $"IP: {printer.IpAddress} (TIDAK MERESPONS){macLine}\nCek WiFi / klik 'Cari IP (MAC/LAN)'.",
                $"IP: {printer.IpAddress} (UNREACHABLE){macLine}\nCheck WiFi / click 'Find IP (MAC/LAN)'.");
            _lblWifiStatus.ForeColor = Color.FromArgb(220, 38, 38);
        }

        // Accurate Port Classification (never falsely marks EpsonNet / USB as Standard TCP/IP!)
        switch (printer.PortKind)
        {
            case PrinterPortKind.Wsd:
                _lblPortStatus.Text = L10n.T(
                    $"Port: {printer.PortName}\n[!] WSD Port (sering putus).\nKlik 'Optimalkan Port (TCP/IP)'.",
                    $"Port: {printer.PortName}\n[!] WSD Port (unstable).\nClick 'Optimize Port (TCP/IP)'.");
                _lblPortStatus.ForeColor = Color.FromArgb(217, 119, 6);
                break;

            case PrinterPortKind.StandardTcpIp when printer.SnmpEnabled:
                _lblPortStatus.Text = L10n.T(
                    $"Port: {printer.PortName} (TCP/IP)\n[!] SNMP Status NYALA (rawan false Offline).\nKlik 'Optimalkan Port'.",
                    $"Port: {printer.PortName} (TCP/IP)\n[!] SNMP Status ON (causes false Offline).\nClick 'Optimize Port'.");
                _lblPortStatus.ForeColor = Color.FromArgb(217, 119, 6);
                break;

            case PrinterPortKind.StandardTcpIp:
                _lblPortStatus.Text = L10n.T(
                    $"Port: {printer.PortName} (Port {(printer.PortNumber > 0 ? printer.PortNumber : 9100)})\nOptimal (Standard TCP/IP, SNMP Off)\nAuto-Track MAC: {(_settings.AutoTrackIpByMac ? "Aktif" : "Nonaktif")}",
                    $"Port: {printer.PortName} (Port {(printer.PortNumber > 0 ? printer.PortNumber : 9100)})\nOptimal (Standard TCP/IP, SNMP Off)\nMAC Auto-Track: {(_settings.AutoTrackIpByMac ? "On" : "Off")}");
                _lblPortStatus.ForeColor = Color.FromArgb(22, 163, 74);
                break;

            case PrinterPortKind.VendorNetwork:
                _lblPortStatus.Text = L10n.T(
                    $"Port: {printer.PortName}\nTipe: Vendor Network Port (mis. EpsonNet/Brother)\nTips: Bisa pindah ke Standard TCP/IP + Auto-MAC.",
                    $"Port: {printer.PortName}\nType: Vendor Network Port (e.g. EpsonNet/Brother)\nTip: Can switch to Standard TCP/IP + Auto-MAC.");
                _lblPortStatus.ForeColor = Color.FromArgb(37, 99, 235);
                break;

            default:
                _lblPortStatus.Text = $"Port: {printer.PortName}\n({printer.PortKind})";
                _lblPortStatus.ForeColor = Color.FromArgb(71, 85, 105);
                break;
        }

        _dgvJobs.Rows.Clear();
        foreach (var job in jobs)
        {
            _dgvJobs.Rows.Add(
                job.JobId,
                job.Document,
                job.Owner,
                job.Status,
                job.TotalPages > 0 ? $"{job.PagesPrinted}/{job.TotalPages}" : "-",
                job.SizeFormatted
            );
        }
    }

    private void NotifyStateChangeIfNeeded(PrinterInfo printer)
    {
        if (!_settings.ShowTrayNotifications) return;

        var state = printer.HealthState;
        if (state == _lastNotifiedState) return;

        if (_lastNotifiedState != PrinterHealthState.Unknown)
        {
            if (state == PrinterHealthState.OfflineOrError)
            {
                _showBalloon("Printer Offline / Error", $"{printer.Name}: {printer.StatusText}", ToolTipIcon.Warning);
            }
            else if (_lastNotifiedState == PrinterHealthState.OfflineOrError && state == PrinterHealthState.Ready)
            {
                _showBalloon(
                    L10n.T("Printer Kembali Terhubung", "Printer Back Online"),
                    L10n.T($"{printer.Name} siap digunakan.", $"{printer.Name} is ready."),
                    ToolTipIcon.Info);
            }
        }

        _lastNotifiedState = state;
    }

    public async Task FixOfflineNowAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null) return;

        AppendLog($"Menjalankan Fix Offline untuk '{printer.Name}'...");
        var (ok, msg) = await Task.Run(() => _printerService.ClearWorkOffline(printer.Name));
        AppendLog(msg);
        if (!ok)
        {
            MessageBox.Show(msg, "Fix Offline", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        await RefreshMonitorAsync();
    }

    public async Task FindPrinterByMacNowAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null) return;

        _btnFindByMac.Enabled = false;
        try
        {
            var found = await TryRecoverChangedIpAsync(printer, isManualTrigger: true);
            if (!found && string.IsNullOrWhiteSpace(printer.MacAddress))
            {
                MessageBox.Show(
                    L10n.T(
                        "MAC Address printer belum tersimpan. Hubungkan printer sekali atau isi MAC/IP di tab Pengaturan agar bisa dilacak otomatis saat IP DHCP berubah.",
                        "Printer MAC Address is not saved yet. Connect once or enter MAC/IP in Settings tab to enable DHCP IP tracking."),
                    L10n.T("Cari IP Printer", "Find Printer IP"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else if (found)
            {
                await RefreshMonitorAsync();
                await RefreshScannersAsync();
            }
        }
        finally
        {
            _btnFindByMac.Enabled = true;
        }
    }

    private async Task RunPortDiagnosticAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null || string.IsNullOrWhiteSpace(printer.IpAddress))
        {
            MessageBox.Show(L10n.T("IP printer belum terdeteksi.", "Printer IP not detected."), "Diagnostik Port", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _btnCheckPorts.Enabled = false;
        try
        {
            AppendLog($"[Diagnostik] Mengecek port layanan pada {printer.IpAddress} (80, 443, 631, 9100, 515)...");
            var ports = await _watchdog.ProbeServicePortsDiagnosticAsync(printer.IpAddress);
            var portList = ports.Count > 0 ? string.Join(", ", ports) : L10n.T("Tidak ada port terbuka", "No open ports");
            AppendLog($"[Diagnostik] Port aktif pada {printer.IpAddress}: {portList}");

            var details = new List<string>
            {
                $"Printer: {printer.Name}",
                $"IP: {printer.IpAddress}",
                $"MAC: {printer.MacAddress ?? "-"}",
                $"Port Aktif: {portList}",
                string.Empty,
                ports.Contains(9100) ? "• Port 9100 (RAW Print): TERBUKA (sangat baik untuk Standard TCP/IP)" : "• Port 9100 (RAW Print): Tutup",
                ports.Contains(515) ? "• Port 515 (LPR Print): TERBUKA" : "• Port 515 (LPR Print): Tutup",
                ports.Contains(631) ? "• Port 631 (IPP / AirPrint): TERBUKA" : "• Port 631 (IPP): Tutup",
                (ports.Contains(443) || ports.Contains(80)) ? "• Port 80/443 (Web Config & WiFi Scanner eSCL): TERBUKA" : "• Port 80/443 (Web/Scanner): Tutup"
            };
            MessageBox.Show(string.Join(Environment.NewLine, details), L10n.T("Hasil Diagnostik Port", "Port Diagnostic Results"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            _btnCheckPorts.Enabled = true;
        }
    }

    private async Task OptimizePortAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null) return;

        var ip = printer.IpAddress;
        if (string.IsNullOrWhiteSpace(ip))
        {
            MessageBox.Show(
                L10n.T(
                    "IP printer belum terdeteksi otomatis. Klik 'Cari IP (MAC/LAN)' atau masukkan IP printer di tab 'Pengaturan & Log' terlebih dahulu.",
                    "Printer IP was not detected automatically. Click 'Find IP (MAC/LAN)' or enter the printer IP in 'Settings & Log' first."),
                L10n.T("IP Printer Diperlukan", "Printer IP Required"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            _tabs.SelectedIndex = 2;
            return;
        }

        var resolvedIp = await _watchdog.ResolveToIpAsync(ip) ?? ip;

        // Verify printer is reachable & pick RAW 9100 if open, else LPR 515 (universal for any brand!)
        bool port9100Open = await _watchdog.IsTcpPortOpenAsync(resolvedIp, 9100, 900);
        bool port515Open = !port9100Open && await _watchdog.IsTcpPortOpenAsync(resolvedIp, 515, 900);
        int chosenPort = port9100Open ? 9100 : (port515Open ? 515 : 9100);

        if (!port9100Open && !port515Open)
        {
            var proceed = MessageBox.Show(
                L10n.T(
                    $"Peringatan: IP {resolvedIp} tidak merespons di port 9100 maupun 515. Mungkin IP printer sudah berubah (coba klik 'Cari IP (MAC/LAN)' dulu).\n\nTetap lanjutkan optimasi ke {resolvedIp}?",
                    $"Warning: IP {resolvedIp} is not responding on port 9100 or 515. The printer IP may have changed.\n\nProceed anyway?"),
                L10n.T("Peringatan Koneksi", "Connection Warning"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);
            if (proceed != DialogResult.Yes) return;
        }

        var adminNote = AdminPrivilegeService.IsRunningAsAdmin()
            ? string.Empty
            : L10n.T("\n\n(Akan meminta izin Administrator)", "\n\n(Requires Administrator permission)");

        var confirm = MessageBox.Show(
            L10n.T(
                $"Printer '{printer.Name}' akan dipindah ke Standard TCP/IP Port (IP_{resolvedIp}, Port {chosenPort}) dan SNMP Status dimatikan agar tidak mudah putus saat Sleep/WiFi.\n\nTips: Aktifkan juga Auto-Lacak MAC & DHCP Reservation di router agar IP tidak berubah.{adminNote}",
                $"Printer '{printer.Name}' will be switched to Standard TCP/IP Port (IP_{resolvedIp}, Port {chosenPort}) and SNMP Status will be disabled to prevent sleep disconnects.{adminNote}"),
            L10n.T("Optimalkan Port Printer", "Optimize Printer Port"),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes) return;

        // Ensure MAC is learned BEFORE switching port so Auto-Sync MAC protects against future DHCP changes
        await LearnPrinterMacAndIpAsync(printer);

        AppendLog($"Mengoptimalkan port '{printer.Name}' ke IP_{resolvedIp} (Port {chosenPort})...");
        var (ok, msg) = await _printerService.OptimizePortToTcpIpAsync(printer.Name, resolvedIp, chosenPort);
        AppendLog(msg);
        MessageBox.Show(msg, L10n.T("Optimasi Port", "Port Optimization"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        await RefreshMonitorAsync();
    }

    public async Task RestartSpoolerWithUiAsync()
    {
        AppendLog("Me-restart service Print Spooler...");
        var (ok, msg) = await _printerService.RestartSpoolerAsync();
        AppendLog(msg);
        if (!ok)
        {
            MessageBox.Show(msg, "Restart Spooler", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        await RefreshMonitorAsync();
    }

    public async Task ForceClearSpoolerWithUiAsync()
    {
        var confirm = MessageBox.Show(
            L10n.T(
                "Tindakan ini akan menghentikan Print Spooler, menghapus SEMUA file antrean yang macet/korup di Windows, lalu menghidupkan Spooler kembali.\n\nLanjutkan?",
                "This will stop Print Spooler, delete ALL stuck/corrupt spool files in Windows, and restart Print Spooler.\n\nContinue?"),
            L10n.T("Bersihkan Paksa Spooler", "Force Clear Spooler"),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (confirm != DialogResult.Yes) return;

        AppendLog("Menjalankan pembersihan paksa Print Spooler...");
        var (ok, msg) = await _printerService.ForceClearSpoolerAsync();
        AppendLog(msg);
        MessageBox.Show(msg, L10n.T("Bersihkan Paksa Spooler", "Force Clear Spooler"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        _jobWatch.Clear();
        await RefreshMonitorAsync();
    }

    private void SendTestPage()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null) return;

        var ok = _printerService.SendTestPage(printer.Name);
        AppendLog(ok ? $"Test page dikirim ke '{printer.Name}'." : $"Gagal mengirim test page ke '{printer.Name}'.");
    }

    private async Task CancelSelectedJobAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null || _dgvJobs.SelectedRows.Count == 0) return;

        var jobId = Convert.ToUInt32(_dgvJobs.SelectedRows[0].Cells["JobId"].Value);
        var ok = await Task.Run(() => _printerService.CancelJob(printer.Name, jobId));
        AppendLog(ok ? $"Job #{jobId} dibatalkan." : $"Gagal membatalkan Job #{jobId}.");
        await RefreshMonitorAsync();
    }

    public async Task ClearAllJobsAsync()
    {
        var printer = GetSelectedPrinter(_currentPrinters);
        if (printer == null) return;

        await Task.Run(() => _printerService.CancelAllJobs(printer.Name));
        AppendLog($"Semua antrean pada '{printer.Name}' dibersihkan.");
        _jobWatch.Clear();
        await RefreshMonitorAsync();
    }

    public async Task RefreshScannersAsync()
    {
        _btnRefreshScanners.Enabled = false;
        _lblScanStatus.Text = L10n.T(
            "Mencari semua scanner WiFi (eSCL / AirScan mDNS) & Windows WIA...",
            "Discovering all WiFi (eSCL / AirScan mDNS) & Windows WIA scanners...");

        try
        {
            var candidateIps = new List<string?>();
            var selectedPrinter = GetSelectedPrinter(_currentPrinters);

            // Prioritize selected printer's live IP & registry IP, plus all other installed network printers
            if (selectedPrinter != null)
            {
                candidateIps.Add(selectedPrinter.IpAddress);
                candidateIps.Add(_printerService.GetRegistryDetectedIp(selectedPrinter.PortName));
                var prof = _settings.FindProfile(selectedPrinter.Name);
                candidateIps.Add(prof?.LastKnownIp);
                candidateIps.Add(prof?.ManualIp);
            }

            foreach (var p in _currentPrinters.Where(p => p.IsNetworkPrinter))
            {
                candidateIps.Add(p.IpAddress);
                candidateIps.Add(_printerService.GetRegistryDetectedIp(p.PortName));
            }

            var scanners = await _scannerService.DiscoverScannersAsync(candidateIps, _watchdog);
            _cmbScanners.Items.Clear();
            foreach (var s in scanners)
            {
                _cmbScanners.Items.Add(s);
            }

            if (_cmbScanners.Items.Count > 0)
            {
                _cmbScanners.SelectedIndex = 0;
                SyncScannerCapabilityControls();
                _lblScanStatus.Text = L10n.T(
                    $"Ditemukan {scanners.Count} perangkat scanner. Siap digunakan.",
                    $"Found {scanners.Count} scanner device(s). Ready.");
            }
            else
            {
                _lblScannerCaps.Text = L10n.T("Tidak ada scanner terdeteksi.", "No scanner detected.");
                _lblScanStatus.Text = L10n.T(
                    "Scanner tidak ditemukan. Pastikan printer/scanner menyala & terhubung ke WiFi yang sama.",
                    "No scanner found. Make sure the printer/scanner is powered on & on the same WiFi.");
            }
        }
        catch (Exception ex)
        {
            _lblScanStatus.Text = L10n.T($"Gagal mencari scanner: {ex.Message}", $"Failed to search scanners: {ex.Message}");
        }
        finally
        {
            _btnRefreshScanners.Enabled = true;
        }
    }

    private ScanSource GetSelectedScanSource() => _cmbSource.SelectedIndex switch
    {
        1 => ScanSource.Flatbed,
        2 => ScanSource.Feeder,
        _ => ScanSource.Auto
    };

    private async void SyncScannerCapabilityControls()
    {
        if (_cmbScanners.SelectedItem is not ScannerDeviceInfo dev)
            return;

        var selectedSource = GetSelectedScanSource();
        var capsLookupSource = selectedSource == ScanSource.Feeder ? ScanSource.Feeder : ScanSource.Flatbed;

        if (dev.IsEscl && dev.Capabilities != null)
        {
            var caps = dev.Capabilities;
            // In Auto mode, prefer resolutions supported by BOTH Platen & ADF so switching is always seamless
            var supportedDpis = selectedSource == ScanSource.Auto && caps.SupportsAdf
                ? caps.PlatenResolutions.Intersect(caps.AdfResolutions).OrderBy(x => x).ToList()
                : caps.GetSupportedResolutions(capsLookupSource);
            if (supportedDpis.Count == 0)
                supportedDpis = caps.GetSupportedResolutions(capsLookupSource);

            int currentDpi = GetSelectedDpiValue();
            PopulateDpiChoices(supportedDpis, currentDpi > 0 ? currentDpi : 300);

            _chkDuplex.Enabled = caps.SupportsDuplex && selectedSource is ScanSource.Auto or ScanSource.Feeder;
            if (!_chkDuplex.Enabled) _chkDuplex.Checked = false;

            _chkManualMultiPage.Enabled = selectedSource is ScanSource.Auto or ScanSource.Flatbed;
            if (!_chkManualMultiPage.Enabled) _chkManualMultiPage.Checked = false;

            var (_, maxW, _, maxH) = caps.GetBounds(capsLookupSource);
            int maxWmm = (int)Math.Round(maxW * 25.4 / 300.0);
            int maxHmm = (int)Math.Round(maxH * 25.4 / 300.0);
            var adfLabel = caps.SupportsAdf
                ? (caps.SupportsDuplex ? "Flatbed + ADF Duplex" : "Flatbed + ADF")
                : "Flatbed only";

            var baseInfo = $"eSCL v{caps.Version} | Max: {maxWmm}x{maxHmm}mm | {adfLabel} | DPI: {string.Join(",", supportedDpis)}";
            _lblScannerCaps.Text = baseInfo;
            _lblScannerCaps.ForeColor = Color.FromArgb(22, 163, 74);

            // Live ADF paper tray indicator
            if (caps.SupportsAdf && !string.IsNullOrWhiteSpace(dev.EsclBaseUrl))
            {
                var (_, adfState) = await _scannerService.GetEsclStatusAsync(dev.EsclBaseUrl);
                if (!IsDisposed && ReferenceEquals(_cmbScanners.SelectedItem, dev) && !string.IsNullOrWhiteSpace(adfState))
                {
                    if (adfState.Contains("Loaded", StringComparison.OrdinalIgnoreCase))
                    {
                        _lblScannerCaps.Text = baseInfo + L10n.T("  |  Tray Atas (ADF): ADA KERTAS", "  |  Top ADF: PAPER LOADED");
                        _lblScannerCaps.ForeColor = Color.FromArgb(37, 99, 235);
                    }
                    else if (adfState.Contains("Empty", StringComparison.OrdinalIgnoreCase))
                    {
                        _lblScannerCaps.Text = baseInfo + L10n.T("  |  Tray Atas (ADF): Kosong (akan pakai Kaca)", "  |  Top ADF: Empty (will use Flatbed)");
                    }
                }
            }
        }
        else
        {
            PopulateDpiChoices([150, 200, 300, 600], 300);
            _chkDuplex.Enabled = false;
            _chkDuplex.Checked = false;
            _chkManualMultiPage.Enabled = selectedSource is ScanSource.Auto or ScanSource.Flatbed;
            _lblScannerCaps.Text = L10n.T(
                "Driver Windows WIA (mendukung scan standar Windows).",
                "Windows WIA driver (supports standard Windows scanning).");
            _lblScannerCaps.ForeColor = Color.FromArgb(71, 85, 105);
        }
    }

    private sealed record DpiChoice(int Dpi, string Label)
    {
        public override string ToString() => Label;
    }

    private void PopulateDpiChoices(List<int> dpis, int preferredDpi)
    {
        _cmbDpi.Items.Clear();
        int bestIdx = 0;
        int bestDiff = int.MaxValue;

        for (int i = 0; i < dpis.Count; i++)
        {
            int dpi = dpis[i];
            string desc = dpi switch
            {
                <= 150 => L10n.T($"{dpi} DPI (Cepat / Draft)", $"{dpi} DPI (Fast / Draft)"),
                <= 200 => L10n.T($"{dpi} DPI (Cepat & Jelas)", $"{dpi} DPI (Fast & Clear)"),
                <= 300 => L10n.T($"{dpi} DPI (Standar Dokumen)", $"{dpi} DPI (Document Standard)"),
                <= 600 => L10n.T($"{dpi} DPI (Tajam / Foto)", $"{dpi} DPI (High / Photo)"),
                _ => L10n.T($"{dpi} DPI (Ultra Tajam - Lambat)", $"{dpi} DPI (Ultra High - Slow)")
            };
            _cmbDpi.Items.Add(new DpiChoice(dpi, desc));

            int diff = Math.Abs(dpi - preferredDpi);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }

        if (_cmbDpi.Items.Count > 0)
            _cmbDpi.SelectedIndex = bestIdx;
    }

    private int GetSelectedDpiValue() =>
        _cmbDpi.SelectedItem is DpiChoice choice ? choice.Dpi : 300;

    private async Task RunScanAsync()
    {
        if (_cmbScanners.SelectedItem is not ScannerDeviceInfo device)
        {
            MessageBox.Show(
                L10n.T("Pilih perangkat scanner terlebih dahulu (klik Refresh Scanner).", "Please select a scanner device first (click Refresh Scanner)."),
                "Scanner",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        _btnScanNow.Enabled = false;
        _btnCancelScan.Enabled = true;
        _btnOpenLastScan.Enabled = false;

        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        var dpi = GetSelectedDpiValue();
        var color = _cmbColor.SelectedIndex switch
        {
            1 => ScanColorMode.Grayscale,
            2 => ScanColorMode.BlackAndWhite,
            _ => ScanColorMode.Color
        };
        var source = GetSelectedScanSource();
        var paperSize = _cmbPaperSize.SelectedIndex switch
        {
            1 => ScanPaperSize.F4Folio,
            2 => ScanPaperSize.A3,
            3 => ScanPaperSize.Letter,
            4 => ScanPaperSize.Legal,
            5 => ScanPaperSize.FullArea,
            _ => ScanPaperSize.A4
        };
        var format = _cmbFormat.SelectedIndex switch
        {
            1 => ScanOutputFormat.Jpg,
            2 => ScanOutputFormat.Png,
            _ => ScanOutputFormat.Pdf
        };
        var grouping = _cmbFileGrouping.SelectedIndex == 1
            ? ScanFileGrouping.SeparateFilesPerPage
            : ScanFileGrouping.SingleFile;

        var folder = string.IsNullOrWhiteSpace(_txtScanFolder.Text)
            ? _settings.ScanOutputFolder
            : _txtScanFolder.Text.Trim();

        var options = new ScanOptions
        {
            Device = device,
            ResolutionDpi = dpi,
            ColorMode = color,
            Source = source,
            Duplex = _chkDuplex.Checked,
            PaperSize = paperSize,
            OutputFormat = format,
            FileGrouping = grouping,
            OutputFolder = folder
        };

        var progress = new Progress<string>(msg => _lblScanStatus.Text = msg);

        try
        {
            var allPages = new List<byte[]>();
            var (firstBatch, effectiveDpi, usedSource) = await _scannerService.AcquireRawPagesAsync(options, progress, _scanCts.Token);
            allPages.AddRange(firstBatch);

            // If scanning manually on Flatbed glass and user enabled Multi-Page Manual mode, prompt for additional sheets
            if (usedSource == ScanSource.Flatbed && _chkManualMultiPage.Checked)
            {
                var nextOptions = new ScanOptions
                {
                    Device = options.Device,
                    ResolutionDpi = effectiveDpi,
                    ColorMode = options.ColorMode,
                    Source = ScanSource.Flatbed,
                    Duplex = false,
                    PaperSize = options.PaperSize,
                    OutputFormat = options.OutputFormat,
                    FileGrouping = options.FileGrouping,
                    OutputFolder = options.OutputFolder
                };

                while (true)
                {
                    var addMore = MessageBox.Show(
                        L10n.T(
                            $"Halaman ke-{allPages.Count} selesai dipindai dari Kaca (Flatbed).\n\nTaruh halaman berikutnya di kaca lalu klik 'Yes' untuk lanjut scan, atau klik 'No' untuk selesai & menyimpan ({allPages.Count} halaman).",
                            $"Page {allPages.Count} scanned from Flatbed.\n\nPlace the next page on the glass and click 'Yes' to scan another page, or 'No' to finish & save ({allPages.Count} page(s))."),
                        L10n.T("Scan Multi-Halaman Manual", "Manual Multi-Page Scan"),
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);

                    if (addMore != DialogResult.Yes) break;

                    var (morePages, _, _) = await _scannerService.AcquireRawPagesAsync(nextOptions, progress, _scanCts.Token);
                    allPages.AddRange(morePages);
                }
            }

            var result = await _scannerService.SaveScannedPagesAsync(allPages, options, effectiveDpi, usedSource, progress, _scanCts.Token);
            _lastScannedFile = result.PrimaryFile;
            _btnOpenLastScan.Enabled = !string.IsNullOrWhiteSpace(_lastScannedFile);

            var srcLabel = result.UsedSource == ScanSource.Feeder
                ? L10n.T("Tray Atas / ADF", "Top ADF")
                : L10n.T("Kaca / Flatbed", "Flatbed");

            var fileDesc = result.OutputFiles.Count > 1
                ? L10n.T($"{result.OutputFiles.Count} file terpisah ({Path.GetFileName(result.PrimaryFile)} dst.)", $"{result.OutputFiles.Count} separate files ({Path.GetFileName(result.PrimaryFile)}...)")
                : Path.GetFileName(result.PrimaryFile);

            var summary = L10n.T(
                $"Scan selesai [{srcLabel}] — {result.PageCount} halaman ({result.EffectiveDpi} DPI) -> {fileDesc}",
                $"Scan complete [{srcLabel}] — {result.PageCount} page(s) ({result.EffectiveDpi} DPI) -> {fileDesc}");
            _lblScanStatus.Text = summary;
            _lblScanStatus.ForeColor = Color.FromArgb(22, 163, 74);
            AppendLog($"[Scan] {summary} -> {result.PrimaryFile}");

            // Refresh live ADF paper status indicator after scanning
            SyncScannerCapabilityControls();
        }
        catch (OperationCanceledException)
        {
            _lblScanStatus.Text = L10n.T("Scan dibatalkan oleh pengguna.", "Scan cancelled by user.");
            _lblScanStatus.ForeColor = Color.FromArgb(217, 119, 6);
            AppendLog("[Scan] Dibatalkan oleh pengguna.");
        }
        catch (Exception ex)
        {
            _lblScanStatus.Text = L10n.T($"Scan gagal: {ex.Message}", $"Scan failed: {ex.Message}");
            _lblScanStatus.ForeColor = Color.FromArgb(220, 38, 38);
            AppendLog($"[Scan Error] {ex.Message}");
            MessageBox.Show(L10n.T($"Gagal melakukan scan:\n{ex.Message}", $"Failed to scan:\n{ex.Message}"), "Scan Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _btnScanNow.Enabled = true;
            _btnCancelScan.Enabled = false;
            _scanCts?.Dispose();
            _scanCts = null;
        }
    }

    private async Task InstallPermanentAdminAsync()
    {
        var confirm = MessageBox.Show(
            L10n.T(
                "Fitur ini akan memasang Windows Scheduled Task dengan hak Administrator tertinggi agar:\n\n" +
                "1. Aplikasi otomatis jalan sebagai Admin saat Windows nyala TANPA popup UAC.\n" +
                "2. Shortcut 'WiFi Printer Guard (Admin)' dibuat di Desktop & Start Menu untuk buka manual TANPA popup UAC.\n" +
                "3. Auto-Heal, Restart Spooler, dan Auto-Sync IP Port berjalan mulus tanpa gangguan popup.\n\n" +
                "Windows akan meminta izin UAC 1 kali terakhir sekarang. Lanjutkan?",
                "This will register Windows Scheduled Tasks with Highest Privileges so:\n\n" +
                "1. App starts automatically as Admin on Windows login WITHOUT UAC prompts.\n" +
                "2. A 'WiFi Printer Guard (Admin)' shortcut is placed on Desktop & Start Menu for UAC-free manual launch.\n" +
                "3. Auto-Heal, Spooler Restart, and Port Auto-Sync run smoothly without prompts.\n\n" +
                "Windows will ask for UAC permission ONE last time now. Continue?"),
            L10n.T("Aktifkan Izin Admin Permanen", "Enable Permanent Admin"),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes) return;

        _btnInstallPermAdmin.Enabled = false;
        try
        {
            var (ok, msg) = await AdminPrivilegeService.InstallPermanentAdminAsync(_chkStartup.Checked, createShortcuts: true);
            AppendLog($"[Admin] {msg}");

            if (ok)
            {
                _settings.UseTaskSchedulerAdminStartup = true;
                _settings.StartWithWindows = _chkStartup.Checked;
                _settingsService.Save(_settings);
                UpdateAdminStatusUi();

                if (!AdminPrivilegeService.IsRunningAsAdmin())
                {
                    var restartNow = MessageBox.Show(
                        L10n.T(
                            $"{msg}\n\nIngin langsung restart aplikasi sekarang agar langsung masuk mode Administrator permanen?",
                            $"{msg}\n\nRestart the app right now to switch into permanent Administrator mode?"),
                        L10n.T("Izin Admin Permanen Aktif", "Permanent Admin Active"),
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);

                    if (restartNow == DialogResult.Yes)
                    {
                        if (AdminPrivilegeService.LaunchViaAdminTask(delayedForRestart: true))
                        {
                            _exitApplication();
                            return;
                        }
                    }
                }
                else
                {
                    MessageBox.Show(msg, L10n.T("Berhasil", "Success"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            else
            {
                MessageBox.Show(msg, L10n.T("Gagal", "Failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _btnInstallPermAdmin.Enabled = true;
        }
    }

    private async Task RemovePermanentAdminAsync()
    {
        var (ok, msg) = await AdminPrivilegeService.UninstallPermanentAdminAsync();
        AppendLog($"[Admin] {msg}");
        if (ok)
        {
            _settings.UseTaskSchedulerAdminStartup = false;
            _settingsService.Save(_settings);
            UpdateAdminStatusUi();
        }
        MessageBox.Show(msg, "Task Admin", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private async Task OptimizeWifiPowerAsync()
    {
        _btnOptimizeWifiPower.Enabled = false;
        try
        {
            var (ok, msg) = await AdminPrivilegeService.OptimizeWifiPowerSavingAsync();
            AppendLog($"[WiFi] {msg}");
            MessageBox.Show(msg, L10n.T("Optimasi WiFi Laptop", "Laptop WiFi Optimization"), MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally
        {
            _btnOptimizeWifiPower.Enabled = true;
        }
    }

    private void BrowseScanFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            SelectedPath = _txtScanFolder.Text
        };
        if (dlg.ShowDialog() == DialogResult.OK)
        {
            _txtScanFolder.Text = dlg.SelectedPath;
            _settings.ScanOutputFolder = dlg.SelectedPath;
            _settingsService.Save(_settings, updateStartupRegistry: false);
        }
    }

    private void OpenScanFolder()
    {
        var folder = string.IsNullOrWhiteSpace(_txtScanFolder.Text)
            ? _settings.ScanOutputFolder
            : _txtScanFolder.Text.Trim();
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }

    private void OpenLastScanFile()
    {
        if (!string.IsNullOrWhiteSpace(_lastScannedFile) && File.Exists(_lastScannedFile))
        {
            Process.Start(new ProcessStartInfo(_lastScannedFile) { UseShellExecute = true });
        }
    }

    private void OpenLogFile()
    {
        if (!File.Exists(_settingsService.LogFilePath))
        {
            File.WriteAllText(_settingsService.LogFilePath, string.Empty);
        }
        Process.Start(new ProcessStartInfo(_settingsService.LogFilePath) { UseShellExecute = true });
    }

    public void ShowTab(int index)
    {
        if (index >= 0 && index < _tabs.TabCount)
            _tabs.SelectedIndex = index;

        Show();
        WindowState = FormWindowState.Normal;
        BringToFront();
        TopMost = true;
        TopMost = false;
        Activate();
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
        _settingsService.AppendFileLog(line);

        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try { Invoke(() => AppendLogUiOnly(line)); } catch { /* ignore during close */ }
            return;
        }

        AppendLogUiOnly(line);
    }

    private void AppendLogUiOnly(string line)
    {
        if (IsDisposed || Disposing) return;
        if (++_logLineCount > 300)
        {
            var lines = _txtLog.Lines;
            _txtLog.Lines = lines.Skip(Math.Max(0, lines.Length - 200)).ToArray();
            _logLineCount = _txtLog.Lines.Length;
        }
        _txtLog.AppendText(line);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!AllowExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _scanCts?.Cancel();
        _monitorTimer.Stop();
        base.OnFormClosing(e);
    }
}
