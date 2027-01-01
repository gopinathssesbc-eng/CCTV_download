using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VbCctvDownloader
{
    public class MainForm : Form
    {
        private AppSettings _settings;
        private List<DownloadQueueRow> _queue;
        private List<ExportQueueRow> _exportQueue;
        private AutomationMap _automationMap;

        private CancellationTokenSource _batchCts;
        private CancellationTokenSource _convertCts;
        private TaskCompletionSource<string> _guidedDecision;

        private static readonly string[] Hours24 = Enumerable.Range(0, 24).Select(h => h.ToString("D2") + ":00").ToArray();
        private static readonly string[] CoachOptions = new[] { "DTC/TC/NDTC", "MC" };

        // Header / Elevation
        private Panel _pnlAdminBanner;
        private Label _lblStatusBadge;
        private ComboBox _cmbVmtVersion;

        // Tab 1: 1. Download (Simple manual IP Queue table)
        private TextBox _txtRawDir, _txtVmtPath, _txtUsername, _txtPassword;
        private CheckBox _chkShowPass, _chkRememberPass, _chkGuidedFallback;
        private DataGridView _dgvQueue;
        private Button _btnDownloadQueue, _btnStopBatch, _btnPingAll;
        private Panel _pnlGuidedBar;
        private Label _lblGuidedText;
        private Button _btnGuidedCopyIp, _btnGuidedContinue, _btnGuidedSkip;
        private ProgressBar _pbBatch;
        private RichTextBox _rtbLog;
        private string _currentGuidedIp = "";

        // Tab 2: 2. Export to MP4 (Office) — Multi-Row Export Queue
        private DataGridView _dgvExportQueue;
        private Button _btnAddExportRow, _btnDelExportRow, _btnClearExportRows;
        private Button _btnRunExportQueue, _btnStopExport;
        private ProgressBar _pbExport;
        private Label _lblExportSummary;
        private RichTextBox _rtbExportLog;

        // Tab 3: 3. Test Actions
        private RichTextBox _rtbTestLog;
        private Label _lblTestContext;

        // Tab 4: Inspector & Map
        private TextBox _txtDumpOutput, _txtMapJson;
        private Label _lblInspectorStatus;

        // Tab 5: Logs & Info
        private TextBox _txtEnvInfo, _txtVmtLogTail;

        public MainForm()
        {
            _settings = Storage.LoadSettings();
            _queue = Storage.LoadQueue();
            _exportQueue = Storage.LoadExportQueue();
            _automationMap = Storage.LoadAutomationMap();

            if (_exportQueue.Count == 0 && !string.IsNullOrWhiteSpace(_settings.RawSourceFolder))
            {
                _exportQueue.Add(new ExportQueueRow
                {
                    Enabled = true,
                    RawFolder = _settings.RawSourceFolder,
                    ExportFolder = _settings.Mp4ExportFolder,
                    CamerasCsv = string.IsNullOrWhiteSpace(_settings.SelectedCamera) ? "ALL (All Cameras)" : _settings.SelectedCamera,
                    Status = "Ready"
                });
            }

            InitializeUi();
            LoadQueueIntoGrid();
            LoadExportQueueIntoGrid();
            RefreshEnvironmentInfo();
            Log("Ready. Click '+ Add New Row', enter IP, tick cameras, pick 24-hour From/To and Date, then click 'Download'.");
        }

        private void InitializeUi()
        {
            Text = "VB CCTV Downloader — VMT_M Assistant (Download / Export / Test)";
            Size = new Size(1180, 780);
            MinimumSize = new Size(980, 640);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            BackColor = Color.FromArgb(245, 247, 250);

            // Header
            var pnlHeader = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(22, 54, 99) };
            pnlHeader.Controls.Add(new Label
            {
                Text = "VB CCTV Downloader",
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                Location = new Point(16, 8),
                AutoSize = true
            });
            pnlHeader.Controls.Add(new Label
            {
                Text = "Part 1: Download Raw (On Train / NVR)   •   Part 2: Export MP4 (Office / Offline)   •   Part 3: Test Snippets",
                ForeColor = Color.FromArgb(196, 214, 240),
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(18, 33),
                AutoSize = true
            });
            var lblVer = new Label
            {
                Text = "VMT Version:",
                ForeColor = Color.FromArgb(220, 232, 248),
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(pnlHeader.Width - 310, 19)
            };
            _cmbVmtVersion = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Size = new Size(66, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(pnlHeader.Width - 224, 16)
            };
            _cmbVmtVersion.Items.AddRange(new object[] { "0C", "0E" });
            string savedVer = (_settings.VmtVersionMode ?? "0C").Trim().ToUpperInvariant();
            _cmbVmtVersion.SelectedItem = (savedVer == "0E" || savedVer == "OE") ? "0E" : "0C";
            _cmbVmtVersion.SelectedIndexChanged += (s, e) =>
            {
                if (_cmbVmtVersion.SelectedItem == null) return;
                _settings.VmtVersionMode = _cmbVmtVersion.SelectedItem.ToString();
                Storage.SaveJson(Storage.SettingsPath, _settings);
                Log("VMT_M version selected: " + _settings.VmtVersionMode);
            };

            _lblStatusBadge = new Label
            {
                Text = VmtAutomation.IsRunAsAdministrator() ? "ELEVATED (ADMIN)" : "STANDARD MODE",
                ForeColor = Color.White,
                BackColor = VmtAutomation.IsRunAsAdministrator() ? Color.FromArgb(25, 135, 84) : Color.FromArgb(204, 132, 0),
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Size = new Size(132, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(pnlHeader.Width - 150, 16)
            };
            pnlHeader.Controls.Add(lblVer);
            pnlHeader.Controls.Add(_cmbVmtVersion);
            pnlHeader.Controls.Add(_lblStatusBadge);
            pnlHeader.Resize += (s, e) =>
            {
                _lblStatusBadge.Left = pnlHeader.Width - _lblStatusBadge.Width - 16;
                _cmbVmtVersion.Left = _lblStatusBadge.Left - _cmbVmtVersion.Width - 14;
                lblVer.Left = _cmbVmtVersion.Left - lblVer.Width - 6;
            };

            // Admin banner
            _pnlAdminBanner = new Panel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Color.FromArgb(255, 243, 205),
                Visible = !VmtAutomation.IsRunAsAdministrator()
            };
            _pnlAdminBanner.Controls.Add(new Label
            {
                Text = "VMT_M runs as Administrator. Click 'Restart as Admin' so Download, Export, and Test actions can click inside VMT_M.",
                ForeColor = Color.FromArgb(102, 77, 3),
                Location = new Point(16, 9),
                AutoSize = true
            });
            var btnElevate = new Button
            {
                Text = "Restart as Admin",
                Size = new Size(126, 24),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(_pnlAdminBanner.Width - 142, 6),
                BackColor = Color.FromArgb(180, 110, 0),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat
            };
            btnElevate.Click += (s, e) =>
            {
                SaveAllState();
                if (VmtAutomation.RestartAsAdministrator()) Close();
                else MessageBox.Show("Elevation was cancelled or failed.", "Restart as Admin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            _pnlAdminBanner.Controls.Add(btnElevate);
            _pnlAdminBanner.Resize += (s, e) => btnElevate.Left = _pnlAdminBanner.Width - btnElevate.Width - 16;

            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6), Font = new Font("Segoe UI", 9.5f) };
            tabs.SelectedIndexChanged += (s, e) => RefreshTestContextLabel();

            var tabDownload = new TabPage("1. Download (On Train)") { BackColor = Color.FromArgb(245, 247, 250) };
            var tabExport = new TabPage("2. Export to MP4 (Office)") { BackColor = Color.FromArgb(245, 247, 250) };
            var tabTest = new TabPage("3. Test Actions") { BackColor = Color.FromArgb(245, 247, 250) };
            var tabInspect = new TabPage("Inspector && Map") { BackColor = Color.FromArgb(245, 247, 250) };
            var tabLogs = new TabPage("Logs && Info") { BackColor = Color.FromArgb(245, 247, 250) };

            BuildDownloadTab(tabDownload);
            BuildExportTab(tabExport);
            BuildTestTab(tabTest);
            BuildInspectorTab(tabInspect);
            BuildLogsTab(tabLogs);

            tabs.TabPages.AddRange(new[] { tabDownload, tabExport, tabTest, tabInspect, tabLogs });

            Controls.Add(tabs);
            Controls.Add(_pnlAdminBanner);
            Controls.Add(pnlHeader);

            FormClosing += (s, e) => SaveAllState();
        }

        // =========================================================================
        // TAB 1: Clean Manual Queue Table Only
        // =========================================================================
        private void BuildDownloadTab(TabPage page)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));  // Compact raw folder + VMT login strip
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));   // Queue Table
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));  // Download / Stop / Progress / Guided
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));   // Activity Log

            // Row 0: Slim settings bar (Raw Save Folder + VMT login)
            var pnlTop = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(2, 6, 2, 2), WrapContents = false };
            pnlTop.Controls.Add(new Label { Text = "Raw Folder:", AutoSize = true, Margin = new Padding(2, 6, 2, 0), Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            _txtRawDir = new TextBox { Width = 280, Text = _settings.OutputRootFolder, Margin = new Padding(2, 2, 2, 0) };
            var btnBrowseRaw = new Button { Text = "...", Width = 32, Height = 24, Margin = new Padding(0, 1, 12, 0) };
            btnBrowseRaw.Click += (s, e) => { BrowseFolder(_txtRawDir); };

            pnlTop.Controls.Add(new Label { Text = "VMT:", AutoSize = true, Margin = new Padding(2, 6, 2, 0) });
            _txtVmtPath = new TextBox { Width = 135, Text = _settings.VmtExePath, Margin = new Padding(0, 2, 10, 0) };
            pnlTop.Controls.Add(new Label { Text = "User:", AutoSize = true, Margin = new Padding(2, 6, 2, 0) });
            _txtUsername = new TextBox { Width = 72, Text = _settings.Username, Margin = new Padding(0, 2, 8, 0) };
            pnlTop.Controls.Add(new Label { Text = "Pass:", AutoSize = true, Margin = new Padding(2, 6, 2, 0) });
            _txtPassword = new TextBox { Width = 78, Text = _settings.Password, UseSystemPasswordChar = true, Margin = new Padding(0, 2, 6, 0) };
            _chkShowPass = new CheckBox { Text = "Show", AutoSize = true, Margin = new Padding(0, 5, 6, 0) };
            _chkShowPass.CheckedChanged += (s, e) => _txtPassword.UseSystemPasswordChar = !_chkShowPass.Checked;
            _chkRememberPass = new CheckBox { Text = "Save", AutoSize = true, Checked = _settings.RememberCredentials, Margin = new Padding(0, 5, 10, 0) };
            _chkGuidedFallback = new CheckBox { Text = "Pause if UI differs", AutoSize = true, Checked = _settings.GuidedFallbackOnUnmatchedUi, Margin = new Padding(0, 5, 0, 0) };

            pnlTop.Controls.AddRange(new Control[] { _txtRawDir, btnBrowseRaw, _txtVmtPath, _txtUsername, _txtPassword, _chkShowPass, _chkRememberPass, _chkGuidedFallback });
            // Re-order properly inside FlowLayoutPanel
            pnlTop.Controls.Clear();
            pnlTop.Controls.Add(new Label { Text = "Raw Folder:", AutoSize = true, Margin = new Padding(2, 6, 2, 0), Font = new Font("Segoe UI", 9f, FontStyle.Bold) });
            pnlTop.Controls.Add(_txtRawDir);
            pnlTop.Controls.Add(btnBrowseRaw);
            pnlTop.Controls.Add(new Label { Text = "VMT:", AutoSize = true, Margin = new Padding(4, 6, 2, 0) });
            pnlTop.Controls.Add(_txtVmtPath);
            pnlTop.Controls.Add(new Label { Text = "User:", AutoSize = true, Margin = new Padding(4, 6, 2, 0) });
            pnlTop.Controls.Add(_txtUsername);
            pnlTop.Controls.Add(new Label { Text = "Pass:", AutoSize = true, Margin = new Padding(4, 6, 2, 0) });
            pnlTop.Controls.Add(_txtPassword);
            pnlTop.Controls.Add(_chkShowPass);
            pnlTop.Controls.Add(_chkRememberPass);
            pnlTop.Controls.Add(_chkGuidedFallback);

            // Row 1: Manual Download Queue Table
            var grpTable = new GroupBox { Text = "Download Queue — Add rows, enter IP, tick cameras, select 24-hour From/To and Date", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(22, 54, 99) };
            var pnlToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(4, 4, 4, 2) };
            var nf = new Font("Segoe UI", 9f, FontStyle.Regular);

            var btnAddRow = new Button
            {
                Text = "+ Add New Row",
                Size = new Size(124, 28),
                BackColor = Color.FromArgb(25, 135, 84),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            btnAddRow.Click += (s, e) => AddNewQueueRow();

            var btnDelRow = new Button { Text = "Delete Selected Row", Size = new Size(138, 28), Font = nf };
            btnDelRow.Click += (s, e) => DeleteSelectedQueueRow();

            var btnClearRows = new Button { Text = "Clear All", Size = new Size(78, 28), Font = nf };
            btnClearRows.Click += (s, e) =>
            {
                if (_queue.Count == 0) return;
                if (MessageBox.Show("Clear all rows in the table?", "Clear All", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _queue.Clear();
                    _dgvQueue.Rows.Clear();
                    Storage.SaveQueue(_queue);
                }
            };

            var btnIpRef = new Button { Text = "IP Reference (BU1/2/5/6)", Size = new Size(164, 28), BackColor = Color.FromArgb(224, 238, 255), Font = nf };
            btnIpRef.Click += (s, e) => ShowIpReferencePopup();

            _btnPingAll = new Button { Text = "Ping All IPs", Size = new Size(96, 28), BackColor = Color.FromArgb(230, 240, 252), Font = nf };
            _btnPingAll.Click += async (s, e) => await PingQueueIpsAsync();

            pnlToolbar.Controls.AddRange(new Control[] { btnAddRow, btnDelRow, btnClearRows, btnIpRef, _btnPingAll });

            _dgvQueue = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                Font = new Font("Segoe UI", 9.5f),
                RowTemplate = { Height = 28 }
            };

            _dgvQueue.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "Run", FillWeight = 32 });
            _dgvQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "IpAddress", HeaderText = "IP Address", FillWeight = 108 });

            var colCoach = new DataGridViewComboBoxColumn { Name = "CoachGroup", HeaderText = "Coach", FillWeight = 88, FlatStyle = FlatStyle.Flat };
            colCoach.Items.AddRange(CoachOptions);
            _dgvQueue.Columns.Add(colCoach);

            _dgvQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cameras", HeaderText = "Selected Cameras", ReadOnly = true, FillWeight = 152 });
            _dgvQueue.Columns.Add(new DataGridViewButtonColumn { Name = "TickCams", HeaderText = "Tick", Text = "Tick Cams...", UseColumnTextForButtonValue = true, FillWeight = 78 });

            var colFrom = new DataGridViewComboBoxColumn { Name = "FromHour", HeaderText = "From (24h)", FillWeight = 74, FlatStyle = FlatStyle.Flat };
            colFrom.Items.AddRange(Hours24);
            _dgvQueue.Columns.Add(colFrom);

            var colTo = new DataGridViewComboBoxColumn { Name = "ToHour", HeaderText = "To (24h)", FillWeight = 74, FlatStyle = FlatStyle.Flat };
            colTo.Items.AddRange(Hours24);
            _dgvQueue.Columns.Add(colTo);

            _dgvQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Date", HeaderText = "Date (dd-MM-yyyy)", FillWeight = 104 });
            _dgvQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Ping", HeaderText = "Ping", ReadOnly = true, FillWeight = 82 });
            _dgvQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", ReadOnly = true, FillWeight = 105 });

            _dgvQueue.CellContentClick += DgvQueue_CellContentClick;
            _dgvQueue.CellEndEdit += DgvQueue_CellEndEdit;
            _dgvQueue.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_dgvQueue.IsCurrentCellDirty && (_dgvQueue.CurrentCell is DataGridViewComboBoxCell || _dgvQueue.CurrentCell is DataGridViewCheckBoxCell))
                    _dgvQueue.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _dgvQueue.DataError += (s, e) => { e.ThrowException = false; };
            _dgvQueue.CellToolTipTextNeeded += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _dgvQueue.Rows[e.RowIndex].Cells[e.ColumnIndex].Value != null)
                    e.ToolTipText = _dgvQueue.Rows[e.RowIndex].Cells[e.ColumnIndex].Value.ToString();
            };

            grpTable.Controls.Add(_dgvQueue);
            grpTable.Controls.Add(pnlToolbar);

            // Row 2: Run bar + guided bar
            var pnlRun = new Panel { Dock = DockStyle.Fill };
            _btnDownloadQueue = new Button
            {
                Text = "Download (One by One)",
                Location = new Point(2, 4),
                Size = new Size(216, 34),
                BackColor = Color.FromArgb(24, 90, 175),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            _btnDownloadQueue.Click += async (s, e) => await StartQueueDownloadAsync();

            _btnStopBatch = new Button { Text = "Stop", Location = new Point(226, 4), Size = new Size(76, 34), Enabled = false };
            _btnStopBatch.Click += (s, e) =>
            {
                if (_batchCts != null) _batchCts.Cancel();
                if (_guidedDecision != null) _guidedDecision.TrySetResult("stop");
                Log("Stop requested...");
            };

            _pbBatch = new ProgressBar { Location = new Point(312, 10), Size = new Size(820, 22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };

            _pnlGuidedBar = new Panel
            {
                Location = new Point(2, 44),
                Size = new Size(1132, 36),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.FromArgb(228, 240, 255),
                BorderStyle = BorderStyle.FixedSingle,
                Visible = false
            };
            _lblGuidedText = new Label { Location = new Point(10, 9), Size = new Size(760, 20), AutoEllipsis = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(18, 52, 102) };
            _btnGuidedCopyIp = new Button { Text = "Copy IP", Size = new Size(76, 24), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _btnGuidedCopyIp.Click += (s, e) => { if (!string.IsNullOrEmpty(_currentGuidedIp)) { Clipboard.SetText(_currentGuidedIp); Log("Copied IP: " + _currentGuidedIp); } };
            _btnGuidedContinue = new Button { Text = "Continue / Done", Size = new Size(124, 24), Anchor = AnchorStyles.Top | AnchorStyles.Right, BackColor = Color.FromArgb(25, 135, 84), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            _btnGuidedContinue.Click += (s, e) => { if (_guidedDecision != null) _guidedDecision.TrySetResult("continue"); };
            _btnGuidedSkip = new Button { Text = "Skip Row", Size = new Size(80, 24), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _btnGuidedSkip.Click += (s, e) => { if (_guidedDecision != null) _guidedDecision.TrySetResult("skip"); };
            _pnlGuidedBar.Controls.AddRange(new Control[] { _lblGuidedText, _btnGuidedCopyIp, _btnGuidedContinue, _btnGuidedSkip });
            _pnlGuidedBar.Resize += (s, e) =>
            {
                _btnGuidedSkip.Location = new Point(_pnlGuidedBar.Width - 88, 5);
                _btnGuidedContinue.Location = new Point(_btnGuidedSkip.Left - 130, 5);
                _btnGuidedCopyIp.Location = new Point(_btnGuidedContinue.Left - 82, 5);
                _lblGuidedText.Width = Math.Max(150, _btnGuidedCopyIp.Left - 18);
            };

            pnlRun.Controls.AddRange(new Control[] { _btnDownloadQueue, _btnStopBatch, _pbBatch, _pnlGuidedBar });
            pnlRun.Resize += (s, e) =>
            {
                _pbBatch.Width = Math.Max(140, pnlRun.ClientSize.Width - _pbBatch.Left - 4);
                _pnlGuidedBar.Width = pnlRun.ClientSize.Width - 6;
            };

            // Row 3: Terminal Output
            var grpLog = new GroupBox { Text = "Terminal (Live Updates)", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(22, 54, 99) };
            _rtbLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(14, 18, 24),
                ForeColor = Color.FromArgb(220, 232, 245),
                Font = new Font("Consolas", 9.25f),
                BorderStyle = BorderStyle.None
            };
            grpLog.Controls.Add(_rtbLog);

            layout.Controls.Add(pnlTop, 0, 0);
            layout.Controls.Add(grpTable, 0, 1);
            layout.Controls.Add(pnlRun, 0, 2);
            layout.Controls.Add(grpLog, 0, 3);
            page.Controls.Add(layout);
        }

        // =========================================================================
        // TAB 2: 2. Export to MP4 (Office - Multi-Row Export Queue)
        // =========================================================================
        private void BuildExportTab(TabPage page)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 60));   // Export Queue Table
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));   // Run Checked / Stop / Progress / Summary
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));   // Export Activity Log

            var grpTable = new GroupBox
            {
                Text = "Export Queue — Add rows, select Raw Folder & Export Location, review/pick detected cameras, and click Run",
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(20, 100, 60)
            };

            var pnlToolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(4, 4, 4, 2) };
            var nf = new Font("Segoe UI", 9f, FontStyle.Regular);

            _btnAddExportRow = new Button
            {
                Text = "+ Add New Row",
                Size = new Size(124, 28),
                BackColor = Color.FromArgb(25, 135, 84),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };
            _btnAddExportRow.Click += (s, e) => AddNewExportRow();

            _btnDelExportRow = new Button { Text = "Delete Selected Row", Size = new Size(138, 28), Font = nf };
            _btnDelExportRow.Click += (s, e) => DeleteSelectedExportRow();

            _btnClearExportRows = new Button { Text = "Clear All", Size = new Size(78, 28), Font = nf };
            _btnClearExportRows.Click += (s, e) =>
            {
                if (_exportQueue.Count == 0) return;
                if (MessageBox.Show("Clear all rows in the Export Queue?", "Clear All", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _exportQueue.Clear();
                    _dgvExportQueue.Rows.Clear();
                    Storage.SaveExportQueue(_exportQueue);
                }
            };

            var btnOpenOut = new Button { Text = "Open Export Folder", Size = new Size(138, 28), BackColor = Color.FromArgb(230, 240, 252), Font = nf };
            btnOpenOut.Click += (s, e) =>
            {
                var row = GetActiveExportRow();
                string dst = row != null && !string.IsNullOrWhiteSpace(row.ExportFolder) ? row.ExportFolder : _settings.Mp4ExportFolder;
                OpenFolder(dst);
            };

            pnlToolbar.Controls.AddRange(new Control[] { _btnAddExportRow, _btnDelExportRow, _btnClearExportRows, btnOpenOut });

            _dgvExportQueue = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                RowHeadersVisible = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                Font = new Font("Segoe UI", 9.5f),
                RowTemplate = { Height = 30 }
            };

            _dgvExportQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "RawFolder", HeaderText = "Raw File Folder", FillWeight = 165 });
            _dgvExportQueue.Columns.Add(new DataGridViewButtonColumn { Name = "BrowseRaw", HeaderText = "", Text = "...", UseColumnTextForButtonValue = true, FillWeight = 32 });
            _dgvExportQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "ExportFolder", HeaderText = "Export Location", FillWeight = 160 });
            _dgvExportQueue.Columns.Add(new DataGridViewButtonColumn { Name = "BrowseExport", HeaderText = "", Text = "...", UseColumnTextForButtonValue = true, FillWeight = 32 });
            _dgvExportQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cameras", HeaderText = "Cameras (Auto-Read from Folder)", ReadOnly = true, FillWeight = 190 });
            _dgvExportQueue.Columns.Add(new DataGridViewButtonColumn { Name = "PickCams", HeaderText = "Pick", Text = "Pick...", UseColumnTextForButtonValue = true, FillWeight = 56 });
            _dgvExportQueue.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Enabled", HeaderText = "Include", FillWeight = 46 });
            _dgvExportQueue.Columns.Add(new DataGridViewButtonColumn { Name = "RunRow", HeaderText = "Run", Text = "Run", UseColumnTextForButtonValue = true, FillWeight = 52 });
            _dgvExportQueue.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", ReadOnly = true, FillWeight = 140 });

            _dgvExportQueue.CellContentClick += DgvExportQueue_CellContentClick;
            _dgvExportQueue.CellEndEdit += DgvExportQueue_CellEndEdit;
            _dgvExportQueue.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (_dgvExportQueue.IsCurrentCellDirty && _dgvExportQueue.CurrentCell is DataGridViewCheckBoxCell)
                    _dgvExportQueue.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            _dgvExportQueue.DataError += (s, e) => { e.ThrowException = false; };
            _dgvExportQueue.CellToolTipTextNeeded += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _dgvExportQueue.Rows[e.RowIndex].Cells[e.ColumnIndex].Value != null)
                    e.ToolTipText = _dgvExportQueue.Rows[e.RowIndex].Cells[e.ColumnIndex].Value.ToString();
            };

            grpTable.Controls.Add(_dgvExportQueue);
            grpTable.Controls.Add(pnlToolbar);

            var pnlRun = new Panel { Dock = DockStyle.Fill };
            _btnRunExportQueue = new Button
            {
                Text = "Run Export (All Included Rows)",
                Location = new Point(2, 6),
                Size = new Size(236, 34),
                BackColor = Color.FromArgb(25, 135, 84),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            _btnRunExportQueue.Click += async (s, e) => await RunCheckedExportRowsAsync();

            _btnStopExport = new Button { Text = "Stop", Location = new Point(246, 6), Size = new Size(76, 34), Enabled = false };
            _btnStopExport.Click += (s, e) => { if (_convertCts != null) _convertCts.Cancel(); Log("Export stop requested..."); };

            _pbExport = new ProgressBar { Location = new Point(332, 12), Size = new Size(280, 22) };
            _lblExportSummary = new Label
            {
                Text = "Click '+ Add New Row' or click 'Run' on any row (VMT_M opens automatically if not running).",
                Location = new Point(622, 14),
                Size = new Size(510, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                AutoEllipsis = true,
                ForeColor = Color.FromArgb(55, 65, 81),
                Font = nf
            };

            pnlRun.Controls.AddRange(new Control[] { _btnRunExportQueue, _btnStopExport, _pbExport, _lblExportSummary });
            pnlRun.Resize += (s, e) => _lblExportSummary.Width = Math.Max(160, pnlRun.ClientSize.Width - _lblExportSummary.Left - 4);

            var grpExportLog = new GroupBox { Text = "Export Activity Log", Dock = DockStyle.Fill };
            _rtbExportLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(18, 24, 34),
                ForeColor = Color.FromArgb(220, 232, 245),
                Font = new Font("Consolas", 9f),
                BorderStyle = BorderStyle.None
            };
            grpExportLog.Controls.Add(_rtbExportLog);

            layout.Controls.Add(grpTable, 0, 0);
            layout.Controls.Add(pnlRun, 0, 1);
            layout.Controls.Add(grpExportLog, 0, 2);
            page.Controls.Add(layout);
        }

        // =========================================================================
        // TAB 3: 3. Test Actions
        // =========================================================================
        private void BuildTestTab(TabPage page)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 250));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _lblTestContext = new Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 54, 99),
                BackColor = Color.FromArgb(228, 240, 255),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0)
            };

            var grpTests = new GroupBox { Text = "Click Any Action Below to Test That Step Individually (Download: 1–9 | Export: 10–14 | Inspect: 15)", Dock = DockStyle.Fill };
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5, Padding = new Padding(8) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            for (int r = 0; r < 5; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 20f));

            AddTestBtn(grid, 0, 0, "1. Launch / Attach VMT_M", () =>
            {
                var p = VmtAutomation.EnsureVmtRunning(_settings, TestLog);
                return UiStepResult.Ok("PASS: VMT_M running (PID " + p.Id + ").");
            });
            AddTestBtn(grid, 1, 0, "2. Auto-Login (USER LOGIN)", () =>
            {
                Invoke(new Action(SaveAllState));
                var p = VmtAutomation.EnsureVmtRunning(_settings, TestLog);
                return VmtAutomation.TryAutoLogin(p, _settings, _automationMap, TestLog, CancellationToken.None);
            });
            AddTestBtn(grid, 2, 0, "3. Ping Selected Row IP", () =>
            {
                var row = GetActiveQueueRow();
                string ip = row != null ? row.IpAddress : "";
                if (string.IsNullOrWhiteSpace(ip)) return UiStepResult.Fail("Selected row has no IP address.");
                using (var ping = new Ping())
                {
                    var rep = ping.Send(ip.Trim(), 1500);
                    return rep.Status == IPStatus.Success
                        ? UiStepResult.Ok("PASS: Ping " + ip + " OK (" + rep.RoundtripTime + "ms).")
                        : UiStepResult.Fail("FAIL: Ping " + ip + " -> " + rep.Status);
                }
            });

            AddTestBtn(grid, 0, 1, "4. Open NVR -> Connection Settings", () =>
                VmtAutomation.TestOpenConnectionSettings(VmtAutomation.FindVmtProcess(), TestLog));
            AddTestBtn(grid, 1, 1, "5. Fill IP + Test (NVR OK/Error)", () =>
            {
                var row = GetActiveQueueRow();
                return VmtAutomation.ConnectAndTestNvr(VmtAutomation.FindVmtProcess(), row != null ? row.IpAddress : "", _settings, TestLog, CancellationToken.None);
            });
            AddTestBtn(grid, 2, 1, "6. Check ffmpeg.exe", () =>
                File.Exists(_settings.FfmpegPath)
                    ? UiStepResult.Ok("PASS: Found " + _settings.FfmpegPath)
                    : UiStepResult.Fail("FAIL: Missing " + _settings.FfmpegPath));

            AddTestBtn(grid, 0, 2, "7. Open Download + 'Select an hour'", () =>
                VmtAutomation.TestOpenDownloadAndSelectHour(VmtAutomation.FindVmtProcess(), TestLog));
            AddTestBtn(grid, 1, 2, "8. Select Day + From Hour (Tree)", () =>
            {
                var row = GetActiveQueueRow();
                if (row == null) return UiStepResult.Fail("Add/select a row in Tab 1 first.");
                DateTime start, end;
                if (!TryParseRowDates(row, out start, out end)) return UiStepResult.Fail("Invalid Date/Hour on selected row.");
                return VmtAutomation.TestSelectDateAndHour(VmtAutomation.FindVmtProcess(), start, TestLog);
            });
            AddTestBtn(grid, 2, 2, "9. Search Cameras & Match Ticked", () =>
            {
                var row = GetActiveQueueRow();
                string coach = row != null ? row.CoachGroup : "DTC/TC/NDTC";
                string cams = row != null ? row.CamerasCsv : "ALL (All Cameras)";
                return VmtAutomation.TestSearchAndMatchCamera(VmtAutomation.FindVmtProcess(), coach, cams, TestLog);
            });

            AddTestBtn(grid, 0, 3, "10. Open Player -> Video Downloaded", () =>
                VmtAutomation.TestOpenPlayerVideoDownloaded(VmtAutomation.FindVmtProcess(), TestLog));
            AddTestBtn(grid, 1, 3, "11. Set Video Path (txtVideoPath)", () =>
            {
                var erow = GetActiveExportRow();
                string src = erow != null && !string.IsNullOrWhiteSpace(erow.RawFolder) ? erow.RawFolder : _settings.RawSourceFolder;
                return VmtAutomation.TestSetPlayerRawPath(VmtAutomation.FindVmtProcess(), src, TestLog);
            });
            AddTestBtn(grid, 2, 3, "12. Click 'Open' & List Cameras", () =>
                VmtAutomation.TestClickOpenAndListCameras(VmtAutomation.FindVmtProcess(), TestLog));

            AddTestBtn(grid, 0, 4, "13. Select Camera & Click 'EXPORT'", () =>
            {
                var row = GetActiveQueueRow();
                string coach = row != null ? row.CoachGroup : "DTC/TC/NDTC";
                var erow = GetActiveExportRow();
                string cams = erow != null && !string.IsNullOrWhiteSpace(erow.CamerasCsv) ? erow.CamerasCsv : "ALL (All Cameras)";
                return VmtAutomation.TestSelectCameraAndClickExport(VmtAutomation.FindVmtProcess(), coach, cams, TestLog, _settings);
            });
            AddTestBtn(grid, 1, 4, "14. Full Export -> MP4 (Verify)", () =>
            {
                Invoke(new Action(SaveAllState));
                var erow = GetActiveExportRow();
                string src = erow != null && !string.IsNullOrWhiteSpace(erow.RawFolder) ? erow.RawFolder : _settings.RawSourceFolder;
                string dst = erow != null && !string.IsNullOrWhiteSpace(erow.ExportFolder) ? erow.ExportFolder : _settings.Mp4ExportFolder;
                string cams = erow != null && !string.IsNullOrWhiteSpace(erow.CamerasCsv) ? erow.CamerasCsv : "ALL (All Cameras)";
                var proc = VmtAutomation.EnsureVmtRunning(_settings, TestLog);
                return VmtAutomation.ExportRawFolderViaVmt(proc, src, dst, cams, null, null, _settings, TestLog, CancellationToken.None, null);
            });
            AddTestBtn(grid, 2, 4, "15. Dump Active VMT_M Controls", () =>
            {
                RunUiDump();
                return UiStepResult.Ok("PASS: Saved dump to " + Storage.UiDumpPath + " (see Inspector tab).");
            });

            grpTests.Controls.Add(grid);

            var grpTestLog = new GroupBox { Text = "Test Results Log", Dock = DockStyle.Fill };
            var pnlClear = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 30, FlowDirection = FlowDirection.RightToLeft };
            var btnClear = new Button { Text = "Clear Log", Size = new Size(80, 24) };
            btnClear.Click += (s, e) => _rtbTestLog.Clear();
            pnlClear.Controls.Add(btnClear);

            _rtbTestLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(18, 24, 34),
                ForeColor = Color.FromArgb(220, 232, 245),
                Font = new Font("Consolas", 9f),
                BorderStyle = BorderStyle.None
            };
            grpTestLog.Controls.Add(_rtbTestLog);
            grpTestLog.Controls.Add(pnlClear);

            layout.Controls.Add(_lblTestContext, 0, 0);
            layout.Controls.Add(grpTests, 0, 1);
            layout.Controls.Add(grpTestLog, 0, 2);
            page.Controls.Add(layout);
        }

        private void AddTestBtn(TableLayoutPanel grid, int col, int row, string label, Func<UiStepResult> action)
        {
            var btn = new Button
            {
                Text = label,
                Dock = DockStyle.Fill,
                Margin = new Padding(4),
                BackColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 54, 99)
            };
            btn.Click += async (s, e) =>
            {
                btn.Enabled = false;
                TestLog("=== Running: " + label + " ===");
                try
                {
                    var res = await Task.Run(action);
                    TestLog((res.Success ? "[PASS] " : "[FAIL] ") + res.Message);
                }
                catch (Exception ex) { TestLog("[ERROR] " + ex.Message); }
                finally { btn.Enabled = true; }
            };
            grid.Controls.Add(btn, col, row);
        }

        // =========================================================================
        // TAB 4: Inspector & Map
        // =========================================================================
        private void BuildInspectorTab(TabPage page)
        {
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 620, Padding = new Padding(10) };

            var grpLeft = new GroupBox { Text = "Live VMT_M UI Automation Inspector", Dock = DockStyle.Fill };
            var pnlBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(4) };
            var btnDump = new Button { Text = "Dump VMT_M Controls", Size = new Size(156, 28), BackColor = Color.FromArgb(24, 90, 175), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnDump.Click += (s, e) => RunUiDump();
            var btnCopyDump = new Button { Text = "Copy Dump", Size = new Size(92, 28) };
            btnCopyDump.Click += (s, e) => { if (!string.IsNullOrEmpty(_txtDumpOutput.Text)) Clipboard.SetText(_txtDumpOutput.Text); };
            pnlBtns.Controls.AddRange(new Control[] { btnDump, btnCopyDump });

            _lblInspectorStatus = new Label { Dock = DockStyle.Top, Height = 24, Text = "Run as Admin with VMT_M open to dump exact AutomationIds & button names.", Padding = new Padding(6, 4, 0, 0), ForeColor = Color.FromArgb(55, 65, 81) };
            _txtDumpOutput = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 8.5f), ReadOnly = true, BackColor = Color.White };
            grpLeft.Controls.Add(_txtDumpOutput);
            grpLeft.Controls.Add(_lblInspectorStatus);
            grpLeft.Controls.Add(pnlBtns);

            var grpRight = new GroupBox { Text = "Automation Selector Map (automation_map.json)", Dock = DockStyle.Fill };
            var pnlMapBtns = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(4) };
            var btnSaveMap = new Button { Text = "Save Map", Size = new Size(96, 28), BackColor = Color.FromArgb(25, 135, 84), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            btnSaveMap.Click += (s, e) =>
            {
                try
                {
                    File.WriteAllText(Storage.AutomationMapPath, _txtMapJson.Text);
                    _automationMap = Storage.LoadAutomationMap();
                    _lblInspectorStatus.Text = "Saved and reloaded automation_map.json.";
                }
                catch (Exception ex) { MessageBox.Show("Invalid JSON: " + ex.Message, "Save Map", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            };
            var btnResetMap = new Button { Text = "Reset Default", Size = new Size(106, 28) };
            btnResetMap.Click += (s, e) =>
            {
                _automationMap = new AutomationMap();
                Storage.SaveJson(Storage.AutomationMapPath, _automationMap);
                _txtMapJson.Text = File.ReadAllText(Storage.AutomationMapPath);
            };
            pnlMapBtns.Controls.AddRange(new Control[] { btnSaveMap, btnResetMap });

            _txtMapJson = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 8.5f), BackColor = Color.White, Text = File.Exists(Storage.AutomationMapPath) ? File.ReadAllText(Storage.AutomationMapPath) : "" };
            grpRight.Controls.Add(_txtMapJson);
            grpRight.Controls.Add(pnlMapBtns);

            split.Panel1.Controls.Add(grpLeft);
            split.Panel2.Controls.Add(grpRight);
            page.Controls.Add(split);
        }

        // =========================================================================
        // TAB 5: Logs & Info
        // =========================================================================
        private void BuildLogsTab(TabPage page)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(10) };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var grpEnv = new GroupBox { Text = "System & VMT_M Environment Check", Dock = DockStyle.Fill };
            _txtEnvInfo = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = new Font("Consolas", 9f), BackColor = Color.White, ScrollBars = ScrollBars.Vertical };
            var btnRefreshEnv = new Button { Text = "Refresh", Dock = DockStyle.Bottom, Height = 28 };
            btnRefreshEnv.Click += (s, e) => RefreshEnvironmentInfo();
            grpEnv.Controls.Add(_txtEnvInfo);
            grpEnv.Controls.Add(btnRefreshEnv);

            var grpVmtLog = new GroupBox { Text = "Recent C:\\VMT\\LogFile.txt Entries (last 40 lines)", Dock = DockStyle.Fill };
            _txtVmtLogTail = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = new Font("Consolas", 8.5f), BackColor = Color.White, ScrollBars = ScrollBars.Both, WordWrap = false };
            grpVmtLog.Controls.Add(_txtVmtLogTail);

            layout.Controls.Add(grpEnv, 0, 0);
            layout.Controls.Add(grpVmtLog, 0, 1);
            page.Controls.Add(layout);
        }

        // =========================================================================
        // Queue Table Logic
        // =========================================================================
        private void LoadQueueIntoGrid()
        {
            _dgvQueue.Rows.Clear();
            foreach (var r in _queue)
            {
                AddRowToGrid(r);
            }
        }

        private void AddRowToGrid(DownloadQueueRow r)
        {
            string coachVal = CoachOptions.Contains(r.CoachGroup) ? r.CoachGroup : "DTC/TC/NDTC";
            int idx = _dgvQueue.Rows.Add(
                r.Enabled,
                r.IpAddress ?? "",
                coachVal,
                r.CamerasCsv ?? "ALL (All Cameras)",
                "Tick Cams...",
                Hours24.Contains(r.FromHour) ? r.FromHour : "08:00",
                Hours24.Contains(r.ToHour) ? r.ToHour : "09:00",
                r.DateText ?? DateTime.Today.ToString("dd-MM-yyyy"),
                r.PingStatus ?? "Not checked",
                r.Status ?? "Ready");
            _dgvQueue.Rows[idx].Tag = r;
        }

        private void AddNewQueueRow()
        {
            var r = new DownloadQueueRow
            {
                Enabled = true,
                IpAddress = "",
                CoachGroup = "DTC/TC/NDTC",
                CamerasCsv = "ALL (All Cameras)",
                FromHour = DateTime.Now.Hour.ToString("D2") + ":00",
                ToHour = DateTime.Now.Hour.ToString("D2") + ":00",
                DateText = DateTime.Today.ToString("dd-MM-yyyy"),
                PingStatus = "Not checked",
                Status = "Ready"
            };
            _queue.Add(r);
            AddRowToGrid(r);
            int lastIdx = _dgvQueue.Rows.Count - 1;
            _dgvQueue.CurrentCell = _dgvQueue.Rows[lastIdx].Cells["IpAddress"];
            _dgvQueue.BeginEdit(true);
            Storage.SaveQueue(_queue);
        }

        private void DeleteSelectedQueueRow()
        {
            if (_dgvQueue.CurrentRow == null) return;
            int idx = _dgvQueue.CurrentRow.Index;
            if (idx >= 0 && idx < _queue.Count)
            {
                _queue.RemoveAt(idx);
                _dgvQueue.Rows.RemoveAt(idx);
                Storage.SaveQueue(_queue);
            }
        }

        private void SyncGridToQueue()
        {
            for (int i = 0; i < _dgvQueue.Rows.Count && i < _queue.Count; i++)
            {
                var gr = _dgvQueue.Rows[i];
                var r = _queue[i];
                r.Enabled = Convert.ToBoolean(gr.Cells["Enabled"].Value ?? false);
                r.IpAddress = Convert.ToString(gr.Cells["IpAddress"].Value ?? "").Trim();
                r.CoachGroup = Convert.ToString(gr.Cells["CoachGroup"].Value ?? "DTC/TC/NDTC").Trim();
                r.CamerasCsv = Convert.ToString(gr.Cells["Cameras"].Value ?? "ALL (All Cameras)").Trim();
                r.FromHour = Convert.ToString(gr.Cells["FromHour"].Value ?? "08:00").Trim();
                r.ToHour = Convert.ToString(gr.Cells["ToHour"].Value ?? "09:00").Trim();
                r.DateText = Convert.ToString(gr.Cells["Date"].Value ?? DateTime.Today.ToString("dd-MM-yyyy")).Trim();
            }
        }

        private void DgvQueue_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            if (_dgvQueue.Columns[e.ColumnIndex].Name == "TickCams")
            {
                var row = _queue[e.RowIndex];
                string picked = ShowMultiCameraPicker("Tick Cameras for " + (string.IsNullOrEmpty(row.IpAddress) ? "Row " + (e.RowIndex + 1) : row.IpAddress), row.CamerasCsv);
                if (picked != null)
                {
                    row.CamerasCsv = picked;
                    _dgvQueue.Rows[e.RowIndex].Cells["Cameras"].Value = picked;
                    Storage.SaveQueue(_queue);
                    RefreshTestContextLabel();
                }
            }
        }

        private void DgvQueue_CellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            SyncGridToQueue();
            Storage.SaveQueue(_queue);
            RefreshTestContextLabel();
        }

        private DownloadQueueRow GetActiveQueueRow()
        {
            SyncGridToQueue();
            if (_dgvQueue.CurrentRow != null && _dgvQueue.CurrentRow.Index >= 0 && _dgvQueue.CurrentRow.Index < _queue.Count)
                return _queue[_dgvQueue.CurrentRow.Index];
            return _queue.FirstOrDefault();
        }

        private void RefreshTestContextLabel()
        {
            if (_lblTestContext == null) return;
            var row = GetActiveQueueRow();
            if (row == null)
            {
                _lblTestContext.Text = "No rows in Tab 1 yet — add a row in '1. Download (On Train)' or click buttons 1, 2, 6, 10, 11, 12.";
                return;
            }
            _lblTestContext.Text = string.Format("Active Row -> IP: {0}  |  Coach: {1}  |  Cameras: {2}  |  {3}  {4} to {5}",
                string.IsNullOrEmpty(row.IpAddress) ? "(empty)" : row.IpAddress,
                row.CoachGroup, row.CamerasCsv, row.DateText, row.FromHour, row.ToHour);
        }

        private static bool TryParseRowDates(DownloadQueueRow row, out DateTime startDt, out DateTime endDt)
        {
            startDt = DateTime.Today;
            endDt = DateTime.Today;
            DateTime d;
            string[] fmts = { "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd" };
            if (!DateTime.TryParseExact((row.DateText ?? "").Trim(), fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return false;

            int h1 = ParseHour24(row.FromHour);
            int h2 = ParseHour24(row.ToHour);
            if (h1 < 0 || h2 < 0) return false;
            if (h2 < h1) h2 = h1;

            startDt = d.Date.AddHours(h1);
            endDt = d.Date.AddHours(h2).AddMinutes(59);
            return true;
        }

        private static int ParseHour24(string hhmm)
        {
            if (string.IsNullOrWhiteSpace(hhmm)) return -1;
            var parts = hhmm.Trim().Split(':');
            int h;
            if (parts.Length >= 1 && int.TryParse(parts[0], out h) && h >= 0 && h <= 23) return h;
            return -1;
        }

        private async Task PingQueueIpsAsync()
        {
            SyncGridToQueue();
            _btnPingAll.Enabled = false;
            var tasks = new List<Task>();
            for (int i = 0; i < _queue.Count; i++)
            {
                int rowIdx = i;
                string ip = (_queue[i].IpAddress ?? "").Trim();
                if (string.IsNullOrEmpty(ip)) { UpdateQueueCell(rowIdx, "Ping", "No IP", Color.DarkOrange); continue; }
                UpdateQueueCell(rowIdx, "Ping", "Pinging...", Color.SteelBlue);
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        using (var ping = new Ping())
                        {
                            var rep = await ping.SendPingAsync(ip, 1200);
                            if (rep.Status == IPStatus.Success)
                            {
                                string okMsg = "OK (" + rep.RoundtripTime + "ms)";
                                UpdateQueueCell(rowIdx, "Ping", okMsg, Color.FromArgb(25, 135, 84));
                                Log(string.Format("Ping {0}: [PASS] {1}", ip, okMsg));
                            }
                            else
                            {
                                UpdateQueueCell(rowIdx, "Ping", "Offline", Color.Firebrick);
                                Log(string.Format("Ping {0}: [WARN] Offline ({1})", ip, rep.Status));
                            }
                        }
                    }
                    catch
                    {
                        UpdateQueueCell(rowIdx, "Ping", "Invalid IP", Color.Firebrick);
                        Log(string.Format("Ping {0}: [FAIL] Invalid IP", ip));
                    }
                }));
            }
            await Task.WhenAll(tasks);
            _btnPingAll.Enabled = true;
            Log("Ping check complete.");
        }

        // =========================================================================
        // PART 1: Execute Queue Rows One by One
        // =========================================================================
        private async Task StartQueueDownloadAsync()
        {
            SyncGridToQueue();
            SaveAllState();

            var targets = new List<Tuple<int, DownloadQueueRow>>();
            for (int i = 0; i < _queue.Count; i++)
                if (_queue[i].Enabled) targets.Add(Tuple.Create(i, _queue[i]));

            if (targets.Count == 0)
            {
                MessageBox.Show("Click '+ Add New Row', enter an IP address, and keep 'Run' checked.", "Empty Queue", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Validate every enabled row up front
            foreach (var t in targets)
            {
                if (string.IsNullOrWhiteSpace(t.Item2.IpAddress))
                {
                    MessageBox.Show("Row " + (t.Item1 + 1) + " is missing an IP Address.", "Missing IP", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                DateTime s, e;
                if (!TryParseRowDates(t.Item2, out s, out e))
                {
                    MessageBox.Show("Row " + (t.Item1 + 1) + " has an invalid Date (use dd-MM-yyyy).", "Invalid Date", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            string rawDir = _txtRawDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                MessageBox.Show("Please select a Raw Folder first.", "Missing Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(rawDir)) Directory.CreateDirectory(rawDir);

            _batchCts = new CancellationTokenSource();
            var ct = _batchCts.Token;

            _btnDownloadQueue.Enabled = false;
            _btnStopBatch.Enabled = true;
            _pbBatch.Minimum = 0;
            _pbBatch.Maximum = 100;
            _pbBatch.Value = 2;

            Log(string.Format("=== Starting Download Queue: {0} row(s) -> {1} ===", targets.Count, rawDir));

            try
            {
                Process vmtProc = await Task.Run(() => VmtAutomation.EnsureVmtRunning(_settings, Log), ct);
                SetProgressSafe(_pbBatch, 4);
                var loginRes = await Task.Run(() => VmtAutomation.TryAutoLogin(vmtProc, _settings, _automationMap, Log, ct), ct);
                Log(loginRes.Message);
                if (!loginRes.Success && loginRes.NeedsManualGuidance && _settings.GuidedFallbackOnUnmatchedUi)
                {
                    if (await WaitForGuidedActionAsync("", loginRes.Message) == "stop") return;
                }
                SetProgressSafe(_pbBatch, 6);

                int doneCount = 0;
                double basePct = 6.0;
                double rowSpan = 94.0 / targets.Count;

                foreach (var t in targets)
                {
                    if (ct.IsCancellationRequested) break;
                    int rowIdx = t.Item1;
                    var row = t.Item2;
                    DateTime startDt, endDt;
                    TryParseRowDates(row, out startDt, out endDt);
                    var hourSlots = VmtAutomation.BuildHourSlots(startDt, endDt);

                    double rowStartPct = basePct + doneCount * rowSpan;
                    SetProgressSafe(_pbBatch, (int)Math.Round(rowStartPct + rowSpan * 0.05));
                    UpdateQueueCell(rowIdx, "Status", "Connecting...", Color.FromArgb(24, 90, 175));
                    Log(string.Format("--- [{0}/{1}] IP: {2} | Coach: {3} | Cams: {4} | {5} {6}-{7} ---",
                        doneCount + 1, targets.Count, row.IpAddress, row.CoachGroup, row.CamerasCsv, row.DateText, row.FromHour, row.ToHour));

                    var connRes = await Task.Run(() => VmtAutomation.ConnectAndTestNvr(vmtProc, row.IpAddress, _settings, Log, ct), ct);
                    Log(connRes.Message);

                    if (connRes.ConnectionFailed)
                    {
                        UpdateQueueCell(rowIdx, "Status", "Conn Error", Color.Firebrick);
                        doneCount++;
                        SetProgressSafe(_pbBatch, (int)Math.Round(basePct + doneCount * rowSpan));
                        continue;
                    }
                    if (!connRes.Success && connRes.NeedsManualGuidance && _settings.GuidedFallbackOnUnmatchedUi)
                    {
                        string dec = await WaitForGuidedActionAsync(row.IpAddress, connRes.Message);
                        if (dec == "stop") break;
                        if (dec == "skip")
                        {
                            UpdateQueueCell(rowIdx, "Status", "Skipped", Color.Gray);
                            doneCount++;
                            SetProgressSafe(_pbBatch, (int)Math.Round(basePct + doneCount * rowSpan));
                            continue;
                        }
                    }

                    var dummyPair = new NvrPair { SelectedCameras = Enumerable.Range(1, 24).ToList(), NvrCameraCount = 24, IncludeMc = false };
                    bool hadErr = false;
                    double hourStartBase = rowStartPct + rowSpan * 0.12;
                    double hourSpan = (rowSpan * 0.88) / Math.Max(1, hourSlots.Count);

                    for (int h = 0; h < hourSlots.Count; h++)
                    {
                        if (ct.IsCancellationRequested) break;
                        var slot = hourSlots[h];
                        double curHourStart = hourStartBase + h * hourSpan;
                        SetProgressSafe(_pbBatch, (int)Math.Round(curHourStart + hourSpan * 0.1));
                        UpdateQueueCell(rowIdx, "Status", string.Format("DL {0}/{1} ({2:HH:00})", h + 1, hourSlots.Count, slot), Color.FromArgb(24, 90, 175));

                        Action<string> hourLog = msg =>
                        {
                            Log(msg);
                            var m = System.Text.RegularExpressions.Regex.Match(msg ?? "", @"Downloading file\s+(\d+)\s+of\s+(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                int curF, totF;
                                if (int.TryParse(m.Groups[1].Value, out curF) && int.TryParse(m.Groups[2].Value, out totF) && totF > 0)
                                {
                                    double frac = 0.25 + 0.70 * Math.Min(1.0, (double)curF / totF);
                                    SetProgressSafe(_pbBatch, (int)Math.Round(curHourStart + hourSpan * frac));
                                }
                            }
                            else if ((msg ?? "").IndexOf("Fast download", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                SetProgressSafe(_pbBatch, (int)Math.Round(curHourStart + hourSpan * 0.22));
                            }
                        };

                        var dlRes = await Task.Run(() => VmtAutomation.DownloadHourForPair(vmtProc, dummyPair, slot, rawDir, row.CoachGroup, row.CamerasCsv, _settings, hourLog, ct), ct);
                        Log("  " + dlRes.Message);
                        if (!dlRes.Success)
                        {
                            hadErr = true;
                            if (dlRes.NeedsManualGuidance && _settings.GuidedFallbackOnUnmatchedUi)
                            {
                                string dec = await WaitForGuidedActionAsync(row.IpAddress, dlRes.Message);
                                if (dec == "stop") { _batchCts.Cancel(); break; }
                                if (dec == "skip") break;
                                hadErr = false;
                            }
                        }
                        SetProgressSafe(_pbBatch, (int)Math.Round(curHourStart + hourSpan));
                    }

                    UpdateQueueCell(rowIdx, "Status", hadErr ? "Check Log" : "Downloaded", hadErr ? Color.DarkOrange : Color.FromArgb(25, 135, 84));
                    doneCount++;
                    SetProgressSafe(_pbBatch, (int)Math.Round(basePct + doneCount * rowSpan));
                }

                if (!ct.IsCancellationRequested) SetProgressSafe(_pbBatch, 100);
                Log("=== Download queue finished! Use Tab 2 ('2. Export to MP4 (Office)') to export MP4s anytime. ===");
            }
            catch (OperationCanceledException) { Log("Download cancelled."); }
            catch (Exception ex) { Log("ERROR: " + ex.Message); MessageBox.Show(ex.Message, "Download Error", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally
            {
                _pnlGuidedBar.Visible = false;
                _btnDownloadQueue.Enabled = true;
                _btnStopBatch.Enabled = false;
                _guidedDecision = null;
                Storage.SaveQueue(_queue);
            }
        }

        // =========================================================================
        // PART 2: Export Queue (Office - Multi-Row)
        // =========================================================================
        private ExportQueueRow GetActiveExportRow()
        {
            SyncExportGridToQueue();
            if (_exportQueue.Count == 0) return null;
            if (_dgvExportQueue != null && _dgvExportQueue.CurrentRow != null &&
                _dgvExportQueue.CurrentRow.Index >= 0 && _dgvExportQueue.CurrentRow.Index < _exportQueue.Count)
                return _exportQueue[_dgvExportQueue.CurrentRow.Index];
            return _exportQueue[0];
        }

        private void LoadExportQueueIntoGrid()
        {
            if (_dgvExportQueue == null) return;
            _dgvExportQueue.Rows.Clear();
            foreach (var r in _exportQueue)
            {
                _dgvExportQueue.Rows.Add(
                    r.RawFolder ?? "",
                    "...",
                    r.ExportFolder ?? "",
                    "...",
                    r.CamerasCsv ?? "ALL (All Cameras)",
                    "Pick...",
                    r.Enabled,
                    "Run",
                    r.Status ?? "Ready");
            }

            for (int i = 0; i < _dgvExportQueue.Rows.Count; i++)
            {
                string raw = Convert.ToString(_dgvExportQueue.Rows[i].Cells["RawFolder"].Value ?? "").Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(raw) && Directory.Exists(raw))
                    AnalyzeAndPopulateExportRow(i, true);
            }
        }

        private void SyncExportGridToQueue()
        {
            if (_dgvExportQueue == null) return;
            _exportQueue.Clear();
            foreach (DataGridViewRow gr in _dgvExportQueue.Rows)
            {
                _exportQueue.Add(new ExportQueueRow
                {
                    RawFolder = Convert.ToString(gr.Cells["RawFolder"].Value ?? "").Trim().Trim('"'),
                    ExportFolder = Convert.ToString(gr.Cells["ExportFolder"].Value ?? "").Trim().Trim('"'),
                    CamerasCsv = Convert.ToString(gr.Cells["Cameras"].Value ?? "ALL (All Cameras)").Trim(),
                    Enabled = Convert.ToBoolean(gr.Cells["Enabled"].Value ?? true),
                    Status = Convert.ToString(gr.Cells["Status"].Value ?? "Ready").Trim()
                });
            }
        }

        private void AddNewExportRow()
        {
            SyncExportGridToQueue();
            string defaultExport = _exportQueue.Count > 0 && !string.IsNullOrWhiteSpace(_exportQueue[_exportQueue.Count - 1].ExportFolder)
                ? _exportQueue[_exportQueue.Count - 1].ExportFolder
                : _settings.Mp4ExportFolder;

            string chosenRaw = "";
            using (var dlg = new FolderBrowserDialog
            {
                Description = "Select Raw CCTV Folder to Export",
                SelectedPath = Directory.Exists(_settings.RawSourceFolder) ? _settings.RawSourceFolder : ""
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    chosenRaw = dlg.SelectedPath;
            }

            var row = new ExportQueueRow
            {
                Enabled = true,
                RawFolder = chosenRaw,
                ExportFolder = defaultExport,
                CamerasCsv = "ALL (All Cameras)",
                Status = string.IsNullOrWhiteSpace(chosenRaw) ? "Select Raw Folder" : "Ready"
            };
            _exportQueue.Add(row);

            int idx = _dgvExportQueue.Rows.Add(
                row.RawFolder, "...", row.ExportFolder, "...",
                row.CamerasCsv, "Pick...", row.Enabled, "Run", row.Status);
            _dgvExportQueue.CurrentCell = _dgvExportQueue.Rows[idx].Cells["RawFolder"];

            if (!string.IsNullOrWhiteSpace(chosenRaw))
                AnalyzeAndPopulateExportRow(idx, false);

            Storage.SaveExportQueue(_exportQueue);
        }

        private void DeleteSelectedExportRow()
        {
            if (_dgvExportQueue.SelectedRows.Count == 0 && _dgvExportQueue.CurrentRow == null) return;
            int idx = _dgvExportQueue.SelectedRows.Count > 0 ? _dgvExportQueue.SelectedRows[0].Index : _dgvExportQueue.CurrentRow.Index;
            if (idx >= 0 && idx < _dgvExportQueue.Rows.Count)
            {
                _dgvExportQueue.Rows.RemoveAt(idx);
                SyncExportGridToQueue();
                Storage.SaveExportQueue(_exportQueue);
            }
        }

        private void AnalyzeAndPopulateExportRow(int rowIndex, bool preserveExistingCameraFilter)
        {
            if (rowIndex < 0 || rowIndex >= _dgvExportQueue.Rows.Count) return;
            var gridRow = _dgvExportQueue.Rows[rowIndex];
            string src = Convert.ToString(gridRow.Cells["RawFolder"].Value ?? "").Trim().Trim('"');
            string dst = Convert.ToString(gridRow.Cells["ExportFolder"].Value ?? "").Trim().Trim('"');

            if (string.IsNullOrWhiteSpace(src) || !Directory.Exists(src))
            {
                gridRow.Cells["Status"].Value = string.IsNullOrWhiteSpace(src) ? "Select Raw Folder" : "Folder not found";
                gridRow.Cells["Status"].Style.ForeColor = Color.DarkOrange;
                return;
            }

            var analysis = MediaProcessor.AnalyzeRawFolder(src, dst, null, null);
            if (analysis.Cameras.Count == 0)
            {
                if (!preserveExistingCameraFilter)
                    gridRow.Cells["Cameras"].Value = "ALL (All Cameras)";
                gridRow.Cells["Status"].Value = "No raw files found";
                gridRow.Cells["Status"].Style.ForeColor = Color.DarkOrange;
                return;
            }

            string currentCam = Convert.ToString(gridRow.Cells["Cameras"].Value ?? "");
            if (!preserveExistingCameraFilter || CameraCatalog.IsAll(currentCam))
            {
                gridRow.Cells["Cameras"].Value = FormatRowDetectedCamerasSummary(analysis.Cameras);
            }

            gridRow.Cells["Status"].Value = string.Format("{0} cam(s) ready ({1} files)",
                analysis.Cameras.Count, analysis.Files.Count);
            gridRow.Cells["Status"].Style.ForeColor = Color.FromArgb(22, 54, 99);
            Log(string.Format("Analyzed '{0}': {1} camera(s), {2} raw file(s) ({3})",
                src, analysis.Cameras.Count, analysis.Files.Count, RawVideoFile.FormatSize(analysis.TotalBytes)));
            SyncExportGridToQueue();
            Storage.SaveExportQueue(_exportQueue);
        }

        private static string FormatRowDetectedCamerasSummary(IEnumerable<DetectedCameraInfo> cams)
        {
            var list = (cams ?? Enumerable.Empty<DetectedCameraInfo>()).ToList();
            if (list.Count == 0) return "ALL (All Cameras)";
            var labels = list.Select(c => string.IsNullOrWhiteSpace(c.Coach) || c.Coach == "UNKNOWN"
                ? c.CameraCode
                : string.Format("{0} [{1}]", c.CameraCode, c.Coach));
            return string.Format("ALL ({0}: {1})", list.Count, string.Join(", ", labels));
        }

        private void DgvExportQueue_CellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            string col = _dgvExportQueue.Columns[e.ColumnIndex].Name;
            if (col == "RawFolder")
            {
                AnalyzeAndPopulateExportRow(e.RowIndex, false);
            }
            else
            {
                SyncExportGridToQueue();
                Storage.SaveExportQueue(_exportQueue);
            }
        }

        private async void DgvExportQueue_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            string col = _dgvExportQueue.Columns[e.ColumnIndex].Name;
            var gridRow = _dgvExportQueue.Rows[e.RowIndex];

            if (col == "BrowseRaw")
            {
                string current = Convert.ToString(gridRow.Cells["RawFolder"].Value ?? "").Trim().Trim('"');
                using (var dlg = new FolderBrowserDialog
                {
                    Description = "Select Raw CCTV Folder",
                    SelectedPath = Directory.Exists(current) ? current : ""
                })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        gridRow.Cells["RawFolder"].Value = dlg.SelectedPath;
                        AnalyzeAndPopulateExportRow(e.RowIndex, false);
                    }
                }
            }
            else if (col == "BrowseExport")
            {
                string current = Convert.ToString(gridRow.Cells["ExportFolder"].Value ?? "").Trim().Trim('"');
                using (var dlg = new FolderBrowserDialog
                {
                    Description = "Select Export MP4 Destination Folder",
                    SelectedPath = Directory.Exists(current) ? current : ""
                })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        gridRow.Cells["ExportFolder"].Value = dlg.SelectedPath;
                        SyncExportGridToQueue();
                        Storage.SaveExportQueue(_exportQueue);
                    }
                }
            }
            else if (col == "PickCams" || col == "Cameras")
            {
                string src = Convert.ToString(gridRow.Cells["RawFolder"].Value ?? "").Trim().Trim('"');
                string dst = Convert.ToString(gridRow.Cells["ExportFolder"].Value ?? "").Trim().Trim('"');
                string currentCsv = Convert.ToString(gridRow.Cells["Cameras"].Value ?? "ALL (All Cameras)");
                string picked = ShowExportCameraPicker(src, dst, currentCsv);
                if (picked != null)
                {
                    gridRow.Cells["Cameras"].Value = picked;
                    SyncExportGridToQueue();
                    Storage.SaveExportQueue(_exportQueue);
                }
            }
            else if (col == "RunRow")
            {
                if (_convertCts != null && !_btnRunExportQueue.Enabled)
                {
                    MessageBox.Show("An export is already running. Click Stop first or wait for it to finish.", "Export Running", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                await RunExportQueueRowsAsync(new List<int> { e.RowIndex });
            }
        }

        private async Task RunCheckedExportRowsAsync()
        {
            SyncExportGridToQueue();
            var indices = new List<int>();
            for (int i = 0; i < _exportQueue.Count; i++)
            {
                if (_exportQueue[i].Enabled) indices.Add(i);
            }
            if (indices.Count == 0)
            {
                MessageBox.Show("Include at least one row (or click 'Run' on a specific row).", "Export Queue", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            await RunExportQueueRowsAsync(indices);
        }

        private async Task RunExportQueueRowsAsync(List<int> rowIndices)
        {
            SaveAllState();
            if (rowIndices == null || rowIndices.Count == 0) return;

            foreach (int idx in rowIndices)
            {
                if (idx < 0 || idx >= _exportQueue.Count) continue;
                var row = _exportQueue[idx];
                if (string.IsNullOrWhiteSpace(row.RawFolder) || !Directory.Exists(row.RawFolder))
                {
                    UpdateExportQueueCell(idx, "Status", "Invalid Raw Folder", Color.Firebrick);
                    MessageBox.Show(string.Format("Row {0}: Raw Folder does not exist:\n{1}", idx + 1, row.RawFolder), "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (string.IsNullOrWhiteSpace(row.ExportFolder))
                {
                    UpdateExportQueueCell(idx, "Status", "Missing Export Location", Color.Firebrick);
                    MessageBox.Show(string.Format("Row {0}: Choose an Export Location first.", idx + 1), "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!Directory.Exists(row.ExportFolder))
                    Directory.CreateDirectory(row.ExportFolder);
            }

            _convertCts = new CancellationTokenSource();
            var ct = _convertCts.Token;
            _btnRunExportQueue.Enabled = false;
            _btnAddExportRow.Enabled = false;
            _btnDelExportRow.Enabled = false;
            _btnClearExportRows.Enabled = false;
            _btnStopExport.Enabled = true;
            _pbExport.Minimum = 0;
            _pbExport.Maximum = 100;
            _pbExport.Value = 2;

            try
            {
                Process proc = VmtAutomation.FindVmtProcess();
                bool alreadyLoggedIn = proc != null && await Task.Run(() => VmtAutomation.IsVmtAlreadyLoggedIn(proc), ct);

                if (alreadyLoggedIn)
                {
                    Log("VMT_M is already open (PID " + proc.Id + ") — skipping login and proceeding directly to Player -> Video Downloaded.");
                    _lblExportSummary.Text = "VMT_M already open — clicking Video Downloaded...";
                    UpdateExportQueueCell(rowIndices[0], "Status", "Video Downloaded...", Color.FromArgb(24, 90, 175));
                }
                else
                {
                    if (proc == null && string.IsNullOrEmpty(_txtPassword.Text))
                    {
                        if (!PromptVmtCredentials())
                        {
                            _lblExportSummary.Text = "Export cancelled (VMT_M password not entered).";
                            return;
                        }
                        SaveAllState();
                    }

                    _lblExportSummary.Text = proc == null
                        ? "VMT_M is not open — launching VMT_M..."
                        : "Connecting to VMT_M...";
                    UpdateExportQueueCell(rowIndices[0], "Status", "Opening VMT_M...", Color.FromArgb(24, 90, 175));

                    proc = await Task.Run(() => VmtAutomation.EnsureVmtRunning(_settings, Log), ct);
                    SetProgressSafe(_pbExport, 5);
                    var loginRes = await Task.Run(() => VmtAutomation.TryAutoLogin(proc, _settings, _automationMap, Log, ct), ct);
                    Log(loginRes.Message);
                    if (!loginRes.Success && string.IsNullOrEmpty(_txtPassword.Text) && !ct.IsCancellationRequested)
                    {
                        if (PromptVmtCredentials())
                        {
                            SaveAllState();
                            loginRes = await Task.Run(() => VmtAutomation.TryAutoLogin(proc, _settings, _automationMap, Log, ct), ct);
                            Log(loginRes.Message);
                        }
                    }
                    if (!loginRes.Success)
                    {
                        UpdateExportQueueCell(rowIndices[0], "Status", "Login needed", Color.DarkOrange);
                        _lblExportSummary.Text = loginRes.Message;
                        MessageBox.Show(loginRes.Message, "VMT_M Login", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
                SetProgressSafe(_pbExport, 8);

                int completedRows = 0;
                double basePct = 8.0;
                double rowSpan = 92.0 / rowIndices.Count;

                for (int r = 0; r < rowIndices.Count; r++)
                {
                    if (ct.IsCancellationRequested) break;
                    int rowIdx = rowIndices[r];
                    var row = _exportQueue[rowIdx];

                    double rowStartPct = basePct + r * rowSpan;
                    SetProgressSafe(_pbExport, (int)Math.Round(rowStartPct + rowSpan * 0.04));
                    UpdateExportQueueCell(rowIdx, "Status", "Exporting...", Color.FromArgb(24, 90, 175));
                    _lblExportSummary.Text = string.Format("Exporting row {0}/{1}: {2} -> {3}",
                        r + 1, rowIndices.Count, row.RawFolder, row.ExportFolder);

                    // Cameras are already read & selectable in the export row when the folder is added/loaded,
                    // so skip any mid-export camera selection popup and export the row's camera selection directly.
                    Func<List<LoadedVmtCamera>, List<int>> promptCb = null;

                    int camIdx = 0;
                    int camTot = 1;
                    Action<string> exportLog = msg =>
                    {
                        Log(msg);
                        string s = msg ?? "";
                        var mCam = System.Text.RegularExpressions.Regex.Match(s, @"\[(\d+)/(\d+)\]\s+Selecting camera");
                        if (mCam.Success)
                        {
                            int.TryParse(mCam.Groups[1].Value, out camIdx);
                            int.TryParse(mCam.Groups[2].Value, out camTot);
                            double camStart = rowStartPct + rowSpan * (0.12 + 0.85 * ((double)Math.Max(0, camIdx - 1) / Math.Max(1, camTot)));
                            SetProgressSafe(_pbExport, (int)Math.Round(camStart));
                            return;
                        }

                        double cBase = rowStartPct + rowSpan * (0.12 + 0.85 * ((double)Math.Max(0, camIdx - 1) / Math.Max(1, camTot)));
                        double cSpan = (rowSpan * 0.85) / Math.Max(1, camTot);
                        if (s.IndexOf("Video loaded", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            s.IndexOf("Verified camera selected", StringComparison.OrdinalIgnoreCase) >= 0)
                            SetProgressSafe(_pbExport, (int)Math.Round(cBase + cSpan * 0.30));
                        else if (s.IndexOf("Clicked Accept", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 s.IndexOf("Saving MP4", StringComparison.OrdinalIgnoreCase) >= 0)
                            SetProgressSafe(_pbExport, (int)Math.Round(cBase + cSpan * 0.45));
                        else if (s.IndexOf("Export progress popup active", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 s.IndexOf("FILES EXPORT", StringComparison.OrdinalIgnoreCase) >= 0)
                            SetProgressSafe(_pbExport, (int)Math.Round(cBase + cSpan * 0.60));
                        else if (s.IndexOf("Processing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 s.IndexOf("Exporting files", StringComparison.OrdinalIgnoreCase) >= 0)
                            SetProgressSafe(_pbExport, (int)Math.Round(cBase + cSpan * 0.78));
                        else if (s.IndexOf("Export complete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 s.IndexOf("Exportiing Video Completed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 s.IndexOf("Verified MP4", StringComparison.OrdinalIgnoreCase) >= 0)
                            SetProgressSafe(_pbExport, (int)Math.Round(cBase + cSpan * 0.95));
                    };

                    try { this.SendToBack(); } catch { }
                    var res = await Task.Run(() => VmtAutomation.ExportRawFolderViaVmt(
                        proc, row.RawFolder, row.ExportFolder, row.CamerasCsv,
                        null, null, _settings, exportLog, ct, promptCb), ct);

                    Log(string.Format("[Row {0}] {1}", rowIdx + 1, res.Message));
                    if (res.Success)
                    {
                        completedRows++;
                        UpdateExportQueueCell(rowIdx, "Status", "Completed (" + ExtractExportCountTag(res.Message) + ")", Color.FromArgb(25, 135, 84));
                    }
                    else
                    {
                        UpdateExportQueueCell(rowIdx, "Status", res.Message, ct.IsCancellationRequested ? Color.DarkOrange : Color.Firebrick);
                    }

                    SetProgressSafe(_pbExport, (int)Math.Round(basePct + (r + 1) * rowSpan));
                    SyncExportGridToQueue();
                    Storage.SaveExportQueue(_exportQueue);
                }

                if (!ct.IsCancellationRequested) SetProgressSafe(_pbExport, 100);
                string summary = string.Format("Finished: {0}/{1} export row(s) completed.", completedRows, rowIndices.Count);
                _lblExportSummary.Text = summary;
                Log(summary);
                MessageBox.Show(summary, "Export Complete", MessageBoxButtons.OK,
                    completedRows == rowIndices.Count ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
            catch (OperationCanceledException)
            {
                _lblExportSummary.Text = "Export cancelled.";
                Log("Export cancelled.");
            }
            catch (Exception ex)
            {
                _lblExportSummary.Text = "Error: " + ex.Message;
                Log("Export error: " + ex.Message);
                MessageBox.Show(ex.Message, "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _btnRunExportQueue.Enabled = true;
                _btnAddExportRow.Enabled = true;
                _btnDelExportRow.Enabled = true;
                _btnClearExportRows.Enabled = true;
                _btnStopExport.Enabled = false;
                SyncExportGridToQueue();
                Storage.SaveExportQueue(_exportQueue);
            }
        }

        private static string ExtractExportCountTag(string message)
        {
            var m = System.Text.RegularExpressions.Regex.Match(message ?? "", @"\d+/\d+");
            return m.Success ? m.Value + " MP4" : "Done";
        }

        private void UpdateExportQueueCell(int rowIndex, string columnName, string text, Color foreColor)
        {
            if (rowIndex < 0) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => UpdateExportQueueCell(rowIndex, columnName, text, foreColor))); return; }
            if (rowIndex < _dgvExportQueue.Rows.Count)
            {
                var cell = _dgvExportQueue.Rows[rowIndex].Cells[columnName];
                cell.Value = text;
                cell.Style.ForeColor = foreColor;
            }
        }

        // =========================================================================
        // Popups & Helpers
        // =========================================================================
        private bool PromptVmtCredentials()
        {
            using (var f = new Form
            {
                Text = "VMT_M Login Credentials",
                Size = new Size(360, 210),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Color.FromArgb(245, 247, 250)
            })
            {
                var lblInfo = new Label { Text = "Enter VMT_M login credentials to open & sign in:", Location = new Point(14, 12), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), ForeColor = Color.FromArgb(22, 54, 99) };
                var lblUser = new Label { Text = "Username:", Location = new Point(14, 44), AutoSize = true };
                var txtUser = new TextBox { Location = new Point(100, 41), Width = 224, Text = string.IsNullOrWhiteSpace(_txtUsername.Text) ? "admin" : _txtUsername.Text.Trim() };
                var lblPass = new Label { Text = "Password:", Location = new Point(14, 78), AutoSize = true };
                var txtPass = new TextBox { Location = new Point(100, 75), Width = 224, UseSystemPasswordChar = true, Text = _txtPassword.Text };
                var chkSave = new CheckBox { Text = "Save password for next time", Location = new Point(100, 106), AutoSize = true, Checked = true };

                var btnOk = new Button { Text = "Continue", Location = new Point(156, 136), Size = new Size(84, 30), DialogResult = DialogResult.OK, BackColor = Color.FromArgb(25, 135, 84), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
                var btnCancel = new Button { Text = "Cancel", Location = new Point(246, 136), Size = new Size(78, 30), DialogResult = DialogResult.Cancel };

                f.Controls.AddRange(new Control[] { lblInfo, lblUser, txtUser, lblPass, txtPass, chkSave, btnOk, btnCancel });
                f.AcceptButton = btnOk;
                f.CancelButton = btnCancel;
                f.Shown += (s, e) => { txtPass.Focus(); };

                if (f.ShowDialog(this) != DialogResult.OK) return false;

                _txtUsername.Text = txtUser.Text.Trim();
                _txtPassword.Text = txtPass.Text;
                _chkRememberPass.Checked = chkSave.Checked;
                _settings.Username = _txtUsername.Text;
                _settings.Password = _txtPassword.Text;
                _settings.RememberCredentials = chkSave.Checked;
                return true;
            }
        }

        private List<int> PromptLoadedVmtCamerasForRow(int rowIndex, List<LoadedVmtCamera> loaded)
        {
            if (loaded == null || loaded.Count == 0)
                return new List<int>();

            if (InvokeRequired)
                return (List<int>)Invoke(new Func<int, List<LoadedVmtCamera>, List<int>>(PromptLoadedVmtCamerasForRow), rowIndex, loaded);

            string currentFilter = "ALL (All Cameras)";
            if (rowIndex >= 0 && rowIndex < _dgvExportQueue.Rows.Count)
            {
                currentFilter = Convert.ToString(_dgvExportQueue.Rows[rowIndex].Cells["Cameras"].Value ?? "ALL (All Cameras)");
                if (CameraCatalog.IsAll(currentFilter))
                {
                    string loadedSummary = string.Format("ALL ({0}: {1})", loaded.Count,
                        string.Join(", ", loaded.Select(c => string.IsNullOrWhiteSpace(c.Coach) ? c.Camera : string.Format("{0} [{1}]", c.Camera, c.Coach))));
                    _dgvExportQueue.Rows[rowIndex].Cells["Cameras"].Value = loadedSummary;
                    currentFilter = loadedSummary;
                }
            }
            _lblExportSummary.Text = "Loaded in VMT_M (" + loaded.Count + "): " + string.Join(", ", loaded.Select(c => c.DisplayLabel));

            var preSelected = new HashSet<string>(CameraCatalog.ParseList(currentFilter), StringComparer.OrdinalIgnoreCase);
            bool anyMatch = loaded.Any(c => preSelected.Contains(c.Camera));
            bool checkAllDefault = CameraCatalog.IsAll(currentFilter) || !anyMatch;

            using (var f = new Form
            {
                Text = "Loaded Videos in VMT_M — Select Videos to Export",
                Size = new Size(520, 410),
                StartPosition = FormStartPosition.CenterScreen,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                TopMost = true,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Color.FromArgb(245, 247, 250)
            })
            {
                var lblTitle = new Label
                {
                    Text = string.Format("VMT_M loaded {0} video(s). Choose which video(s) to export:", loaded.Count),
                    Location = new Point(14, 12),
                    Size = new Size(476, 22),
                    Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(22, 54, 99)
                };

                var lv = new ListView
                {
                    Location = new Point(14, 42),
                    Size = new Size(476, 232),
                    View = View.Details,
                    CheckBoxes = true,
                    FullRowSelect = true,
                    GridLines = true,
                    HeaderStyle = ColumnHeaderStyle.Nonclickable,
                    Font = new Font("Segoe UI", 9.5f),
                    BackColor = Color.White
                };
                lv.Columns.Add("Camera", 170);
                lv.Columns.Add("Coach / NVR", 280);

                bool initializing = true;
                foreach (var cam in loaded)
                {
                    var item = new ListViewItem(cam.Camera);
                    item.SubItems.Add(string.IsNullOrWhiteSpace(cam.Coach) ? "--" : cam.Coach);
                    item.Tag = cam;
                    item.Checked = checkAllDefault || preSelected.Contains(cam.Camera);
                    lv.Items.Add(item);
                }
                initializing = false;

                var lblCountdown = new Label
                {
                    Location = new Point(14, 282),
                    Size = new Size(476, 24),
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(20, 100, 60)
                };

                var btnExportAll = new Button
                {
                    Text = "Export All (10s)",
                    Location = new Point(14, 316),
                    Size = new Size(160, 36),
                    BackColor = Color.FromArgb(25, 135, 84),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };
                var btnExportSel = new Button
                {
                    Text = "Export Selected",
                    Location = new Point(184, 316),
                    Size = new Size(150, 36),
                    BackColor = Color.FromArgb(24, 90, 175),
                    ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat,
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
                };
                var btnCancel = new Button
                {
                    Text = "Cancel",
                    Location = new Point(398, 316),
                    Size = new Size(92, 36),
                    DialogResult = DialogResult.Cancel
                };

                bool exportAllChosen = false;
                bool timerPaused = false;
                int secondsLeft = 10;
                var autoTimer = new System.Windows.Forms.Timer { Interval = 1000 };

                Action updateUiState = () =>
                {
                    int checkedCount = 0;
                    foreach (ListViewItem it in lv.Items) if (it.Checked) checkedCount++;
                    btnExportSel.Enabled = checkedCount > 0;
                    btnExportSel.Text = string.Format("Export Selected ({0})", checkedCount);
                    if (timerPaused)
                    {
                        btnExportAll.Text = "Export All";
                        lblCountdown.Text = "Timer paused — pick video(s) and click 'Export Selected' or 'Export All'.";
                        lblCountdown.ForeColor = Color.FromArgb(55, 65, 81);
                    }
                    else
                    {
                        btnExportAll.Text = string.Format("Export All ({0}s)", secondsLeft);
                        lblCountdown.Text = string.Format("No response? Exporting ALL {0} video(s) automatically in {1}s...", loaded.Count, secondsLeft);
                    }
                };

                Action pauseTimer = () =>
                {
                    if (timerPaused) return;
                    timerPaused = true;
                    autoTimer.Stop();
                    updateUiState();
                };

                autoTimer.Tick += (s, e) =>
                {
                    secondsLeft--;
                    if (secondsLeft <= 0)
                    {
                        autoTimer.Stop();
                        exportAllChosen = true;
                        f.DialogResult = DialogResult.Yes;
                        f.Close();
                        return;
                    }
                    updateUiState();
                };

                lv.ItemChecked += (s, e) =>
                {
                    if (initializing) return;
                    pauseTimer();
                    updateUiState();
                };
                lv.MouseDown += (s, e) => pauseTimer();
                lv.KeyDown += (s, e) => pauseTimer();

                btnExportAll.Click += (s, e) =>
                {
                    autoTimer.Stop();
                    exportAllChosen = true;
                    f.DialogResult = DialogResult.Yes;
                    f.Close();
                };
                btnExportSel.Click += (s, e) =>
                {
                    autoTimer.Stop();
                    exportAllChosen = false;
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                btnCancel.Click += (s, e) => autoTimer.Stop();

                f.Controls.AddRange(new Control[] { lblTitle, lv, lblCountdown, btnExportAll, btnExportSel, btnCancel });
                f.AcceptButton = btnExportSel;
                f.CancelButton = btnCancel;
                f.Shown += (s, e) =>
                {
                    updateUiState();
                    f.Activate();
                    f.BringToFront();
                    autoTimer.Start();
                };
                f.FormClosed += (s, e) => autoTimer.Dispose();

                DialogResult dr = this.WindowState == FormWindowState.Minimized ? f.ShowDialog() : f.ShowDialog(this);
                if (dr == DialogResult.Cancel || dr == DialogResult.None)
                    return null;

                List<LoadedVmtCamera> chosen;
                string updatedCsv;
                if (exportAllChosen || dr == DialogResult.Yes)
                {
                    chosen = loaded;
                    updatedCsv = string.Format("ALL ({0}: {1})", loaded.Count,
                        string.Join(", ", loaded.Select(c => string.IsNullOrWhiteSpace(c.Coach) ? c.Camera : string.Format("{0} [{1}]", c.Camera, c.Coach))));
                }
                else
                {
                    chosen = new List<LoadedVmtCamera>();
                    foreach (ListViewItem it in lv.Items)
                        if (it.Checked) chosen.Add((LoadedVmtCamera)it.Tag);

                    updatedCsv = chosen.Count >= loaded.Count
                        ? string.Format("ALL ({0}: {1})", chosen.Count,
                            string.Join(", ", chosen.Select(c => string.IsNullOrWhiteSpace(c.Coach) ? c.Camera : string.Format("{0} [{1}]", c.Camera, c.Coach))))
                        : string.Join(", ", chosen.Select(c => c.Camera).Distinct());
                }

                if (rowIndex >= 0 && rowIndex < _dgvExportQueue.Rows.Count)
                {
                    _dgvExportQueue.Rows[rowIndex].Cells["Cameras"].Value = updatedCsv;
                    SyncExportGridToQueue();
                    Storage.SaveExportQueue(_exportQueue);
                }

                try { this.SendToBack(); Application.DoEvents(); } catch { }
                return chosen.Select(c => c.Index).ToList();
            }
        }

        private void ShowIpReferencePopup()
        {
            string info =
                "BU1 DTC   | Same BU: 10.32.1.22   | Diff BU: 10.160.65.22\n" +
                "BU1 TC    | Same BU: 10.32.3.22   | Diff BU: 10.160.67.22\n" +
                "BU2 TC    | Same BU: 10.32.3.22   | Diff BU: 10.160.131.22\n" +
                "BU2 NDTC  | Same BU: 10.32.2.22   | Diff BU: 10.160.130.22\n" +
                "BU5 NDTC  | Same BU: 10.32.2.23   | Diff BU: 10.160.194.22\n" +
                "BU5 TC    | Same BU: 10.32.3.22   | Diff BU: 10.160.195.22\n" +
                "BU6 TC    | Same BU: 10.32.3.22   | Diff BU: 10.161.3.22\n" +
                "BU6 DTC   | Same BU: 10.32.1.22   | Diff BU: 10.161.1.22";
            MessageBox.Show(info, "VB 16-Coach NVR IP Reference", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string FormatAllDetectedSummary(IEnumerable<string> detectedCodes)
        {
            var list = (detectedCodes ?? Enumerable.Empty<string>()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
            if (list.Count == 0) return "ALL (All Cameras)";
            return string.Format("ALL ({0} detected: {1})", list.Count, string.Join(", ", list));
        }

        private string ShowExportCameraPicker(string src, string dst, string currentCsv)
        {
            src = (src ?? "").Trim().Trim('"');
            dst = (dst ?? "").Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(src) || !Directory.Exists(src))
            {
                return ShowMultiCameraPicker("Select Cameras to Export (Folder Not Found)", currentCsv);
            }

            RawFolderAnalysis analysis;
            var prevCursor = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            try
            {
                analysis = MediaProcessor.AnalyzeRawFolder(src, dst, null, null);
            }
            finally
            {
                Cursor.Current = prevCursor;
            }

            if (analysis.Cameras.Count == 0)
            {
                return ShowMultiCameraPicker("Select Cameras to Export (No Raw Files Found)", currentCsv);
            }

            return ShowDetectedCamerasDialog(analysis, currentCsv, "");
        }

        private string ShowDetectedCamerasDialog(RawFolderAnalysis analysis, string currentCsv, string note)
        {
            var preSelected = new HashSet<string>(CameraCatalog.ParseList(currentCsv), StringComparer.OrdinalIgnoreCase);
            bool anyPreMatch = analysis.Cameras.Any(c => preSelected.Contains(c.CameraCode));
            bool selectAllDefault = CameraCatalog.IsAll(currentCsv) || !anyPreMatch;

            string overallRange = "";
            if (analysis.OverallStart.HasValue)
            {
                overallRange = analysis.OverallEnd.HasValue && analysis.OverallEnd.Value != analysis.OverallStart.Value
                    ? string.Format("  |  {0:dd-MM-yyyy HH:mm} to {1:dd-MM-yyyy HH:mm}", analysis.OverallStart.Value, analysis.OverallEnd.Value)
                    : string.Format("  |  {0:dd-MM-yyyy HH:mm}", analysis.OverallStart.Value);
            }

            using (var f = new Form
            {
                Text = "Analyze & Pick Cameras from Raw Folder",
                Size = new Size(680, 470),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Color.FromArgb(245, 247, 250)
            })
            {
                var lblFolder = new Label
                {
                    Text = "Folder: " + analysis.FolderPath,
                    Location = new Point(14, 12),
                    Size = new Size(636, 20),
                    Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                    ForeColor = Color.FromArgb(22, 54, 99),
                    AutoEllipsis = true
                };

                var lblStats = new Label
                {
                    Text = string.Format("Analyzed {0} raw file(s) ({1}) — {2} camera(s) detected{3}",
                        analysis.Files.Count, RawVideoFile.FormatSize(analysis.TotalBytes), analysis.Cameras.Count, overallRange),
                    Location = new Point(14, 34),
                    Size = new Size(636, 20),
                    Font = new Font("Segoe UI", 9f),
                    ForeColor = Color.FromArgb(20, 100, 60)
                };

                var pnlQuick = new FlowLayoutPanel { Location = new Point(12, 58), Size = new Size(640, 34), WrapContents = false };
                int listTop = string.IsNullOrEmpty(note) ? 96 : 118;

                Label lblNote = null;
                if (!string.IsNullOrEmpty(note))
                {
                    lblNote = new Label
                    {
                        Text = note,
                        Location = new Point(14, 94),
                        Size = new Size(636, 20),
                        Font = new Font("Segoe UI", 8.5f, FontStyle.Italic),
                        ForeColor = Color.DarkOrange
                    };
                }

                var lv = new ListView
                {
                    Location = new Point(14, listTop),
                    Size = new Size(636, 378 - listTop),
                    View = View.Details,
                    CheckBoxes = true,
                    FullRowSelect = true,
                    GridLines = true,
                    HeaderStyle = ColumnHeaderStyle.Nonclickable,
                    Font = new Font("Segoe UI", 9.5f),
                    BackColor = Color.White
                };
                lv.Columns.Add("Camera", 100);
                lv.Columns.Add("Coach", 96);
                lv.Columns.Add("Channel", 74);
                lv.Columns.Add("Files", 56, HorizontalAlignment.Right);
                lv.Columns.Add("Size", 86, HorizontalAlignment.Right);
                lv.Columns.Add("Time Range", 200);

                foreach (var cam in analysis.Cameras)
                {
                    var item = new ListViewItem(cam.CameraCode);
                    item.SubItems.Add(cam.Coach);
                    item.SubItems.Add(cam.Channel);
                    item.SubItems.Add(cam.FileCount.ToString());
                    item.SubItems.Add(cam.SizeDisplay);
                    item.SubItems.Add(cam.TimeRangeDisplay);
                    item.Tag = cam.CameraCode;
                    item.Checked = selectAllDefault || preSelected.Contains(cam.CameraCode);
                    lv.Items.Add(item);
                }

                var lblSelectedCount = new Label
                {
                    Location = new Point(14, 392),
                    Size = new Size(420, 22),
                    Font = new Font("Segoe UI", 9f),
                    ForeColor = Color.FromArgb(55, 65, 81)
                };
                var btnOk = new Button { Text = "Apply", Location = new Point(474, 386), Size = new Size(86, 32), DialogResult = DialogResult.OK, BackColor = Color.FromArgb(24, 90, 175), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
                var btnCancel = new Button { Text = "Cancel", Location = new Point(566, 386), Size = new Size(84, 32), DialogResult = DialogResult.Cancel };

                Action updateCount = () =>
                {
                    int checkedCount = 0;
                    foreach (ListViewItem it in lv.Items) if (it.Checked) checkedCount++;
                    lblSelectedCount.Text = string.Format("Selected: {0} of {1} detected camera(s)", checkedCount, lv.Items.Count);
                    btnOk.Enabled = checkedCount > 0;
                };
                lv.ItemChecked += (s, e) => updateCount();
                updateCount();

                Func<string, Func<string, bool>, Button> mkBtn = (text, pred) =>
                {
                    var b = new Button { Text = text, AutoSize = true, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(2), Font = new Font("Segoe UI", 8.5f) };
                    b.Click += (s, e) =>
                    {
                        foreach (ListViewItem it in lv.Items)
                            it.Checked = pred(it.Tag.ToString());
                    };
                    return b;
                };

                pnlQuick.Controls.Add(mkBtn("All (" + analysis.Cameras.Count + ")", c => true));
                var prefixes = new[]
                {
                    new { Label = "DWC", Pred = (Func<string, bool>)(c => c.StartsWith("DWC", StringComparison.OrdinalIgnoreCase)) },
                    new { Label = "GWC", Pred = (Func<string, bool>)(c => c.StartsWith("GWC", StringComparison.OrdinalIgnoreCase)) },
                    new { Label = "PAC", Pred = (Func<string, bool>)(c => c.StartsWith("PAC", StringComparison.OrdinalIgnoreCase)) },
                    new { Label = "CC", Pred = (Func<string, bool>)(c => c.StartsWith("CC", StringComparison.OrdinalIgnoreCase)) },
                    new { Label = "Cab", Pred = (Func<string, bool>)(c => c.IndexOf("FCAM", StringComparison.OrdinalIgnoreCase) >= 0) }
                };
                foreach (var p in prefixes)
                {
                    if (analysis.Cameras.Any(c => p.Pred(c.CameraCode)))
                        pnlQuick.Controls.Add(mkBtn(p.Label, p.Pred));
                }
                pnlQuick.Controls.Add(mkBtn("Clear", c => false));

                f.Controls.AddRange(new Control[] { lblFolder, lblStats, pnlQuick, lv, lblSelectedCount, btnOk, btnCancel });
                if (lblNote != null) f.Controls.Add(lblNote);
                f.AcceptButton = btnOk;
                f.CancelButton = btnCancel;

                if (f.ShowDialog(this) != DialogResult.OK) return null;

                var chosen = new List<string>();
                foreach (ListViewItem it in lv.Items)
                    if (it.Checked) chosen.Add(it.Tag.ToString());

                if (chosen.Count == 0)
                {
                    MessageBox.Show("Select at least one camera (or click Cancel).", "Cameras", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }

                if (chosen.Count >= analysis.Cameras.Count)
                    return FormatAllDetectedSummary(chosen);

                return string.Join(", ", chosen);
            }
        }

        private string ShowMultiCameraPicker(string title, string currentCsv)
        {
            var preSelected = new HashSet<string>(CameraCatalog.ParseList(currentCsv), StringComparer.OrdinalIgnoreCase);
            bool selectAllDefault = CameraCatalog.IsAll(currentCsv);

            using (var f = new Form
            {
                Text = title,
                Size = new Size(370, 440),
                StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                Font = new Font("Segoe UI", 9.5f),
                BackColor = Color.FromArgb(245, 247, 250)
            })
            {
                var lbl = new Label { Text = "Tick one or more cameras:", Location = new Point(14, 12), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Color.FromArgb(22, 54, 99) };
                var pnlQuick = new FlowLayoutPanel { Location = new Point(12, 36), Size = new Size(332, 58) };
                var clb = new CheckedListBox { Location = new Point(14, 98), Size = new Size(328, 246), CheckOnClick = true, Font = new Font("Consolas", 10f) };
                foreach (var cam in CameraCatalog.IndividualCameras)
                    clb.Items.Add(cam, selectAllDefault || preSelected.Contains(cam));

                Func<string, Func<string, bool>, Button> mkBtn = (text, pred) =>
                {
                    var b = new Button { Text = text, AutoSize = true, Padding = new Padding(4, 1, 4, 1), Margin = new Padding(2), Font = new Font("Segoe UI", 8.5f) };
                    b.Click += (s, e) => { for (int i = 0; i < clb.Items.Count; i++) clb.SetItemChecked(i, pred(clb.Items[i].ToString())); };
                    return b;
                };

                pnlQuick.Controls.Add(mkBtn("All", c => true));
                pnlQuick.Controls.Add(mkBtn("DWC", c => c.StartsWith("DWC")));
                pnlQuick.Controls.Add(mkBtn("GWC", c => c.StartsWith("GWC")));
                pnlQuick.Controls.Add(mkBtn("PAC", c => c.StartsWith("PAC")));
                pnlQuick.Controls.Add(mkBtn("CC", c => c.StartsWith("CC")));
                pnlQuick.Controls.Add(mkBtn("Cab (FCAM/LP/RP)", c => c.Contains("FCAM")));
                pnlQuick.Controls.Add(mkBtn("Clear", c => false));

                var btnOk = new Button { Text = "Apply", Location = new Point(168, 356), Size = new Size(84, 32), DialogResult = DialogResult.OK, BackColor = Color.FromArgb(24, 90, 175), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
                var btnCancel = new Button { Text = "Cancel", Location = new Point(260, 356), Size = new Size(82, 32), DialogResult = DialogResult.Cancel };

                f.Controls.AddRange(new Control[] { lbl, pnlQuick, clb, btnOk, btnCancel });
                f.AcceptButton = btnOk;
                f.CancelButton = btnCancel;

                if (f.ShowDialog(this) != DialogResult.OK) return null;

                var chosen = new List<string>();
                foreach (var item in clb.CheckedItems) chosen.Add(item.ToString());
                if (chosen.Count == 0)
                {
                    MessageBox.Show("Select at least one camera (or click Cancel).", "Cameras", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                return CameraCatalog.FormatSummary(chosen);
            }
        }

        private async Task<string> WaitForGuidedActionAsync(string ipToCopy, string message)
        {
            _guidedDecision = new TaskCompletionSource<string>();
            _currentGuidedIp = ipToCopy ?? "";
            _lblGuidedText.Text = message;
            _btnGuidedCopyIp.Enabled = !string.IsNullOrWhiteSpace(_currentGuidedIp);
            _pnlGuidedBar.Visible = true;
            return await _guidedDecision.Task;
        }

        private void RunUiDump()
        {
            var proc = VmtAutomation.FindVmtProcess();
            string dump = VmtAutomation.DumpAllControls(proc);
            _txtDumpOutput.Text = dump;
            File.WriteAllText(Storage.UiDumpPath, dump);
            _lblInspectorStatus.Text = "Saved dump to: " + Storage.UiDumpPath;
        }

        private void RefreshEnvironmentInfo()
        {
            var proc = VmtAutomation.FindVmtProcess();
            _txtEnvInfo.Text = string.Join(Environment.NewLine, new[]
            {
                "App Folder          : " + Storage.AppDir,
                "Running as Admin    : " + VmtAutomation.IsRunAsAdministrator(),
                "VMT_M Running       : " + (proc != null ? "Yes (PID " + proc.Id + ")" : "No"),
                "VMT_M EXE Exists    : " + File.Exists(_settings.VmtExePath) + "  (" + _settings.VmtExePath + ")",
                "ffmpeg.exe Exists   : " + File.Exists(_settings.FfmpegPath) + "  (" + _settings.FfmpegPath + ")",
                "Saved Queue File    : " + Storage.QueuePath,
                "Automation Map File : " + Storage.AutomationMapPath
            });

            string vmtLog = @"C:\VMT\LogFile.txt";
            if (File.Exists(vmtLog))
            {
                try { _txtVmtLogTail.Text = string.Join(Environment.NewLine, File.ReadLines(vmtLog).Reverse().Take(40).Reverse()); }
                catch (Exception ex) { _txtVmtLogTail.Text = "Could not read LogFile.txt: " + ex.Message; }
            }
            else _txtVmtLogTail.Text = "C:\\VMT\\LogFile.txt not found.";
        }

        private void SaveAllState()
        {
            SyncGridToQueue();
            Storage.SaveQueue(_queue);
            SyncExportGridToQueue();
            Storage.SaveExportQueue(_exportQueue);
            _settings.VmtExePath = _txtVmtPath.Text.Trim();
            _settings.OutputRootFolder = _txtRawDir.Text.Trim();
            var activeExport = _exportQueue.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.RawFolder));
            if (activeExport != null)
            {
                _settings.RawSourceFolder = activeExport.RawFolder;
                if (!string.IsNullOrWhiteSpace(activeExport.ExportFolder))
                    _settings.Mp4ExportFolder = activeExport.ExportFolder;
                if (!string.IsNullOrWhiteSpace(activeExport.CamerasCsv))
                    _settings.SelectedCamera = activeExport.CamerasCsv;
            }
            _settings.Username = _txtUsername.Text.Trim();
            _settings.RememberCredentials = _chkRememberPass.Checked;
            _settings.Password = _chkRememberPass.Checked ? _txtPassword.Text : "";
            _settings.GuidedFallbackOnUnmatchedUi = _chkGuidedFallback.Checked;
            if (_cmbVmtVersion != null && _cmbVmtVersion.SelectedItem != null)
                _settings.VmtVersionMode = _cmbVmtVersion.SelectedItem.ToString();
            Storage.SaveJson(Storage.SettingsPath, _settings);
        }

        private void UpdateQueueCell(int rowIndex, string columnName, string text, Color foreColor)
        {
            if (rowIndex < 0) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => UpdateQueueCell(rowIndex, columnName, text, foreColor))); return; }
            if (rowIndex < _dgvQueue.Rows.Count)
            {
                var cell = _dgvQueue.Rows[rowIndex].Cells[columnName];
                cell.Value = text;
                cell.Style.ForeColor = foreColor;
            }
        }

        private void SetProgressSafe(ProgressBar pb, int value)
        {
            if (pb == null || pb.IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => SetProgressSafe(pb, value))); return; }
            int clamped = Math.Max(pb.Minimum, Math.Min(pb.Maximum, value));
            if (pb.Value != clamped) pb.Value = clamped;
        }

        private static void AppendTerminalLine(RichTextBox rtb, string ts, string msg)
        {
            if (rtb == null || rtb.IsDisposed) return;
            Color msgColor = Color.FromArgb(220, 232, 245);
            string upper = (msg ?? "").ToUpperInvariant();
            if (upper.Contains("[FAIL]") || upper.Contains("FATAL") || upper.Contains("ERROR"))
                msgColor = Color.FromArgb(248, 113, 113);
            else if (upper.Contains("[WARN]") || upper.Contains("RETRY") || upper.Contains("SKIP") || upper.Contains("CANCEL") || upper.Contains("STOP"))
                msgColor = Color.FromArgb(252, 211, 77);
            else if (upper.Contains("[PASS]") || upper.Contains("COMPLETED") || upper.Contains("VERIFIED") || upper.Contains("SUCCEEDED") || upper.Contains("VIDEO LOADED") || upper.Contains("EXPORT COMPLETE"))
                msgColor = Color.FromArgb(110, 231, 183);

            rtb.SelectionStart = rtb.TextLength;
            rtb.SelectionLength = 0;
            rtb.SelectionColor = Color.FromArgb(130, 148, 172);
            rtb.AppendText(ts);
            rtb.SelectionColor = msgColor;
            rtb.AppendText(msg + Environment.NewLine);
            rtb.SelectionColor = rtb.ForeColor;
            rtb.SelectionStart = rtb.TextLength;
            rtb.ScrollToCaret();
        }

        private void Log(string msg)
        {
            Storage.AppendLog(msg);
            if (InvokeRequired) { BeginInvoke(new Action(() => Log(msg))); return; }
            string ts = string.Format("[{0:HH:mm:ss}] ", DateTime.Now);
            AppendTerminalLine(_rtbLog, ts, msg);
            AppendTerminalLine(_rtbExportLog, ts, msg);
        }

        private void TestLog(string msg)
        {
            Storage.AppendLog("[TEST] " + msg);
            if (InvokeRequired) { BeginInvoke(new Action(() => TestLog(msg))); return; }
            string ts = string.Format("[{0:HH:mm:ss}] ", DateTime.Now);
            AppendTerminalLine(_rtbTestLog, ts, msg);
            AppendTerminalLine(_rtbLog, ts, "[TEST] " + msg);
        }

        private static void BrowseFolder(TextBox target)
        {
            using (var dlg = new FolderBrowserDialog { SelectedPath = Directory.Exists(target.Text) ? target.Text : "" })
                if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.SelectedPath;
        }

        private static void OpenFolder(string path)
        {
            try
            {
                if (!Directory.Exists(path)) Directory.CreateDirectory(path);
                Process.Start("explorer.exe", path);
            }
            catch (Exception ex) { MessageBox.Show("Could not open folder: " + ex.Message, "Open Folder", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
