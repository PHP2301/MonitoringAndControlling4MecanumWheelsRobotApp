using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using LibVLCSharp.Shared;
using LibVLCSharp.WinForms;

namespace MonitoringAndControllingRobotsApp
{
    public enum DualVideoLayoutMode
    {
        MainFull = 0,
        WebcamFull = 1,
        SplitView = 2,
        PictureInPicture = 3
    }

    public interface IVideoSourceAdapter : IDisposable
    {
        string Protocol { get; }
        void Start(string url);
        void Stop();
        (double fps, double kbps, long frames, long drops, string state) GetStats();
    }

    /// <summary>
    /// Low-latency RTSP/H.264 adapter backed by LibVLCSharp (T2-A04 / VideoSourceAdapter).
    /// Activated automatically when stream URL starts with rtsp:// or rtsps://.
    /// </summary>
    public sealed class RtspLibVlcAdapter : IVideoSourceAdapter
    {
        private static bool _coreInit;
        private static readonly object _initLock = new object();
        private LibVLC _libVlc;
        private MediaPlayer _player;
        private readonly VideoView _view;
        private string _state = "Disconnected";
        private bool _active;

        public string Protocol => "RTSP/H.264";
        public VideoView View => _view;

        public RtspLibVlcAdapter()
        {
            _view = new VideoView
            {
                BackColor = Color.FromArgb(15, 23, 42),
                Visible = false
            };
        }

        private void EnsureInit()
        {
            if (_libVlc != null) return;
            lock (_initLock)
            {
                if (!_coreInit)
                {
                    Core.Initialize();
                    _coreInit = true;
                }
            }
            _libVlc = new LibVLC("--no-audio", "--network-caching=80", "--live-caching=80", "--rtsp-tcp", "--drop-late-frames", "--skip-frames");
            _player = new MediaPlayer(_libVlc);
            _player.Playing += (s, e) => _state = "RTSP Streaming";
            _player.EncounteredError += (s, e) => _state = "RTSP Error";
            _player.Stopped += (s, e) => _state = "Disconnected";
            _view.MediaPlayer = _player;
        }

        public void Start(string url)
        {
            try
            {
                EnsureInit();
                _active = true;
                _state = "RTSP Connecting...";
                using (var media = new Media(_libVlc, url, FromType.FromLocation))
                {
                    media.AddOption(":network-caching=80");
                    media.AddOption(":live-caching=80");
                    media.AddOption(":rtsp-tcp");
                    _player.Play(media);
                }
            }
            catch (Exception ex)
            {
                _state = "RTSP Err: " + ex.Message;
            }
        }

        public void Stop()
        {
            _active = false;
            try { _player?.Stop(); } catch { }
            _state = "Disconnected";
        }

        public (double fps, double kbps, long frames, long drops, string state) GetStats()
        {
            if (!_active || _player == null) return (0, 0, 0, 0, _state);
            double fps = _player.Fps;
            return (fps, 0, 0, 0, _state);
        }

