using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MonitoringAndControllingRobotsApp
{
    public partial class AppForm
    {
        // =========================================================================
        // UDP 5001 GIMBAL (0x20/0x21) & BLE STATUS (0x22) CONTROLLER + WINFORMS UI
        // =========================================================================

        private GimbalUdpController _gimbalController;
        private FilmSessionClient _filmSession;
        private Button _tabBtnGallery;
        private Button _tabBtnDualVideo;
        private RemoteMediaGalleryControl _galleryControl;
        private DualVideoAndDiagnosticsControl _dualVideoControl;
        private readonly object _udpLinkStateLock = new object();
        private long _lastValidUdpLinkMs = 0; // Cập nhật CHỈ khi 86B hoặc 0x22 hợp lệ CRC
        private GimbalTelemetryFrame _latestGimbalTelemetry;
        private BleStatusFrame _latestBleStatus;
        private string _lastGimbalAckText = "ACK: Chưa có lệnh";
        private bool _lastGimbalAckOk = true;

        private System.Windows.Forms.Timer _gimbalBleUiTimer;

        // Top Header Pills bổ sung (BT Pi & Cảnh báo E-STOP đỏ)
        private ModernStatusPill _piBtPillBadge;
        private ModernStatusPill _eStopPillBadge;

        // Tab 5 trong _leftGraphCard: Gimbal & BLE (UDP 5001)
        private Button _tabBtnGimbalBle;
        private Panel _gimbalBlePanel;

        // Controls bên trong _gimbalBlePanel
        private Label _lblPanelUdpStatus;
        private Label _lblPanelPiBtStatus;
        private Label _lblPanelEStopStatus;
        private Label _lblBleStaleHint;
        private FlowLayoutPanel _bleDevicesFlow;
        private Label _lblGimbalAngles;
        private Label _lblGimbalMeta;
        private Label _lblGimbalAck;
        private Label _lblGimbalSpeedVal;
        private TrackBar _tbGimbalSpeed;

        private void InitGimbalBleUdpSubsystem()
        {
            _filmSession = new FilmSessionClient(
                () => isConnected && udpClient != null && serverEndPoint != null,
                SendUdpRawBytes
            );

            _gimbalController = new GimbalUdpController(
                () => isConnected && udpClient != null && serverEndPoint != null,
                SendUdpRawBytes
            );

            _gimbalController.OnCommandResult += (cmd, seq, acked, retriesUsed, msg) =>
            {
                if (this.IsDisposed || !this.IsHandleCreated) return;
                try
                {
                    this.BeginInvoke(new Action(() =>
                    {
                        _lastGimbalAckOk = acked;
                        _lastGimbalAckText = (acked ? "✓ " : "✗ ") + msg;
                        LabelAnnouncement.Text = "Gimbal UDP: " + _lastGimbalAckText;
                        RefreshGimbalBleUi();
                    }));
                }
                catch { }
            };

            // Hủy vòng xoay & gửi STOP khi mất focus cửa sổ
            this.Deactivate += (s, e) =>
            {
                if (_gimbalController != null && _gimbalController.IsVelocityActive)
                {
                    _gimbalController.StopMotion(true);
                }
            };

            _gimbalBleUiTimer = new System.Windows.Forms.Timer { Interval = 250 };
            _gimbalBleUiTimer.Tick += (s, e) =>
            {
                RefreshUdpLivenessAndGimbalBleUi();
            };
            _gimbalBleUiTimer.Start();
        }

        private void SendUdpRawBytes(byte[] packet)
        {
            var client = udpClient;
            var ep = serverEndPoint;
            if (!isConnected || client == null || ep == null || packet == null) return;
            try
            {
                client.Send(packet, packet.Length, ep);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("SendUdpRawBytes error: " + ex.Message);
            }
        }

        private long NowTickMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private void MarkValidUdpLinkPacket(long nowMs)
        {
            lock (_udpLinkStateLock)
            {
                _lastValidUdpLinkMs = nowMs;
            }
        }

        private bool IsUdpLinkAlive(long nowMs)
        {
            long last;
            lock (_udpLinkStateLock)
            {
                last = _lastValidUdpLinkMs;
            }
            return isConnected && last > 0 && (nowMs - last) <= UdpGimbalBleProtocol.UdpLinkTimeoutMs;
        }

        private void ResetUdpLinkAndGimbalState(bool sendFinalStopIfMoving)
        {
            lock (_udpLinkStateLock)
            {
                _lastValidUdpLinkMs = 0;
            }
            _gimbalController?.ResetOnTransportChange(sendFinalStopIfMoving);
        }

        private void HandleIncomingGimbalTelemetry(GimbalTelemetryFrame tel)
        {
            if (tel == null) return;
            lock (_udpLinkStateLock)
            {
                _latestGimbalTelemetry = tel;
            }
            _gimbalController?.OnGimbalTelemetryReceived(tel);

            if (!this.IsDisposed && this.IsHandleCreated)
            {
                try { this.BeginInvoke(new Action(RefreshGimbalBleUi)); } catch { }
            }
        }

        private void HandleIncomingBleStatus(BleStatusFrame status)
        {
            if (status == null) return;
            MarkValidUdpLinkPacket(status.ReceivedAtMs);
            lock (_udpLinkStateLock)
            {
                _latestBleStatus = status;
            }

            if (!this.IsDisposed && this.IsHandleCreated)
            {
                try { this.BeginInvoke(new Action(RefreshUdpLivenessAndGimbalBleUi)); } catch { }
            }
        }

        private void BuildGimbalBleTabPanel()
        {
            _gimbalBlePanel = new Panel
            {
                BackColor = CardSurface,
                Dock = DockStyle.Fill,
                AutoScroll = true,
                Padding = new Padding(10, 8, 10, 10),
                Visible = false
            };

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Padding = new Padding(2),
                BackColor = CardSurface
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            // --- 1. THANH TRẠNG THÁI UDP 5001 / BLUETOOTH PI / E-STOP ---
            var statusRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 3,
                Margin = new Padding(0, 0, 0, 8)
            };
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4f));

            _lblPanelUdpStatus = MakeBadgeLabel("● UDP 5001: Mất tín hiệu", DangerRedSoft, DangerRed);
            _lblPanelPiBtStatus = MakeBadgeLabel("BT Pi: Chưa xác định", PillBgSoft, TextMuted);
            _lblPanelEStopStatus = MakeBadgeLabel("E-STOP: Chưa rõ", PillBgSoft, TextMuted);

            statusRow.Controls.Add(_lblPanelUdpStatus, 0, 0);
            statusRow.Controls.Add(_lblPanelPiBtStatus, 1, 0);
            statusRow.Controls.Add(_lblPanelEStopStatus, 2, 0);
            root.Controls.Add(statusRow, 0, 0);

            // --- 2. DANH SÁCH THIẾT BỊ BLE ĐỘNG (FRAME 0x22) ---
            var bleTitle = new Label
            {
                Text = "THIẾT BỊ BLE TRÊN RASPBERRY PI (FRAME 0x22)",
                Font = new Font("Segoe UI", 8.8F, FontStyle.Bold),
                ForeColor = TechBlue,
                AutoSize = true,
                Margin = new Padding(2, 2, 0, 4)
            };
            root.Controls.Add(bleTitle, 0, 1);

            _lblBleStaleHint = new Label
            {
                Text = "Chưa nhận frame 0x22 từ Pi (trạng thái BLE chưa xác định).",
                Font = new Font("Segoe UI", 8.2F, FontStyle.Italic),
                ForeColor = TextMuted,
                AutoSize = true,
                Margin = new Padding(2, 0, 0, 4)
            };
            root.Controls.Add(_lblBleStaleHint, 0, 2);

            _bleDevicesFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = new Padding(6),
                Margin = new Padding(0, 0, 0, 10)
            };
            _bleDevicesFlow.SizeChanged += (s, e) =>
            {
                _lastBleRenderSignature = null;
                RefreshGimbalBleUi();
            };
            root.Controls.Add(_bleDevicesFlow, 0, 3);

            // --- 3. TELEMETRY GIMBAL DJI RS 3 MINI (FRAME 0x21) ---
            var gimTitle = new Label
            {
                Text = "ĐIỀU KHIỂN & TELEMETRY GIMBAL DJI RS 3 MINI (UDP 5001: 0x20 / 0x21)",
                Font = new Font("Segoe UI", 8.8F, FontStyle.Bold),
                ForeColor = TechBlue,
                AutoSize = true,
                Margin = new Padding(2, 4, 0, 4)
            };
            root.Controls.Add(gimTitle, 0, 4);

            var telBox = new Panel
            {
                Dock = DockStyle.Top,
                Height = 76,
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = new Padding(10, 6, 10, 6),
                Margin = new Padding(0, 0, 0, 8),
                BorderStyle = BorderStyle.FixedSingle
            };

            _lblGimbalAngles = new Label
            {
                Text = "Pan: --   |   Tilt: --   |   Roll: --",
                Font = new Font("Consolas", 11F, FontStyle.Bold),
                ForeColor = TextHeading,
                AutoSize = true,
                Location = new Point(10, 6)
            };
            _lblGimbalMeta = new Label
            {
                Text = "Pin: --   |   Trạng thái: --   |   Chuyển động: --   |   Calib: --",
                Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
                ForeColor = TextBody,
                AutoSize = true,
                Location = new Point(10, 30)
            };
            _lblGimbalAck = new Label
            {
                Text = _lastGimbalAckText,
                Font = new Font("Consolas", 8.5F, FontStyle.Bold),
                ForeColor = TechBlue,
                AutoSize = true,
                Location = new Point(10, 50)
            };
            telBox.Controls.Add(_lblGimbalAngles);
            telBox.Controls.Add(_lblGimbalMeta);
            telBox.Controls.Add(_lblGimbalAck);
            root.Controls.Add(telBox, 0, 5);

            // --- 4. THANH TỐC ĐỘ SPEED_PCT (0 = MẶC ĐỊNH 75% HOẶC 10..100%) ---
            var speedPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 42,
                ColumnCount = 2,
                Margin = new Padding(0, 0, 0, 6)
            };
            speedPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175f));
            speedPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            _lblGimbalSpeedVal = new Label
            {
                Text = "SPEED_PCT: 75%",
                Font = new Font("Segoe UI", 8.8F, FontStyle.Bold),
                ForeColor = TextHeading,
                TextAlign = ContentAlignment.MiddleLeft,
                Dock = DockStyle.Fill
            };
            // Value 0 -> speedPct=0 (Pi mặc định 75%); Value 1..91 -> speedPct=10..100
            _tbGimbalSpeed = new TrackBar
            {
                Minimum = 0,
                Maximum = 91,
                Value = 66, // 66 + 9 = 75%
                TickFrequency = 10,
                Dock = DockStyle.Fill
            };
            _tbGimbalSpeed.ValueChanged += (s, e) =>
            {
                int v = _tbGimbalSpeed.Value;
                byte pct = (v == 0) ? (byte)0 : (byte)(v + 9);
                if (_gimbalController != null) _gimbalController.SpeedPct = pct;
                _lblGimbalSpeedVal.Text = (pct == 0) ? "SPEED_PCT: Mặc định (75%)" : $"SPEED_PCT: {pct}%";
            };
            speedPanel.Controls.Add(_lblGimbalSpeedVal, 0, 0);
            speedPanel.Controls.Add(_tbGimbalSpeed, 1, 0);
            root.Controls.Add(speedPanel, 0, 6);

            // --- 5. CỤM NÚT GIỮ PAN / TILT / ROLL (MOVE_VEL 0x01 @ ~15Hz -> STOP 0x00) ---
            var holdRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 38,
                ColumnCount = 6,
                Margin = new Padding(0, 0, 0, 6)
            };
            for (int i = 0; i < 6; i++) holdRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.66f));

            holdRow.Controls.Add(MakeGimbalHoldButton("◀ Pan-", -1f, 0f, 0f, "GIMBAL_LEFT"), 0, 0);
            holdRow.Controls.Add(MakeGimbalHoldButton("Pan+ ▶", 1f, 0f, 0f, "GIMBAL_RIGHT"), 1, 0);
            holdRow.Controls.Add(MakeGimbalHoldButton("▲ Tilt+", 0f, 1f, 0f, "GIMBAL_UP"), 2, 0);
            holdRow.Controls.Add(MakeGimbalHoldButton("▼ Tilt-", 0f, -1f, 0f, "GIMBAL_DOWN"), 3, 0);
            holdRow.Controls.Add(MakeGimbalHoldButton("↶ Roll-", 0f, 0f, -1f, null), 4, 0);
            holdRow.Controls.Add(MakeGimbalHoldButton("↷ Roll+", 0f, 0f, 1f, null), 5, 0);
            root.Controls.Add(holdRow, 0, 7);

            // --- 6. CỤM NÚT LỆNH MỘT LẦN (0x00, 0x02..0x08 CÓ RETRY & ACK) ---
            var cmdRow1 = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 4,
                Margin = new Padding(0, 0, 0, 6)
            };
            for (int i = 0; i < 4; i++) cmdRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            cmdRow1.Controls.Add(MakeGimbalCmdButton("■ STOP (0x00)", DangerRedSoft, DangerRed, () => _gimbalController?.StopMotion(true)), 0, 0);
            cmdRow1.Controls.Add(MakeGimbalCmdButton("◎ Recenter (0x02)", TechBlueSoft, TechBlue, TriggerRecenterGimbal), 1, 0);
            cmdRow1.Controls.Add(MakeGimbalCmdButton("🌙 Sleep (0x03)", PillBgSoft, TextBody, () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdSleep)), 2, 0);
            cmdRow1.Controls.Add(MakeGimbalCmdButton("☀ Wake (0x04)", SuccessGreenSoft, Color.FromArgb(21, 128, 61), () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdWake)), 3, 0);
            root.Controls.Add(cmdRow1, 0, 8);

            var cmdRow2 = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 4,
                Margin = new Padding(0, 0, 0, 6)
            };
            for (int i = 0; i < 4; i++) cmdRow2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            cmdRow2.Controls.Add(MakeGimbalCmdButton("⚡ Toggle (0x05)", WarningAmberSoft, Color.FromArgb(180, 83, 9), () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdMotorToggle)), 0, 0);
            cmdRow2.Controls.Add(MakeGimbalCmdButton("🎯 Calib 0 (0x06)", Color.FromArgb(238, 242, 255), Color.FromArgb(67, 56, 202), () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdCalibrateZero)), 1, 0);
            cmdRow2.Controls.Add(MakeGimbalCmdButton("✕ Xóa mốc 0 (0x07)", Color.FromArgb(255, 241, 242), Color.FromArgb(190, 18, 60), () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdCalibrateClear)), 2, 0);
            cmdRow2.Controls.Add(MakeGimbalCmdButton("↻ Làm mới (0x08)", Color.FromArgb(240, 253, 244), Color.FromArgb(22, 101, 52), () => _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdTelemetryRefresh)), 3, 0);
            root.Controls.Add(cmdRow2, 0, 9);

            _gimbalBlePanel.Controls.Add(root);
        }

        private Label MakeBadgeLabel(string text, Color bg, Color fg)
        {
            return new Label
            {
                Text = text,
                BackColor = bg,
                ForeColor = fg,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill,
                Margin = new Padding(3),
                BorderStyle = BorderStyle.FixedSingle
            };
        }

        private Button MakeGimbalHoldButton(string text, float pan, float tilt, float roll, string syncBtnId)
        {
            var btn = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                Margin = new Padding(3),
                FlatStyle = FlatStyle.Flat,
                BackColor = TechBlueSoft,
                ForeColor = TechBlue,
                Font = new Font("Segoe UI", 8.4F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(147, 197, 253);
            btn.FlatAppearance.BorderSize = 1;

            bool isPressed = false;
            void ReleaseIfPressed()
            {
                if (!isPressed) return;
                isPressed = false;
                btn.BackColor = TechBlueSoft;
                btn.ForeColor = TechBlue;
                _gimbalController?.StopMotion(true);
                if (!string.IsNullOrEmpty(syncBtnId)) SendButtonSyncEvent(syncBtnId, "UP");
            }

            btn.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                if (_filmSession != null && !_filmSession.PermitsMotion())
                {
                    LabelAnnouncement.Text = "Chưa có quyền Operator (Lease v1): Chặn xoay Gimbal!";
                    _filmSession.LogEvent("CommandRejected", "Gimbal Hold blocked (no lease)");
                    return;
                }
                isPressed = true;
                btn.BackColor = TechBlue;
                btn.ForeColor = Color.White;
                _gimbalController?.SetVelocity(pan, tilt, roll);
                if (!string.IsNullOrEmpty(syncBtnId)) SendButtonSyncEvent(syncBtnId, "DOWN");
            };
            btn.MouseUp += (s, e) => ReleaseIfPressed();
            btn.MouseCaptureChanged += (s, e) =>
            {
                if (!btn.Capture) ReleaseIfPressed();
            };
            return btn;
        }

        private Button MakeGimbalCmdButton(string text, Color bg, Color fg, Action onClick)
        {
            var btn = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                Margin = new Padding(3),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = fg,
                Font = new Font("Segoe UI", 8.2F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            btn.FlatAppearance.BorderSize = 1;
            btn.Click += (s, e) => onClick?.Invoke();
            return btn;
        }

        private void RefreshUdpLivenessAndGimbalBleUi()
        {
            if (this.IsDisposed) return;
            UpdateModernStatusPill();
            RefreshGimbalBleUi();
        }

        private void RefreshGimbalBleUi()
        {
            if (this.IsDisposed) return;
            long now = NowTickMs();
            bool udpAlive = IsUdpLinkAlive(now);

            BleStatusFrame ble;
            GimbalTelemetryFrame gim;
            lock (_udpLinkStateLock)
            {
                ble = _latestBleStatus;
                gim = _latestGimbalTelemetry;
            }

            bool bleFresh = ble != null && (now - ble.ReceivedAtMs) <= UdpGimbalBleProtocol.BleStaleTimeoutMs;
            bool gimFresh = gim != null && (now - gim.ReceivedAtMs) <= UdpGimbalBleProtocol.GimbalStaleTimeoutMs;

            // 1. Header & Panel UDP status (Xanh/Đỏ theo timeout 1.8s từ 86B hoặc 0x22)
            if (_lblPanelUdpStatus != null)
            {
                _lblPanelUdpStatus.Text = udpAlive ? "● UDP 5001: Online" : "● UDP 5001: Mất tín hiệu (>1.8s)";
                _lblPanelUdpStatus.BackColor = udpAlive ? SuccessGreenSoft : DangerRedSoft;
                _lblPanelUdpStatus.ForeColor = udpAlive ? Color.FromArgb(21, 128, 61) : DangerRed;
            }

            // 2. Pi Bluetooth status (hci0_up & scanning, hoặc đã cũ/chưa xác định)
            string btText;
            Color btBg, btFg;
            if (ble == null)
            {
                btText = "BT Pi: Chưa xác định";
                btBg = PillBgSoft; btFg = TextMuted;
            }
            else if (!bleFresh)
            {
                btText = "BT Pi: Dữ liệu cũ";
                btBg = WarningAmberSoft; btFg = Color.FromArgb(180, 83, 9);
            }
            else if (!ble.Hci0Up)
            {
                btText = "BT Pi: hci0 TẮT";
                btBg = DangerRedSoft; btFg = DangerRed;
            }
            else if (ble.Scanning)
            {
                btText = "BT Pi: ON • Đang quét";
                btBg = TechBlueSoft; btFg = TechBlue;
            }
            else
            {
                btText = "BT Pi: ON • Sẵn sàng";
                btBg = SuccessGreenSoft; btFg = Color.FromArgb(21, 128, 61);
            }

            if (_lblPanelPiBtStatus != null)
            {
                _lblPanelPiBtStatus.Text = btText;
                _lblPanelPiBtStatus.BackColor = btBg;
                _lblPanelPiBtStatus.ForeColor = btFg;
            }
            if (_piBtPillBadge != null)
            {
                _piBtPillBadge.StatusText = "• " + btText;
                _piBtPillBadge.PillBackColor = btBg;
                _piBtPillBadge.PillTextColor = btFg;
                _piBtPillBadge.Invalidate();
            }

            // 3. E-Stop đỏ theo 0x22 ADAPTER_FLAGS bit 2
            bool eStop = ble != null && bleFresh && ble.EmergencyStop;
            if (_lblPanelEStopStatus != null)
            {
                _lblPanelEStopStatus.Text = eStop ? "⚠ E-STOP KÍCH HOẠT!" : (bleFresh ? "E-STOP: Bình thường" : "E-STOP: Chưa rõ");
                _lblPanelEStopStatus.BackColor = eStop ? DangerRed : (bleFresh ? PillBgSoft : WarningAmberSoft);
                _lblPanelEStopStatus.ForeColor = eStop ? Color.White : (bleFresh ? TextBody : Color.FromArgb(180, 83, 9));
            }
            if (_eStopPillBadge != null)
            {
                _eStopPillBadge.Visible = eStop;
                if (eStop)
                {
                    _eStopPillBadge.StatusText = "⚠ E-STOP ACTIVE";
                    _eStopPillBadge.PillBackColor = DangerRed;
                    _eStopPillBadge.PillTextColor = Color.White;
                    _eStopPillBadge.Invalidate();
                }
            }

            // 4. Danh sách thiết bị BLE động theo DEVICE_COUNT
            RenderWinFormsBleList(ble, bleFresh);

            // 5. Telemetry Gimbal 0x21 (hiện "--" khi telemetryValid=0, quá hạn, hoặc mất kết nối)
            BleDeviceInfo dji = (ble != null && bleFresh) ? ble.FindDevice(UdpGimbalBleProtocol.BleDevDjiRs3Mini) : null;
            bool djiConnected = dji != null && dji.State == UdpGimbalBleProtocol.BleStateConnected;
            bool anglesOk = gim != null && gimFresh && gim.TelemetryValid && (dji == null || djiConnected);

            string pStr = anglesOk ? string.Format(CultureInfo.InvariantCulture, "{0:+0.0;-0.0;0.0}°", gim.PanDeg) : "--";
            string tStr = anglesOk ? string.Format(CultureInfo.InvariantCulture, "{0:+0.0;-0.0;0.0}°", gim.TiltDeg) : "--";
            string rStr = anglesOk ? string.Format(CultureInfo.InvariantCulture, "{0:+0.0;-0.0;0.0}°", gim.RollDeg) : "--";

            string batStr = (gim != null && gimFresh && gim.BatteryPct != 255)
                ? $"{gim.BatteryPct}%"
                : ((dji != null && dji.BatteryPct != 255) ? $"{dji.BatteryPct}%" : "--");
            string awakeStr = (gim != null && gimFresh) ? (gim.MotorAwake ? "AWAKE" : "ASLEEP") : "--";
            string moveStr = (gim != null && gimFresh) ? (gim.Moving ? "Đang xoay" : "Đứng yên") : "--";
            string calStr = (gim != null && gimFresh) ? (gim.RefZeroSet ? "Calibrated" : "Chưa calib") : "--";

            if (_lblGimbalAngles != null)
                _lblGimbalAngles.Text = $"Pan: {pStr}   |   Tilt: {tStr}   |   Roll: {rStr}";
            if (_lblGimbalMeta != null)
                _lblGimbalMeta.Text = $"Pin: {batStr}   |   {awakeStr}   |   {moveStr}   |   {calStr}";
            if (_lblGimbalAck != null)
            {
                _lblGimbalAck.Text = _lastGimbalAckText;
                _lblGimbalAck.ForeColor = _lastGimbalAckOk ? Color.FromArgb(21, 128, 61) : DangerRed;
            }
        }

        private string _lastBleRenderSignature = null;

        private void RenderWinFormsBleList(BleStatusFrame ble, bool bleFresh)
        {
            if (_bleDevicesFlow == null || _lblBleStaleHint == null) return;

            string sig;
            if (ble == null)
            {
                sig = "NULL";
                _lblBleStaleHint.Text = "Chưa nhận frame 0x22 từ Pi (trạng thái BLE chưa xác định).";
                _lblBleStaleHint.ForeColor = TextMuted;
            }
            else
            {
                if (!bleFresh)
                {
                    _lblBleStaleHint.Text = "⚠ Dữ liệu BLE đã cũ (>3.5s) — đang chờ gói 0x22 mới từ Pi.";
                    _lblBleStaleHint.ForeColor = Color.FromArgb(180, 83, 9);
                }
                else
                {
                    _lblBleStaleHint.Text = $"Số thiết bị BLE đang báo: {ble.Devices.Count} (SEQ #{ble.Seq})";
                    _lblBleStaleHint.ForeColor = TextBody;
                }

                var sb = new System.Text.StringBuilder();
                sb.Append(bleFresh ? "1|" : "0|").Append(ble.Devices.Count);
                for (int i = 0; i < ble.Devices.Count; i++)
                {
                    var d = ble.Devices[i];
                    sb.Append(';').Append(d.DevId).Append(',').Append(d.State).Append(',').Append(d.DevFlags)
                      .Append(',').Append(d.RssiDbm).Append(',').Append(d.BatteryPct).Append(',').Append(d.ErrCode);
                }
                sig = sb.ToString();
            }

            if (sig == _lastBleRenderSignature) return;
            _lastBleRenderSignature = sig;

            _bleDevicesFlow.SuspendLayout();
            _bleDevicesFlow.Controls.Clear();

            if (ble != null && ble.Devices.Count > 0)
            {
                int rowW = Math.Max(420, _bleDevicesFlow.ClientSize.Width - 18);
                foreach (var dev in ble.Devices)
                {
                    var row = new Panel
                    {
                        Width = rowW,
                        Height = 32,
                        BackColor = bleFresh ? Color.White : Color.FromArgb(254, 252, 232),
                        BorderStyle = BorderStyle.FixedSingle,
                        Margin = new Padding(0, 0, 0, 4)
                    };

                    string flagsTag = "";
                    if (dev.Ready || dev.Active)
                    {
                        flagsTag = " [" + (dev.Ready ? "ready" : "") + (dev.Ready && dev.Active ? "/" : "") + (dev.Active ? "active" : "") + "]";
                    }

                    var lblName = new Label
                    {
                        Text = dev.DisplayName + flagsTag,
                        Font = new Font("Segoe UI", 8.8F, FontStyle.Bold),
                        ForeColor = TextHeading,
                        AutoSize = true,
                        Location = new Point(8, 7)
                    };

                    var lblMetrics = new Label
                    {
                        Text = $"RSSI: {dev.RssiLabel}   |   Pin: {dev.BatteryLabel}",
                        Font = new Font("Consolas", 8.5F, FontStyle.Regular),
                        ForeColor = TextBody,
                        AutoSize = true,
                        Location = new Point(Math.Max(185, rowW - 265), 8)
                    };

                    Color stBg, stFg;
                    switch (dev.State)
                    {
                        case UdpGimbalBleProtocol.BleStateConnected:
                            stBg = SuccessGreenSoft; stFg = Color.FromArgb(21, 128, 61);
                            break;
                        case UdpGimbalBleProtocol.BleStateConnecting:
                            stBg = WarningAmberSoft; stFg = Color.FromArgb(180, 83, 9);
                            break;
                        case UdpGimbalBleProtocol.BleStateError:
                            stBg = DangerRedSoft; stFg = DangerRed;
                            break;
                        default:
                            stBg = PillBgSoft; stFg = TextMuted;
                            break;
                    }

                    var lblState = new Label
                    {
                        Text = dev.StateLabel,
                        BackColor = stBg,
                        ForeColor = stFg,
                        Font = new Font("Segoe UI", 8.0F, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleCenter,
                        Size = new Size(94, 22),
                        Location = new Point(rowW - 102, 4),
                        BorderStyle = BorderStyle.FixedSingle
                    };

                    row.Controls.Add(lblName);
                    row.Controls.Add(lblMetrics);
                    row.Controls.Add(lblState);
                    _bleDevicesFlow.Controls.Add(row);
                }
            }
            else if (ble != null)
            {
                _bleDevicesFlow.Controls.Add(new Label
                {
                    Text = "DEVICE_COUNT = 0 (Không có thiết bị BLE nào trong frame 0x22)",
                    Font = new Font("Segoe UI", 8.4F, FontStyle.Regular),
                    ForeColor = TextMuted,
                    AutoSize = true,
                    Padding = new Padding(4)
                });
            }

            _bleDevicesFlow.ResumeLayout();
        }
    }
}