        public void Dispose()
        {
            Stop();
            try { _player?.Dispose(); } catch { }
            try { _libVlc?.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Independent MJPEG HTTP stream receiver (T2-A03).
    /// Disconnecting or stalling one receiver NEVER blocks UI or the second receiver.
    /// </summary>
    public sealed class IndependentMjpegReceiver : IVideoSourceAdapter
    {
        public string Protocol => "MJPEG";
        private readonly string _name;
        private CancellationTokenSource _cts;
        private Task _worker;
        private readonly object _statsLock = new object();

        private double _fps;
        private double _bitrateKbps;
        private long _framesReceived;
        private long _framesDropped;
        private string _state = "Disconnected";
        private bool _running;

        public event Action<Image> OnFrame;
        public event Action<string> OnStatusChanged;

        public IndependentMjpegReceiver(string name)
        {
            _name = name;
        }

        public (double fps, double kbps, long frames, long drops, string state) GetStats()
        {
            lock (_statsLock) return (_fps, _bitrateKbps, _framesReceived, _framesDropped, _state);
        }

        public void Start(string url)
        {
            Stop();
            if (string.IsNullOrWhiteSpace(url)) return;
            _cts = new CancellationTokenSource();
            _running = true;
            SetState("Connecting...");
            _worker = Task.Run(() => RunLoopAsync(url.Trim(), _cts.Token));
        }

        public void Stop()
        {
            _running = false;
            try { _cts?.Cancel(); } catch { }
            _cts = null;
            lock (_statsLock) { _fps = 0; _bitrateKbps = 0; }
            SetState("Disconnected");
        }

        private void SetState(string s)
        {
            lock (_statsLock) _state = s;
            OnStatusChanged?.Invoke(s);
        }

        private async Task RunLoopAsync(string url, CancellationToken ct)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                while (!ct.IsCancellationRequested && _running)
                {
                    try
                    {
                        SetState("Connecting...");
                        using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                        using (var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                        {
                            res.EnsureSuccessStatusCode();
                            SetState("Streaming");
                            using (var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                await ReadMjpegStreamAsync(stream, ct).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        SetState("Reconnecting (" + ex.Message.Split('\n')[0] + ")");
                        lock (_statsLock) { _fps = 0; _bitrateKbps = 0; }
                        try { await Task.Delay(1200, ct).ConfigureAwait(false); } catch { break; }
                    }
                }
            }
            SetState("Disconnected");
        }

        private async Task ReadMjpegStreamAsync(Stream stream, CancellationToken ct)
        {
            byte[] readBuf = new byte[16384];
            var frameBuf = new MemoryStream(65536);
            bool inFrame = false;
            int prevByte = -1;

            var sw = Stopwatch.StartNew();
            int framesInWindow = 0;
            long bytesInWindow = 0;
            long lastEmitMs = 0;

            while (!ct.IsCancellationRequested)
            {
                int n = await stream.ReadAsync(readBuf, 0, readBuf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;

                for (int i = 0; i < n; i++)
                {
                    byte b = readBuf[i];
                    if (!inFrame)
                    {
                        if (prevByte == 0xFF && b == 0xD8)
                        {
                            frameBuf.SetLength(0);
                            frameBuf.WriteByte(0xFF);
                            frameBuf.WriteByte(0xD8);
                            inFrame = true;
                        }
                    }
                    else
                    {
                        frameBuf.WriteByte(b);
                        if (frameBuf.Length > 2 * 1024 * 1024)
                        {
                            inFrame = false;
                            frameBuf.SetLength(0);
                            lock (_statsLock) _framesDropped++;
                        }
                        else if (prevByte == 0xFF && b == 0xD9)
                        {
                            inFrame = false;
                            byte[] jpeg = frameBuf.ToArray();
                            framesInWindow++;
                            bytesInWindow += jpeg.Length;

                            long nowMs = sw.ElapsedMilliseconds;
                            if (nowMs - lastEmitMs >= 33) // cap UI redraw to ~30fps
                            {
                                lastEmitMs = nowMs;
                                try
                                {
                                    using (var ms = new MemoryStream(jpeg))
                                    using (var tmp = Image.FromStream(ms))
                                    {
                                        OnFrame?.Invoke(new Bitmap(tmp));
                                    }
                                    lock (_statsLock) _framesReceived++;
                                }
                                catch
                                {
                                    lock (_statsLock) _framesDropped++;
                                }
                            }
                            else
                            {
                                lock (_statsLock) _framesDropped++;
                            }

                            if (sw.ElapsedMilliseconds >= 1000)
                            {
                                double sec = sw.Elapsed.TotalSeconds;
                                lock (_statsLock)
                                {
                                    _fps = framesInWindow / sec;
                                    _bitrateKbps = (bytesInWindow * 8.0 / 1000.0) / sec;
                                }
                                framesInWindow = 0;
                                bytesInWindow = 0;
                                sw.Restart();
                                lastEmitMs = 0;
                            }
                        }
                    }
                    prevByte = b;
                }
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }

    /// <summary>
    /// Combined WinForms Panel for:
    /// - Lease v1 Session / Role / Ownership Control (T2-A01)
    /// - Cinematic 4 Modes + 3 Framing Presets + TARGET_LOST/SAFETY_STOP (T2-B01)
    /// - Dual Video Manager with 4 Layouts: Main Full, Webcam Full, Split, PiP (T2-A03)
    /// - LiDAR C1M1 Status Panel + Honest Simulation Toggle (T2-B01)
    /// - Network Diagnostics Dashboard + TEST04 Event Logger Export (T2-A04)
    /// </summary>
    public sealed class DualVideoAndDiagnosticsControl : UserControl
    {
        private readonly FilmSessionClient _session;
        private readonly IndependentMjpegReceiver _mainRx = new IndependentMjpegReceiver("Main");
        private readonly IndependentMjpegReceiver _webRx = new IndependentMjpegReceiver("Webcam");
        private readonly RtspLibVlcAdapter _mainRtsp = new RtspLibVlcAdapter();
        private readonly RtspLibVlcAdapter _webRtsp = new RtspLibVlcAdapter();
        private bool _mainIsRtsp;
        private bool _webIsRtsp;
        private DualVideoLayoutMode _layoutMode = DualVideoLayoutMode.SplitView;

        // Lease & Cinematic UI
        private ComboBox _cboRole;
        private CheckBox _chkStrictLease;
        private TextBox _txtTransferTarget;
        private Label _lblLeaseSummary;
        private Label _lblModeSummary;
        private Label _lblLidarSummary;
        private CheckBox _chkLidarSim;
        private ComboBox _cboLidarSimState;

        // Dual Video UI
        private TextBox _txtMainUrl;
        private TextBox _txtWebUrl;
        private Button _btnMainToggle;
        private Button _btnWebToggle;
        private bool _mainOn;
        private bool _webOn;
        private Panel _videoStage;
        private PictureBox _pbMain;
        private PictureBox _pbWeb;
        private Label _lblMainOverlay;
        private Label _lblWebOverlay;

        // Network Diagnostics & Event Log UI
        private Label _lblNetStats;
        private TextBox _txtEventLog;
        private System.Windows.Forms.Timer _refreshTimer;

        public DualVideoAndDiagnosticsControl(FilmSessionClient session)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            BackColor = Color.White;
            Dock = DockStyle.Fill;

            BuildUi();
            WireReceivers();

            _session.OnStateChanged += snap =>
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(new Action(() => RenderSnapshot(snap))); } catch { }
                }
            };

            _refreshTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _refreshTimer.Tick += (s, e) => RefreshDiagnostics();
            _refreshTimer.Start();
        }

        public void SetDefaultStreamUrls(string camIp, string piIp)
        {
            if (_txtMainUrl != null && !string.IsNullOrWhiteSpace(camIp))
                _txtMainUrl.Text = camIp.StartsWith("http") ? camIp : $"http://{camIp}:8080/video";
            if (_txtWebUrl != null && !string.IsNullOrWhiteSpace(piIp))
                _txtWebUrl.Text = piIp.StartsWith("http") ? piIp : $"http://{piIp}:8000/stream";
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(6)
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));   // Lease + Cinematic Mode + Framing
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));   // Dual Video URLs + 4 Layout buttons
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));   // Dual Video Stage
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 126f));  // LiDAR + Net Diagnostics + TEST04 Log

            // === ROW 0: LEASE v1 & CINEMATIC MODE / FRAMING ===
            var leaseBox = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.FromArgb(248, 250, 252), Padding = new Padding(4) };
            leaseBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            leaseBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            leaseBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));

            var leaseRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            leaseRow.Controls.Add(new Label { Text = "Vai trò:", AutoSize = true, Padding = new Padding(0, 5, 2, 0), Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) });
            _cboRole = new ComboBox { Width = 92, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 8.0f) };
            _cboRole.Items.AddRange(new object[] { "OBSERVER", "OPERATOR", "CAMERA" });
            _cboRole.SelectedIndex = 0;
            _cboRole.SelectedIndexChanged += (s, e) => _session.SetRole(_cboRole.SelectedItem.ToString());
            leaseRow.Controls.Add(_cboRole);

            _chkStrictLease = new CheckBox { Text = "Lease chặt", Checked = true, AutoSize = true, Padding = new Padding(2, 4, 2, 0), Font = new Font("Segoe UI", 8.0f) };
            _chkStrictLease.CheckedChanged += (s, e) => _session.StrictLeaseEnabled = _chkStrictLease.Checked;
            leaseRow.Controls.Add(_chkStrictLease);

            leaseRow.Controls.Add(MakeSmallBtn("Xin quyền", Color.FromArgb(16, 185, 129), Color.White, () => _session.RequestLease()));
            leaseRow.Controls.Add(MakeSmallBtn("Nhả quyền", Color.FromArgb(245, 158, 11), Color.White, () => _session.ReleaseLease()));
            _txtTransferTarget = new TextBox { Width = 96, Font = new Font("Consolas", 8.0f), Text = "" };
            leaseRow.Controls.Add(_txtTransferTarget);
            leaseRow.Controls.Add(MakeSmallBtn("Chuyển", Color.FromArgb(29, 92, 229), Color.White, () => _session.TransferLease(_txtTransferTarget.Text)));

            _lblLeaseSummary = new Label { Text = $"ID: {_session.DeviceId} | Chờ STATUS Pi...", AutoSize = true, Padding = new Padding(4, 5, 0, 0), Font = new Font("Segoe UI", 8.0f, FontStyle.Bold), ForeColor = Color.FromArgb(51, 65, 85) };
            leaseRow.Controls.Add(_lblLeaseSummary);
            leaseBox.Controls.Add(leaseRow, 0, 0);

            // Cinematic 4 modes + 3 framing presets
            var modeRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            modeRow.Controls.Add(new Label { Text = "Mode:", AutoSize = true, Padding = new Padding(0, 5, 2, 0), Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) });
            modeRow.Controls.Add(MakeSmallBtn("IDLE", Color.FromArgb(241, 245, 249), Color.FromArgb(51, 65, 85), () => _session.SetCinematicMode("IDLE")));
            modeRow.Controls.Add(MakeSmallBtn("GIMBAL_ONLY", Color.FromArgb(238, 244, 254), Color.FromArgb(29, 92, 229), () => _session.SetCinematicMode("GIMBAL_ONLY")));
            modeRow.Controls.Add(MakeSmallBtn("FOLLOW", Color.FromArgb(220, 252, 231), Color.FromArgb(21, 128, 61), () => _session.SetCinematicMode("FOLLOW")));
            modeRow.Controls.Add(MakeSmallBtn("ORBIT_360", Color.FromArgb(238, 242, 255), Color.FromArgb(67, 56, 202), () => _session.SetCinematicMode("ORBIT_360")));

            modeRow.Controls.Add(new Label { Text = "  Bố cục:", AutoSize = true, Padding = new Padding(4, 5, 2, 0), Font = new Font("Segoe UI", 8.2f, FontStyle.Bold) });
            modeRow.Controls.Add(MakeSmallBtn("Trái", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => _session.SetFramingPreset("LEFT")));
            modeRow.Controls.Add(MakeSmallBtn("Giữa", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => _session.SetFramingPreset("CENTER")));
            modeRow.Controls.Add(MakeSmallBtn("Phải", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => _session.SetFramingPreset("RIGHT")));
            leaseBox.Controls.Add(modeRow, 0, 1);

            _lblModeSummary = new Label
            {
                Dock = DockStyle.Fill,
                Text = "Robot thực tế: IDLE | Yêu cầu: IDLE | Framing: CENTER | ACK: Chưa có",
                Font = new Font("Consolas", 8.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(29, 92, 229),
                TextAlign = ContentAlignment.MiddleLeft
            };
            leaseBox.Controls.Add(_lblModeSummary, 0, 2);
            root.Controls.Add(leaseBox, 0, 0);

            // === ROW 1: DUAL VIDEO URLS + 4 LAYOUT BUTTONS ===
            var vidBar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 3, 0, 0) };
            _txtMainUrl = new TextBox { Width = 148, Text = "http://192.168.2.104:8080/video", Font = new Font("Consolas", 7.8f) };
            _btnMainToggle = MakeSmallBtn("▶ Main", Color.FromArgb(29, 92, 229), Color.White, ToggleMainStream);
            _txtWebUrl = new TextBox { Width = 148, Text = "http://192.168.2.93:8000/stream", Font = new Font("Consolas", 7.8f) };
            _btnWebToggle = MakeSmallBtn("▶ WebCV", Color.FromArgb(16, 185, 129), Color.White, ToggleWebStream);

            vidBar.Controls.Add(_txtMainUrl);
            vidBar.Controls.Add(_btnMainToggle);
            vidBar.Controls.Add(_txtWebUrl);
            vidBar.Controls.Add(_btnWebToggle);
            vidBar.Controls.Add(MakeSmallBtn("Main Full", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => SetVideoLayout(DualVideoLayoutMode.MainFull)));
            vidBar.Controls.Add(MakeSmallBtn("Web Full", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => SetVideoLayout(DualVideoLayoutMode.WebcamFull)));
            vidBar.Controls.Add(MakeSmallBtn("Split", Color.FromArgb(238, 244, 254), Color.FromArgb(29, 92, 229), () => SetVideoLayout(DualVideoLayoutMode.SplitView)));
            vidBar.Controls.Add(MakeSmallBtn("PiP", Color.FromArgb(241, 245, 249), Color.FromArgb(15, 23, 42), () => SetVideoLayout(DualVideoLayoutMode.PictureInPicture)));
            root.Controls.Add(vidBar, 0, 1);

            // === ROW 2: DUAL VIDEO STAGE ===
            _videoStage = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(15, 23, 42), BorderStyle = BorderStyle.FixedSingle };
            _pbMain = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(15, 23, 42) };
            _pbWeb = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(30, 41, 59), BorderStyle = BorderStyle.FixedSingle };

            _lblMainOverlay = new Label { Text = "Camera chính: Offline", BackColor = Color.FromArgb(160, 15, 23, 42), ForeColor = Color.White, AutoSize = true, Font = new Font("Consolas", 7.8f, FontStyle.Bold), Location = new Point(6, 6) };
            _lblWebOverlay = new Label { Text = "Webcam CV: Offline", BackColor = Color.FromArgb(160, 15, 23, 42), ForeColor = Color.LightGreen, AutoSize = true, Font = new Font("Consolas", 7.8f, FontStyle.Bold), Location = new Point(6, 6) };
            _pbMain.Controls.Add(_lblMainOverlay);
            _pbWeb.Controls.Add(_lblWebOverlay);

            _videoStage.Controls.Add(_pbMain);
            _videoStage.Controls.Add(_pbWeb);
            _videoStage.Controls.Add(_mainRtsp.View);
            _videoStage.Controls.Add(_webRtsp.View);
            _videoStage.Resize += (s, e) => LayoutVideoStage();
            root.Controls.Add(_videoStage, 0, 2);

            // === ROW 3: LIDAR C1M1 STATUS + NETWORK DIAGNOSTICS + TEST04 EVENT LOG ===
            var diagGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(0, 4, 0, 0) };
            diagGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
            diagGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
            diagGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));
            diagGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            // LiDAR panel (separates person_found vs distance_valid, LIDAR_SLOW vs SAFETY_STOP, simulation badge)
            var lidarBox = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(248, 250, 252), Padding = new Padding(4), WrapContents = true };
            _lblLidarSummary = new Label
            {
                Text = "LiDAR C1M1: person_found=0 | distance_valid=0 (--) | Nguồn: NONE | Trạng thái: OFF",
                AutoSize = true,
                Font = new Font("Consolas", 8.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(51, 65, 85)
            };
            _chkLidarSim = new CheckBox { Text = "Mô phỏng LiDAR (test UI)", AutoSize = true, Font = new Font("Segoe UI", 7.8f) };
            _cboLidarSimState = new ComboBox { Width = 116, DropDownStyle = ComboBoxStyle.DropDownList, Font = new Font("Segoe UI", 7.8f), Enabled = false };
            _cboLidarSimState.Items.AddRange(new object[] { "OK (1.45m)", "LIDAR_SLOW (0.78m)", "SAFETY_STOP (0.42m)", "NO_DIST (valid=0)" });
            _cboLidarSimState.SelectedIndex = 0;
            _chkLidarSim.CheckedChanged += (s, e) => { _cboLidarSimState.Enabled = _chkLidarSim.Checked; ApplyLidarSim(); };
            _cboLidarSimState.SelectedIndexChanged += (s, e) => ApplyLidarSim();
            lidarBox.Controls.Add(_lblLidarSummary);
            lidarBox.Controls.Add(_chkLidarSim);
            lidarBox.Controls.Add(_cboLidarSimState);
            diagGrid.Controls.Add(lidarBox, 0, 0);

            // Network stats + Export TEST04 Event Log
            var netBox = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(248, 250, 252), Padding = new Padding(4), WrapContents = true };
            _lblNetStats = new Label
            {
                Text = "UDP RTT: -- ms | Jitter: -- ms | Loss: 0.0% | Video: 0/0 FPS",
                AutoSize = true,
                Font = new Font("Consolas", 8.0f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42)
            };
            var btnExportLog = MakeSmallBtn("Xuất Event Log (TEST04)", Color.FromArgb(29, 92, 229), Color.White, ExportEventLog);
            netBox.Controls.Add(_lblNetStats);
            netBox.Controls.Add(btnExportLog);
            diagGrid.Controls.Add(netBox, 1, 0);

            _txtEventLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 7.6f),
                BackColor = Color.FromArgb(250, 252, 255)
            };
            diagGrid.Controls.Add(_txtEventLog, 0, 1);
            diagGrid.SetColumnSpan(_txtEventLog, 2);
            root.Controls.Add(diagGrid, 0, 3);

            Controls.Add(root);
            LayoutVideoStage();
        }

        private Button MakeSmallBtn(string text, Color bg, Color fg, Action onClick)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                Height = 24,
                Padding = new Padding(4, 0, 4, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = fg,
                Font = new Font("Segoe UI", 7.8f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(2, 1, 2, 1)
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.Click += (s, e) => onClick?.Invoke();
            return b;
        }

        private void WireReceivers()
        {
            _mainRx.OnFrame += img =>
            {
                if (IsDisposed || !IsHandleCreated) { img.Dispose(); return; }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        var old = _pbMain.Image;
                        _pbMain.Image = img;
                        old?.Dispose();
                    }));
                }
                catch { img.Dispose(); }
            };
            _webRx.OnFrame += img =>
            {
                if (IsDisposed || !IsHandleCreated) { img.Dispose(); return; }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        var old = _pbWeb.Image;
                        _pbWeb.Image = img;
                        old?.Dispose();
                    }));
                }
                catch { img.Dispose(); }
            };
        }

        private void ToggleMainStream()
        {
            _mainOn = !_mainOn;
            if (_mainOn)
            {
                string url = (_txtMainUrl.Text ?? "").Trim();
                _mainIsRtsp = url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase);
                if (_mainIsRtsp) { _mainRx.Stop(); _mainRtsp.Start(url); }
                else { _mainRtsp.Stop(); _mainRx.Start(url); }
                _btnMainToggle.Text = "■ Main";
                _btnMainToggle.BackColor = Color.FromArgb(220, 38, 38);
                LayoutVideoStage();
            }
            else
            {
                _mainRx.Stop();
                _mainRtsp.Stop();
                _mainIsRtsp = false;
                _btnMainToggle.Text = "▶ Main";
                _btnMainToggle.BackColor = Color.FromArgb(29, 92, 229);
                LayoutVideoStage();
            }
        }

        private void ToggleWebStream()
        {
            _webOn = !_webOn;
            if (_webOn)
            {
                string url = (_txtWebUrl.Text ?? "").Trim();
                _webIsRtsp = url.StartsWith("rtsp://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("rtsps://", StringComparison.OrdinalIgnoreCase);
                if (_webIsRtsp) { _webRx.Stop(); _webRtsp.Start(url); }
                else { _webRtsp.Stop(); _webRx.Start(url); }
                _btnWebToggle.Text = "■ WebCV";
                _btnWebToggle.BackColor = Color.FromArgb(220, 38, 38);
                LayoutVideoStage();
            }
            else
            {
                _webRx.Stop();
                _webRtsp.Stop();
                _webIsRtsp = false;
                _btnWebToggle.Text = "▶ WebCV";
                _btnWebToggle.BackColor = Color.FromArgb(16, 185, 129);
                LayoutVideoStage();
            }
        }

        public void SetVideoLayout(DualVideoLayoutMode mode)
        {
            _layoutMode = mode;
            LayoutVideoStage();
        }

        private void LayoutVideoStage()
        {
            if (_videoStage == null) return;
            int w = Math.Max(100, _videoStage.ClientSize.Width);
            int h = Math.Max(80, _videoStage.ClientSize.Height);

            Control mainCtrl = _mainIsRtsp ? (Control)_mainRtsp.View : _pbMain;
            Control webCtrl = _webIsRtsp ? (Control)_webRtsp.View : _pbWeb;
            _pbMain.Visible = false;
            _pbWeb.Visible = false;
            _mainRtsp.View.Visible = false;
            _webRtsp.View.Visible = false;

            switch (_layoutMode)
            {
                case DualVideoLayoutMode.MainFull:
                    mainCtrl.Visible = true;
                    mainCtrl.SetBounds(0, 0, w, h);
                    break;
                case DualVideoLayoutMode.WebcamFull:
                    webCtrl.Visible = true;
                    webCtrl.SetBounds(0, 0, w, h);
                    break;
                case DualVideoLayoutMode.SplitView:
                    mainCtrl.Visible = true;
                    webCtrl.Visible = true;
                    int half = w / 2;
                    mainCtrl.SetBounds(0, 0, half - 1, h);
                    webCtrl.SetBounds(half + 1, 0, w - half - 1, h);
                    break;
                case DualVideoLayoutMode.PictureInPicture:
                    mainCtrl.Visible = true;
                    webCtrl.Visible = true;
                    mainCtrl.SetBounds(0, 0, w, h);
                    int pipW = Math.Max(120, w / 3);
                    int pipH = Math.Max(75, h / 3);
                    webCtrl.SetBounds(w - pipW - 8, h - pipH - 8, pipW, pipH);
                    webCtrl.BringToFront();
                    break;
            }
        }

        private void ApplyLidarSim()
        {
            if (!_chkLidarSim.Checked)
            {
                _session.SetSimulatedLidar(false, false, false, 0f, "OFF");
                return;
            }
            switch (_cboLidarSimState.SelectedIndex)
            {
                case 0: _session.SetSimulatedLidar(true, true, true, 1.45f, "OK"); break;
                case 1: _session.SetSimulatedLidar(true, true, true, 0.78f, "LIDAR_SLOW"); break;
                case 2: _session.SetSimulatedLidar(true, true, true, 0.42f, "SAFETY_STOP"); break;
                default: _session.SetSimulatedLidar(true, true, false, 0f, "STALE"); break;
            }
        }

        private void RenderSnapshot(FilmLeaseSnapshot s)
        {
            string ownerTxt = string.IsNullOrEmpty(s.OwnerDevice) ? "Trống" : s.OwnerDevice;
            string stopTxt = $"Xe:{(s.VehicleStopped ? "Dừng" : "Chạy")} Gim:{(s.GimbalStopped ? "Dừng" : "Chạy")}";
            _lblLeaseSummary.Text = s.HasPiStatus
                ? $"Owner:{ownerTxt} ({s.TtlMs}ms) | {stopTxt} | {(s.IsOwner ? "BẠN ĐANG GIỮ QUYỀN" : s.Role)}"
                : $"ID:{s.DeviceId} | Chưa nhận STATUS Lease từ Pi";
            _lblLeaseSummary.ForeColor = s.IsOwner ? Color.FromArgb(21, 128, 61) : Color.FromArgb(51, 65, 85);

            string warn = "";
            if (s.GameSirOverride) warn = " [GAMESIR ƯU TIÊN]";
            if (s.ActualMode == "SAFETY_STOP") warn += " [⚠ SAFETY_STOP]";
            else if (s.ActualMode == "TARGET_LOST") warn += " [⚠ TARGET_LOST]";

            _lblModeSummary.Text = $"Thực tế: {s.ActualMode} | Yêu cầu: {s.RequestedMode} | Bố cục: {s.ActualFraming} | {s.LastAckText}{warn}";
            _lblModeSummary.ForeColor = (s.ActualMode == "SAFETY_STOP" || !s.LastAckOk)
                ? Color.FromArgb(220, 38, 38)
                : (s.ActualMode == "TARGET_LOST" ? Color.FromArgb(180, 83, 9) : Color.FromArgb(29, 92, 229));

            // LiDAR panel: strictly distinguish person_found vs distance_valid, and hide stale distance when invalid
            string distTxt = s.DistanceValid ? $"{s.DistanceM:F2} m" : "--";
            string simTag = s.LidarSimulated ? " [MÔ PHỎNG — KHÔNG PHẢI C1M1 THẬT]" : "";
            _lblLidarSummary.Text = $"LiDAR: person={(s.PersonFound ? 1 : 0)} | valid={(s.DistanceValid ? 1 : 0)} ({distTxt}) | Nguồn:{s.DistanceSource} | {s.LidarState}{simTag}";
            _lblLidarSummary.ForeColor = s.LidarState == "SAFETY_STOP"
                ? Color.FromArgb(220, 38, 38)
                : (s.LidarState == "LIDAR_SLOW" ? Color.FromArgb(180, 83, 9) : Color.FromArgb(21, 128, 61));
        }

        private void RefreshDiagnostics()
        {
            if (IsDisposed) return;
            var s = _session.GetSnapshot();
            RenderSnapshot(s);

            var m = _mainIsRtsp ? _mainRtsp.GetStats() : _mainRx.GetStats();
            var w = _webIsRtsp ? _webRtsp.GetStats() : _webRx.GetStats();
            _lblMainOverlay.Text = $"Camera chính ({(_mainIsRtsp ? "RTSP" : "MJPEG")}): {m.state} | {m.fps:F1} FPS | {m.kbps:F0} kbps | drop:{m.drops}";
            _lblWebOverlay.Text = $"Webcam CV ({(_webIsRtsp ? "RTSP" : "MJPEG")}): {w.state} | {w.fps:F1} FPS | {w.kbps:F0} kbps | drop:{w.drops}";
            _lblNetStats.Text = $"UDP RTT: {s.LastRttMs:F1}ms (avg {s.AvgRttMs:F1}) | Jitter: {s.JitterMs:F1}ms | Loss: {s.UdpLossPercent:F2}% ({s.UdpLostPackets}/{s.UdpRxPackets + s.UdpLostPackets})";

            var evs = _session.GetEventsSnapshot();
            int start = Math.Max(0, evs.Count - 12);
            var sb = new StringBuilder();
            for (int i = evs.Count - 1; i >= start; i--)
            {
                var e = evs[i];
                sb.AppendLine($"[{e.TimestampUtc.ToLocalTime():HH:mm:ss.fff}] {e.EventType}: {e.Detail}");
            }
            if (_txtEventLog.Text != sb.ToString()) _txtEventLog.Text = sb.ToString();
        }

        private void ExportEventLog()
        {
            using (var sfd = new SaveFileDialog
            {
                Filter = "CSV Event Log (*.csv)|*.csv|JSON Lines (*.jsonl)|*.jsonl",
                FileName = $"filmbot_events_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            })
            {
                if (sfd.ShowDialog() != DialogResult.OK) return;
                if (sfd.FileName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                    _session.ExportEventsJsonLines(sfd.FileName);
                else
                    _session.ExportEventsCsv(sfd.FileName);
                MessageBox.Show("Đã xuất Event Log TEST04 thành công:\n" + sfd.FileName, "FilmBot Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _refreshTimer?.Stop();
                _refreshTimer?.Dispose();
                _mainRx?.Dispose();
                _webRx?.Dispose();
                _mainRtsp?.Dispose();
                _webRtsp?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
