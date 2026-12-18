using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MonitoringAndControllingRobotsApp
{
    public partial class AppForm
    {
        // =========================================================================
        // DESIGN SYSTEM & TOKENS (LEADER / UX/UI - IMPECCABLE & UI-UX-PRO-MAX)
        // =========================================================================

        public enum FunctionalMode
        {
            Monitoring = 0,  // Giám sát: Tập trung đồ thị & Telemetry
            Controlling = 1, // Điều khiển: Buồng lái Mecanum Cockpit, D-Pad, Speed Slider, E-Stop
            Overview = 2     // Tổng quan: Bố cục kép Split-View cân đối
        }

        // Palette công nghệ cao (Tech Robotics Palette)
        private static readonly Color BgCanvasIce = Color.FromArgb(235, 242, 252);     // #EBF2FC
        private static readonly Color CardSurface = Color.FromArgb(255, 255, 255);     // #FFFFFF
        private static readonly Color CardBorderColor = Color.FromArgb(212, 227, 247); // #D4E3F7
        private static readonly Color CardShadow = Color.FromArgb(24, 15, 23, 42);      // rgba(15,23,42,0.09)

        private static readonly Color TechBlue = Color.FromArgb(29, 92, 229);          // #1D5CE5 Primary
        private static readonly Color TechBlueHover = Color.FromArgb(23, 76, 196);     // #174CC4 Hover
        private static readonly Color TechBlueActive = Color.FromArgb(15, 60, 168);    // #0F3CA8 Pressed
        private static readonly Color TechBlueSoft = Color.FromArgb(238, 244, 254);    // #EEF4FE Tint
        private static readonly Color PrimaryBlue = TechBlue;
        private static readonly Color PrimaryBlueHover = TechBlueHover;

        private static readonly Color DangerRed = Color.FromArgb(220, 38, 38);         // #DC2626 Emergency
        private static readonly Color DangerRedHover = Color.FromArgb(185, 28, 28);    // #B91C1C
        private static readonly Color DangerRedSoft = Color.FromArgb(254, 226, 226);   // #FEE2E2

        private static readonly Color SuccessGreen = Color.FromArgb(16, 185, 129);     // #10B981
        private static readonly Color SuccessGreenSoft = Color.FromArgb(220, 252, 231);// #DCFCE7

        private static readonly Color WarningAmber = Color.FromArgb(245, 158, 11);     // #F59E0B
        private static readonly Color WarningAmberSoft = Color.FromArgb(254, 243, 199);// #FEF3C7

        private static readonly Color TextHeading = Color.FromArgb(15, 23, 42);        // #0F172A
        private static readonly Color TextBody = Color.FromArgb(51, 65, 85);           // #334155
        private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);       // #64748B
        private static readonly Color PillBgSoft = Color.FromArgb(241, 245, 249);      // #F1F5F9
        private static readonly Color PillBorderColor = Color.FromArgb(203, 213, 225); // #CBD5E1

        // =========================================================================
        // STATE & VARIABLES
        // =========================================================================

        private FunctionalMode _currentMode = FunctionalMode.Overview;
        private FunctionalMode _targetMode = FunctionalMode.Overview;
        private bool _isReducedMotion = false;
        private bool _isMockSimulationActive = false;

        // Button Roles & Visual States
        private enum ModernBtnRole
        {
            PrimaryBlue,
            DangerRed,
            OutlineWhite,
            TabActive,
            TabInactive,
            ModeNavActive,
            ModeNavInactive,
            DpadUp,
            DpadDown,
            DpadLeft,
            DpadRight,
            DpadTurnLeft,
            DpadTurnRight,
            GimbalLeft,
            GimbalUp,
            GimbalDown,
            GimbalRight,
            GimbalCenter
        }

        private readonly Dictionary<Button, ModernBtnRole> _btnRoles = new Dictionary<Button, ModernBtnRole>();
        private readonly HashSet<Button> _hoveredButtons = new HashSet<Button>();
        private readonly HashSet<Button> _heldButtons = new HashSet<Button>();

        // Layout Containers (Cards)
        private ModernCardPanel _topHeaderCard;
        private ModernCardPanel _leftGraphCard;
        private ModernCardPanel _monitorCard;
        private ModernCardPanel _manualCard;
        private ModernCardPanel _autoCard;

        // Mode Navigation Buttons (Top Header)
        private Button _btnModeMonitoring;
        private Button _btnModeControlling;
        private Button _btnModeOverview;

        // Badges
        private ModernStatusPill _statusPillBadge;
        private ModernStatusPill _gamepadPillBadge;
        private ModernStatusPill _mockSimBadge;
        private ModernStatusPill _motionBadge;

        // Header Labels & Input Containers
        private Label _lblAppTitle;
        private Label _lblAppSubtitle;
        private Label _lblUdpTitle;
        private Label _lblIpCaption;
        private ModernPillInputContainer _ipInputPill;
        private Label _lblPortCaption;
        private ModernPillInputContainer _portInputPill;

        // Left Graph Card Tab Buttons
        private Button _tabBtnMain;
        private Button _tabBtnPos;
        private Button _tabBtnVelRobot;
        private Button _tabBtnVelMotors;
        private Panel _plotHostPanel;
        private int _activeTabIndex = 0;

        // Manual Cockpit Controls
        private Label _lblW1Caption, _lblW2Caption, _lblW3Caption, _lblW4Caption;
        private ModernPillInputContainer _w1InputPill, _w2InputPill, _w3InputPill, _w4InputPill;
        private ModernSpeedSlider _speedSlider;
        private Label _lblGimbalTitle;

        // Auto / Camera Controls
        private ModernPillInputContainer _camModePill;
        private ModernPillInputContainer _camIpPill;
        private Button _btnAutoToggle;
        private Button _btnAutoHold;
        private Button _btnAutoRecenterGimbal;
        private Label _lblAutoStatus;
        private bool _isAutoModeActive = false;
        private Label _lblVxCaption, _lblVyCaption, _lblWCaption, _lblXCaption, _lblYCaption, _lblThetaCaption;
        private ModernPillInputContainer _vxInputPill, _vyInputPill, _wInputPill, _xInputPill, _yInputPill, _thetaInputPill;

        // Telemetry Boxes
        private readonly List<ModernTelemetryBox> _telemetryBoxes = new List<ModernTelemetryBox>();

        // Animation & Transition Engine (Motion Specialist)
        private System.Windows.Forms.Timer _transitionTimer;
        private DateTime _transitionStartTime;
        private int _transitionDurationMs = 220; // 220ms (nằm trong dải 180-280ms)
        private bool _isTransitioning = false;
        private float _transitionProgress = 1.0f; // 0.0 -> 1.0

        // Pulse Animation Timer (cho Status Pill)
        private System.Windows.Forms.Timer _pulseTimer;
        private float _pulseAlphaPhase = 0f;

        // Mock Simulation Timer (QA Engineer)
        private System.Windows.Forms.Timer _mockTimer;
        private double _mockTimeSec = 0.0;

        private bool _modernThemeInitialized = false;

        // =========================================================================
        // INITIALIZATION
        // =========================================================================

        private void ApplyModernDashboardTheme()
        {
            this.Font = new Font("Segoe UI", 9.0F, FontStyle.Regular);
            this.BackColor = BgCanvasIce;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            // Ẩn các GroupBox và TabControl cũ
            MonitorGroupBox.Visible = false;
            TCPGroupBox.Visible = false;
            groupBox1.Visible = false;
            groupBox2.Visible = false;
            groupBox3.Visible = false;
            AutoGroupBox.Visible = false;
            ControlGroupBox.Visible = false;
            tabControl1.Visible = false;

            // Xây dựng các card hiện đại
            BuildTopHeaderCard();
            BuildLeftGraphCard();
            BuildMonitorCard();
            BuildManualCard();
            BuildAutoCard();

            // Khởi tạo Animation & Transition Timer (60 FPS = ~16ms)
            _transitionTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _transitionTimer.Tick += TransitionTimer_Tick;

            // Pulse Timer cho Status Indicator (1.2s period)
            _pulseTimer = new System.Windows.Forms.Timer { Interval = 40 };
            _pulseTimer.Tick += (s, e) =>
            {
                _pulseAlphaPhase += 0.08f;
                if (_pulseAlphaPhase > 6.28318f) _pulseAlphaPhase -= 6.28318f;
                if (isConnected || _isMockSimulationActive)
                {
                    _statusPillBadge?.Invalidate();
                }
            };
            _pulseTimer.Start();

            // Khởi tạo Mock Simulation Timer (20Hz = 50ms)
            _mockTimer = new System.Windows.Forms.Timer { Interval = 50 };
            _mockTimer.Tick += MockSimulationTimer_Tick;

            // Style lại đồ thị ScottPlot theo chuẩn Minimalist White
            StyleScottPlotCharts();

            // Đồng bộ trạng thái Text Thông báo
            LabelAnnouncement.TextChanged += (s, e) => UpdateModernStatusPill();
            LabelAnnouncement.ForeColorChanged += (s, e) => UpdateModernStatusPill();
            UpdateModernStatusPill();

            _modernThemeInitialized = true;
            this.Resize += (s, e) =>
            {
                if (!_isTransitioning)
                    PerformModernLayout();
            };

            this.Load += (s, e) =>
            {
                this.ActiveControl = null;
                IPComboBox.SelectionLength = 0;
                PerformModernLayout();

                // Hỗ trợ chụp màn hình tự động nếu có cờ --dump-ui
                if (Array.Exists(Environment.GetCommandLineArgs(), a => a == "--dump-ui"))
                {
                    try { System.IO.File.AppendAllText(@"C:\Users\ACER\.gemini\antigravity\brain\ad4fef25-4ef4-4624-8c6d-7c08581f374a\scratch\debug.log", "Load fired, dump-ui found\n"); } catch {}
                    var t = new System.Windows.Forms.Timer { Interval = 700 };
                    t.Tick += (ts, te) =>
                    {
                        t.Stop();
                        try
                        {
                            string artifactDir = @"C:\Users\ACER\.gemini\antigravity\brain\ad4fef25-4ef4-4624-8c6d-7c08581f374a";

                            // 1. Overview Mode (1600x900)
                            SwitchFunctionalMode(FunctionalMode.Overview, true);
                            this.Size = new Size(1600, 900);
                            this.ActiveControl = null;
                            IPComboBox.SelectionLength = 0;
                            PerformModernLayout();
                            this.Refresh();
                            using (var bmp = new Bitmap(this.Width, this.Height))
                            {
                                this.DrawToBitmap(bmp, new Rectangle(0, 0, this.Width, this.Height));
                                bmp.Save(System.IO.Path.Combine(artifactDir, "pc_ui_preview.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }

                            // 2. Monitoring Mode (1600x900)
                            SwitchFunctionalMode(FunctionalMode.Monitoring, true);
                            PerformModernLayout();
                            this.Refresh();
                            using (var bmp = new Bitmap(this.Width, this.Height))
                            {
                                this.DrawToBitmap(bmp, new Rectangle(0, 0, this.Width, this.Height));
                                bmp.Save(System.IO.Path.Combine(artifactDir, "pc_ui_monitoring.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }

                            // 3. Controlling Mode (1600x900)
                            SwitchFunctionalMode(FunctionalMode.Controlling, true);
                            PerformModernLayout();
                            this.Refresh();
                            using (var bmp = new Bitmap(this.Width, this.Height))
                            {
                                this.DrawToBitmap(bmp, new Rectangle(0, 0, this.Width, this.Height));
                                bmp.Save(System.IO.Path.Combine(artifactDir, "pc_ui_controlling.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }

                            // 4. Compact 1366x768 Mode Verification
                            SwitchFunctionalMode(FunctionalMode.Overview, true);
                            this.Size = new Size(1366, 768);
                            PerformModernLayout();
                            this.Refresh();
                            using (var bmp = new Bitmap(this.Width, this.Height))
                            {
                                this.DrawToBitmap(bmp, new Rectangle(0, 0, this.Width, this.Height));
                                bmp.Save(System.IO.Path.Combine(artifactDir, "pc_ui_overview_1366x768.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }

                            SwitchFunctionalMode(FunctionalMode.Controlling, true);
                            PerformModernLayout();
                            this.Refresh();
                            using (var bmp = new Bitmap(this.Width, this.Height))
                            {
                                this.DrawToBitmap(bmp, new Rectangle(0, 0, this.Width, this.Height));
                                bmp.Save(System.IO.Path.Combine(artifactDir, "pc_ui_controlling_1366x768.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                        catch (Exception ex)
                        {
                            try { System.IO.File.AppendAllText(@"C:\Users\ACER\.gemini\antigravity\brain\ad4fef25-4ef4-4624-8c6d-7c08581f374a\scratch\debug.log", "Error: " + ex.ToString() + "\n"); } catch {}
                        }
                        Environment.Exit(0);
                    };
                    t.Start();
                }
            };
        }

        // =========================================================================
        // 1. TOP HEADER CARD & MODE SWITCHER
        // =========================================================================

        private void BuildTopHeaderCard()
        {
            _topHeaderCard = new ModernCardPanel
            {
                CornerRadius = 16,
                HeaderTitle = null
            };
            this.Controls.Add(_topHeaderCard);

            // Title & Subtitle
            _lblAppTitle = new Label
            {
                Text = "MONITORING & CONTROLLING",
                Font = new Font("Segoe UI", 10.0F, FontStyle.Bold),
                ForeColor = TextHeading,
                AutoSize = true
            };
            _lblAppSubtitle = new Label
            {
                Text = "4 Mecanum Wheels Robot • ROS 2 Cockpit",
                Font = new Font("Segoe UI", 7.8F, FontStyle.Regular),
                ForeColor = TextMuted,
                AutoSize = true
            };
            _topHeaderCard.Controls.Add(_lblAppTitle);
            _topHeaderCard.Controls.Add(_lblAppSubtitle);

            // Mode Navigation Segmented Buttons (Giám sát / Điều khiển / Tổng quan)
            _btnModeMonitoring = CreateModeNavButton("Giám sát (F1)", FunctionalMode.Monitoring);
            _btnModeControlling = CreateModeNavButton("Điều khiển (F2)", FunctionalMode.Controlling);
            _btnModeOverview = CreateModeNavButton("Tổng quan (F3)", FunctionalMode.Overview);
            _topHeaderCard.Controls.Add(_btnModeMonitoring);
            _topHeaderCard.Controls.Add(_btnModeControlling);
            _topHeaderCard.Controls.Add(_btnModeOverview);

            // UDP Title & Connection Pills
            _lblUdpTitle = new Label
            {
                Text = "UDP SERVER",
                Font = new Font("Segoe UI", 8.2F, FontStyle.Bold),
                ForeColor = PrimaryBlue,
                AutoSize = true
            };
            _lblIpCaption = new Label
            {
                Text = "IP",
                Font = new Font("Segoe UI", 8.0F, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true
            };
            _ipInputPill = new ModernPillInputContainer { CornerRadius = 14 };
            IPComboBox.Parent = _ipInputPill;
            IPComboBox.FlatStyle = FlatStyle.Flat;
            IPComboBox.BackColor = PillBgSoft;
            IPComboBox.ForeColor = TextHeading;
            IPComboBox.Font = new Font("Consolas", 8.8F, FontStyle.Bold);
            _ipInputPill.Controls.Add(IPComboBox);

            _lblPortCaption = new Label
            {
                Text = "Port",
                Font = new Font("Segoe UI", 8.0F, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true
            };
            _portInputPill = WrapTextBoxInPill(PortTextBox, _topHeaderCard, 14);

            _topHeaderCard.Controls.Add(_lblUdpTitle);
            _topHeaderCard.Controls.Add(_lblIpCaption);
            _topHeaderCard.Controls.Add(_ipInputPill);
            _topHeaderCard.Controls.Add(_lblPortCaption);
            _topHeaderCard.Controls.Add(_portInputPill);

            // Action Buttons
            ScanIPButton.Parent = _topHeaderCard;
            ScanIPButton.Text = "Scan IP";
            RegisterModernButton(ScanIPButton, ModernBtnRole.OutlineWhite);

            ConnectButton.Parent = _topHeaderCard;
            ConnectButton.Text = "Connect";
            RegisterModernButton(ConnectButton, ModernBtnRole.PrimaryBlue);

            DisconnectButton.Parent = _topHeaderCard;
            DisconnectButton.Text = "Disconnect";
            RegisterModernButton(DisconnectButton, ModernBtnRole.OutlineWhite);

            // Status Badge Pill (UDP 5001 Green/Red theo timeout 1.8s)
            _statusPillBadge = new ModernStatusPill
            {
                StatusText = "• UDP: Mất tín hiệu",
                PillBackColor = DangerRedSoft,
                PillTextColor = DangerRed
            };
            _topHeaderCard.Controls.Add(_statusPillBadge);

            // Pi Bluetooth Status Pill (0x22: hci0_up & scanning) — nhấn để mở tab Gimbal & BLE
            _piBtPillBadge = new ModernStatusPill
            {
                StatusText = "• BT Pi: Chưa rõ",
                PillBackColor = PillBgSoft,
                PillTextColor = TextMuted,
                Cursor = Cursors.Hand
            };
            _piBtPillBadge.Click += (s, e) => SwitchModernTab(4);
            _topHeaderCard.Controls.Add(_piBtPillBadge);

            // Cảnh báo đỏ E-STOP (0x22 ADAPTER_FLAGS bit2)
            _eStopPillBadge = new ModernStatusPill
            {
                StatusText = "⚠ E-STOP ACTIVE",
                PillBackColor = DangerRed,
                PillTextColor = Color.White,
                Visible = false
            };
            _topHeaderCard.Controls.Add(_eStopPillBadge);

            // Gamepad Badge Pill
            _gamepadPillBadge = new ModernStatusPill
            {
                StatusText = "• No Gamepad",
                PillBackColor = PillBgSoft,
                PillTextColor = TextMuted
            };
            _topHeaderCard.Controls.Add(_gamepadPillBadge);

            // Mock Sim Badge Pill (QA Engineer)
            _mockSimBadge = new ModernStatusPill
            {
                StatusText = "• Mock (M)",
                PillBackColor = PillBgSoft,
                PillTextColor = TextMuted,
                Cursor = Cursors.Hand
            };
            _mockSimBadge.Click += (s, e) => ToggleMockSimulation();
            _topHeaderCard.Controls.Add(_mockSimBadge);

            // Reduced Motion Badge Pill (Motion Specialist)
            _motionBadge = new ModernStatusPill
            {
                StatusText = "• Motion (R)",
                PillBackColor = PillBgSoft,
                PillTextColor = TechBlue,
                Cursor = Cursors.Hand
            };
            _motionBadge.Click += (s, e) => ToggleReducedMotion();
            _topHeaderCard.Controls.Add(_motionBadge);

            // Set initial mode button visual states
            UpdateModeNavButtonsVisual();
        }

        private Button CreateModeNavButton(string title, FunctionalMode mode)
        {
            var btn = new Button
            {
                Text = title,
                Height = 32,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 8.8F, FontStyle.Bold)
            };
            btn.Click += (s, e) => SwitchFunctionalMode(mode);
            RegisterModernButton(btn, mode == _currentMode ? ModernBtnRole.ModeNavActive : ModernBtnRole.ModeNavInactive);
            return btn;
        }

        // =========================================================================
        // MODE SWITCHING & ANIMATION ENGINE (MOTION SPECIALIST)
        // =========================================================================

        public void SwitchFunctionalMode(FunctionalMode mode, bool instant = false)
        {
            if (_targetMode == mode && !_isTransitioning) return;
            if (_gimbalController != null && _gimbalController.IsVelocityActive)
            {
                _gimbalController.StopMotion(true);
            }

            _targetMode = mode;
            UpdateModeNavButtonsVisual();

            if (instant || _isReducedMotion)
            {
                _currentMode = mode;
                _isTransitioning = false;
                PerformModernLayout();
                this.Invalidate(true);
                return;
            }

            // Bắt đầu Animation Transition nhẹ nhàng (Fade & Slide vi mô 220ms)
            _transitionStartTime = DateTime.UtcNow;
            _isTransitioning = true;
            _transitionTimer.Start();
        }

        private void TransitionTimer_Tick(object sender, EventArgs e)
        {
            double elapsed = (DateTime.UtcNow - _transitionStartTime).TotalMilliseconds;
            float t = (float)Math.Min(1.0, elapsed / _transitionDurationMs);

            // Cubic Ease-Out: 1 - (1 - t)^3 cho cảm giác lướt êm ái
            _transitionProgress = 1.0f - (float)Math.Pow(1.0f - t, 3);

            PerformTransitionLayout(_transitionProgress);

            if (t >= 1.0f)
            {
                _transitionTimer.Stop();
                _isTransitioning = false;
                _currentMode = _targetMode;
                PerformModernLayout();
                this.Invalidate(true);
            }
        }

        private void UpdateModeNavButtonsVisual()
        {
            if (_btnModeMonitoring != null)
                _btnRoles[_btnModeMonitoring] = (_targetMode == FunctionalMode.Monitoring) ? ModernBtnRole.ModeNavActive : ModernBtnRole.ModeNavInactive;
            if (_btnModeControlling != null)
                _btnRoles[_btnModeControlling] = (_targetMode == FunctionalMode.Controlling) ? ModernBtnRole.ModeNavActive : ModernBtnRole.ModeNavInactive;
            if (_btnModeOverview != null)
                _btnRoles[_btnModeOverview] = (_targetMode == FunctionalMode.Overview) ? ModernBtnRole.ModeNavActive : ModernBtnRole.ModeNavInactive;

            _btnModeMonitoring?.Invalidate();
            _btnModeControlling?.Invalidate();
            _btnModeOverview?.Invalidate();
        }

        public void ToggleReducedMotion()
        {
            _isReducedMotion = !_isReducedMotion;
            if (_motionBadge != null)
            {
                _motionBadge.StatusText = _isReducedMotion ? "• Static (R)" : "• Motion (R)";
                _motionBadge.PillBackColor = _isReducedMotion ? WarningAmberSoft : PillBgSoft;
                _motionBadge.PillTextColor = _isReducedMotion ? WarningAmber : TechBlue;
                _motionBadge.Invalidate();
            }
        }

        public void ToggleMockSimulation()
        {
            _isMockSimulationActive = !_isMockSimulationActive;
            if (_isMockSimulationActive)
            {
                _mockTimeSec = 0.0;
                _mockTimer.Start();
                if (_mockSimBadge != null)
                {
                    _mockSimBadge.StatusText = "• Mocking ON";
                    _mockSimBadge.PillBackColor = SuccessGreenSoft;
                    _mockSimBadge.PillTextColor = SuccessGreen;
                    _mockSimBadge.Invalidate();
                }
                UpdateModernStatusPill();
            }
            else
            {
                _mockTimer.Stop();
                if (_mockSimBadge != null)
                {
                    _mockSimBadge.StatusText = "• Mock (M)";
                    _mockSimBadge.PillBackColor = PillBgSoft;
                    _mockSimBadge.PillTextColor = TextMuted;
                    _mockSimBadge.Invalidate();
                }
                UpdateModernStatusPill();
            }
        }

        // =========================================================================
        // KEYBOARD ACCESSIBILITY & E-STOP GUARANTEE (FRONTEND & QA)
        // =========================================================================

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // SPACEBAR: DỪNG KHẨN CẤP TỨC THÌ (E-STOP) - Ưu tiên tối cao không bao giờ bị delay
            if (keyData == Keys.Space)
            {
                EmergencyStopButton_Click(this, EventArgs.Empty);
                FlashButtonClicked(EmergencyStopButton, DangerRed);
                return true;
            }

            // Chuyển Mode nhanh qua phím chức năng
            if (keyData == Keys.F1 || keyData == (Keys.Control | Keys.D1))
            {
                SwitchFunctionalMode(FunctionalMode.Monitoring);
                return true;
            }
            if (keyData == Keys.F2 || keyData == (Keys.Control | Keys.D2))
            {
                SwitchFunctionalMode(FunctionalMode.Controlling);
                return true;
            }
            if (keyData == Keys.F3 || keyData == (Keys.Control | Keys.D3))
            {
                SwitchFunctionalMode(FunctionalMode.Overview);
                return true;
            }

            // Toggle Tiện ích QA & Accessibility (chỉ khi không đang gõ text trong TextBox)
            bool isTyping = (this.ActiveControl is TextBox) || (this.ActiveControl is ComboBox);
            if (!isTyping)
            {
                if (keyData == Keys.M)
                {
                    ToggleMockSimulation();
                    return true;
                }
                if (keyData == Keys.R)
                {
                    ToggleReducedMotion();
                    return true;
                }

                // Điều khiển di chuyển robot qua bàn phím (WASD hoặc Phím mũi tên)
                if (keyData == Keys.W || keyData == Keys.Up)
                {
                    UpButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }
                if (keyData == Keys.S || keyData == Keys.Down)
                {
                    DownButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }
                if (keyData == Keys.A || keyData == Keys.Left)
                {
                    LeftButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }
                if (keyData == Keys.D || keyData == Keys.Right)
                {
                    RightButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }
                if (keyData == Keys.Q)
                {
                    TurnLeftButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }
                if (keyData == Keys.E)
                {
                    TurnRightButton_MouseDown(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                    return true;
                }

                // Phím tăng giảm tốc độ (+ / -)
                if (keyData == Keys.Oemplus || keyData == Keys.Add)
                {
                    if (_speedSlider != null) _speedSlider.Value = Math.Min(25.0f, _speedSlider.Value + 1.0f);
                    return true;
                }
                if (keyData == Keys.OemMinus || keyData == Keys.Subtract)
                {
                    if (_speedSlider != null) _speedSlider.Value = Math.Max(5.0f, _speedSlider.Value - 1.0f);
                    return true;
                }
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            bool isTyping = (this.ActiveControl is TextBox) || (this.ActiveControl is ComboBox);
            if (!isTyping)
            {
                if (e.KeyCode == Keys.W || e.KeyCode == Keys.Up)
                    UpButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                else if (e.KeyCode == Keys.S || e.KeyCode == Keys.Down)
                    DownButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                else if (e.KeyCode == Keys.A || e.KeyCode == Keys.Left)
                    LeftButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                else if (e.KeyCode == Keys.D || e.KeyCode == Keys.Right)
                    RightButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                else if (e.KeyCode == Keys.Q)
                    TurnLeftButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
                else if (e.KeyCode == Keys.E)
                    TurnRightButton_MouseUp(this, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
            }
        }

        // =========================================================================
        // MOCK SIMULATION GENERATOR (QA ENGINEER)
        // =========================================================================

        private void MockSimulationTimer_Tick(object sender, EventArgs e)
        {
            if (!_isMockSimulationActive) return;

            _mockTimeSec += 0.05; // 50ms tick

            // Tạo quỹ đạo Lissajous hình số 8 chân thực
            double t = _mockTimeSec;
            double simX = 2.5 * Math.Sin(0.35 * t);
            double simY = 1.4 * Math.Sin(0.70 * t);
            double simTheta = 0.35 * Math.Cos(0.35 * t);

            double simVx = 2.5 * 0.35 * Math.Cos(0.35 * t);
            double simVy = 1.4 * 0.70 * Math.Cos(0.70 * t);
            double simW = -0.35 * 0.35 * Math.Sin(0.35 * t);

            // Động học nghịch 4 bánh Mecanum (R=0.04m, Lx+Ly=0.185m)
            double w1 = (simVx - simVy - 0.185 * simW) / 0.04;
            double w2 = (simVx + simVy + 0.185 * simW) / 0.04;
            double w3 = (simVx + simVy - 0.185 * simW) / 0.04;
            double w4 = (simVx - simVy + 0.185 * simW) / 0.04;

            var mockRow = new RobotDataRow
            {
                Time = t,
                X = (float)simX,
                Y = (float)simY,
                Theta = (float)simTheta,
                Xd = (float)(simX + 0.05 * Math.Cos(t)),
                Yd = (float)(simY + 0.05 * Math.Sin(t)),
                Thetad = (float)simTheta,
                Vx = (float)simVx,
                Vy = (float)simVy,
                W = (float)simW,
                Vxd = (float)simVx,
                Vyd = (float)simVy,
                Wd = (float)simW,
                W1 = (float)w1,
                W2 = (float)w2,
                W3 = (float)w3,
                W4 = (float)w4,
                W1d = (float)w1,
                W2d = (float)w2,
                W3d = (float)w3,
                W4d = (float)w4
            };

            // Enqueue vào dataQueue như gói tin UDP thực tế
            dataQueue.Enqueue(mockRow);

            // Cập nhật giá trị hiển thị trên các TextBox
            CurrentVxTextBox.Text = simVx.ToString("F2");
            CurrentVyTextBox.Text = simVy.ToString("F2");
            CurrentWTextBox.Text = simW.ToString("F2");
            CurrentXTextBox.Text = simX.ToString("F2");
            CurrentYTextBox.Text = simY.ToString("F2");
            CurrentThetaTextBox.Text = simTheta.ToString("F2");
            CurrentW1TextBox.Text = w1.ToString("F2");
            CurrentW2TextBox.Text = w2.ToString("F2");
            CurrentW3TextBox.Text = w3.ToString("F2");
            CurrentW4TextBox.Text = w4.ToString("F2");
        }

        // =========================================================================
        // 2. LEFT CARD: SCOTTPLOT CHARTS & SUB-TABS
        // =========================================================================

        private void BuildLeftGraphCard()
        {
            _leftGraphCard = new ModernCardPanel
            {
                CornerRadius = 18,
                HeaderTitle = null
            };
            this.Controls.Add(_leftGraphCard);

            _tabBtnMain = CreateTabPillButton("Main Monitor", 0);
            _tabBtnPos = CreateTabPillButton("Position Analysis", 1);
            _tabBtnVelRobot = CreateTabPillButton("Velocity Robot", 2);
            _tabBtnVelMotors = CreateTabPillButton("Velocity Motors", 3);
            _tabBtnGimbalBle = CreateTabPillButton("Gimbal & BLE (5001)", 4);
            _tabBtnGallery = CreateTabPillButton("Gallery", 5);
            _tabBtnDualVideo = CreateTabPillButton("Video & Mạng", 6);

            _leftGraphCard.Controls.Add(_tabBtnMain);
            _leftGraphCard.Controls.Add(_tabBtnPos);
            _leftGraphCard.Controls.Add(_tabBtnVelRobot);
            _leftGraphCard.Controls.Add(_tabBtnVelMotors);
            _leftGraphCard.Controls.Add(_tabBtnGimbalBle);
            _leftGraphCard.Controls.Add(_tabBtnGallery);
            _leftGraphCard.Controls.Add(_tabBtnDualVideo);

            _plotHostPanel = new Panel
            {
                BackColor = CardSurface,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
            _leftGraphCard.Controls.Add(_plotHostPanel);

            // Gắn các biểu đồ + Panel Gimbal & BLE + Gallery + Dual Video vào _plotHostPanel
            BuildGimbalBleTabPanel();
            _gimbalBlePanel.Parent = _plotHostPanel;
            _gimbalBlePanel.Dock = DockStyle.Fill;
            _gimbalBlePanel.Visible = false;

            _galleryControl = new RemoteMediaGalleryControl((t, d) => _filmSession?.LogEvent(t, d));
            _galleryControl.Parent = _plotHostPanel;
            _galleryControl.Dock = DockStyle.Fill;
            _galleryControl.Visible = false;

            _dualVideoControl = new DualVideoAndDiagnosticsControl(_filmSession);
            _dualVideoControl.Parent = _plotHostPanel;
            _dualVideoControl.Dock = DockStyle.Fill;
            _dualVideoControl.Visible = false;
            tableLayoutPanel1.Parent = _plotHostPanel;
            tableLayoutPanel1.Dock = DockStyle.Fill;
            tableLayoutPanel1.Visible = true;

            tableLayoutPanel6.Parent = _plotHostPanel;
            tableLayoutPanel6.Dock = DockStyle.Fill;
            tableLayoutPanel6.Visible = false;

            tableLayoutPanel4.Parent = _plotHostPanel;
            tableLayoutPanel4.Dock = DockStyle.Fill;
            tableLayoutPanel4.Visible = false;

            tableLayoutPanel3.Parent = _plotHostPanel;
            tableLayoutPanel3.Dock = DockStyle.Fill;
            tableLayoutPanel3.Visible = false;

            checkTrajectoryAutoScale.Parent = _leftGraphCard;
            checkTrajectoryAutoScale.Font = new Font("Segoe UI", 8.2F, FontStyle.Regular);
            checkTrajectoryAutoScale.ForeColor = TextBody;

            SwitchModernTab(0);
        }

        private Button CreateTabPillButton(string title, int tabIdx)
        {
            var btn = new Button
            {
                Text = title,
                Height = 30,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI", 8.2F, FontStyle.Bold)
            };
            RegisterModernButton(btn, tabIdx == 0 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive);
            btn.Click += (s, e) => SwitchModernTab(tabIdx);
            return btn;
        }

        private void SwitchModernTab(int idx)
        {
            if (_activeTabIndex == 4 && idx != 4 && _gimbalController != null && _gimbalController.IsVelocityActive)
            {
                _gimbalController.StopMotion(true);
            }

            _activeTabIndex = idx;
            if (idx < 4 && tabControl1.TabCount > idx)
                tabControl1.SelectedIndex = idx;

            _btnRoles[_tabBtnMain] = idx == 0 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            _btnRoles[_tabBtnPos] = idx == 1 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            _btnRoles[_tabBtnVelRobot] = idx == 2 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            _btnRoles[_tabBtnVelMotors] = idx == 3 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            if (_tabBtnGimbalBle != null)
                _btnRoles[_tabBtnGimbalBle] = idx == 4 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            if (_tabBtnGallery != null)
                _btnRoles[_tabBtnGallery] = idx == 5 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;
            if (_tabBtnDualVideo != null)
                _btnRoles[_tabBtnDualVideo] = idx == 6 ? ModernBtnRole.TabActive : ModernBtnRole.TabInactive;

            _tabBtnMain.Invalidate();
            _tabBtnPos.Invalidate();
            _tabBtnVelRobot.Invalidate();
            _tabBtnVelMotors.Invalidate();
            _tabBtnGimbalBle?.Invalidate();
            _tabBtnGallery?.Invalidate();
            _tabBtnDualVideo?.Invalidate();

            tableLayoutPanel1.Visible = (idx == 0);
            tableLayoutPanel6.Visible = (idx == 1);
            tableLayoutPanel4.Visible = (idx == 2);
            tableLayoutPanel3.Visible = (idx == 3);
            if (_gimbalBlePanel != null) _gimbalBlePanel.Visible = (idx == 4);
            if (_galleryControl != null) _galleryControl.Visible = (idx == 5);
            if (_dualVideoControl != null) _dualVideoControl.Visible = (idx == 6);
            if (checkTrajectoryAutoScale != null) checkTrajectoryAutoScale.Visible = (idx == 0);
            if (idx == 4) RefreshGimbalBleUi();
            if (idx >= 4) LayoutLeftGraphCard(_leftGraphCard.Width, _leftGraphCard.Height);
        }

        private void StyleScottPlotCharts()
        {
            try
            {
                ScottPlot.WinForms.FormsPlot[] plots = {
                    TrajectoryPlot,
                    PlotXTime, PlotYTime, PlotThetaTime,
                    PlotVxTime, PlotVyTime, PlotWTime,
                    PlotW1Time, PlotW2Time, PlotW3Time, PlotW4Time
                };

                foreach (var fp in plots)
                {
                    if (fp == null) continue;
                    fp.Plot.FigureBackground.Color = ScottPlot.Color.FromHex("#FFFFFF");
                    fp.Plot.DataBackground.Color = ScottPlot.Color.FromHex("#FFFFFF");
                    fp.Plot.Grid.MajorLineColor = ScottPlot.Color.FromHex("#E8EEF7");
                    fp.Plot.Axes.Color(ScottPlot.Color.FromHex("#475569"));
                    fp.Plot.Axes.FrameColor(ScottPlot.Color.FromHex("#CBD5E1"));
                    fp.Refresh();
                }
                TrajectoryPlot.Plot.Axes.SetLimits(-11, 11, -7, 7);
                TrajectoryPlot.Refresh();
            }
            catch { }
        }

        // =========================================================================
        // 3. MONITOR CARD: TELEMETRY & GRAPH CONTROLS
        // =========================================================================

        private void BuildMonitorCard()
        {
            _monitorCard = new ModernCardPanel
            {
                CornerRadius = 18,
                HeaderTitle = "GIÁM SÁT DỮ LIỆU ĐO XA (TELEMETRY)",
                HeaderSubtitle = "Real-time Kinematics"
            };
            this.Controls.Add(_monitorCard);

            _telemetryBoxes.Clear();
            _telemetryBoxes.Add(CreateTelemetryBox("V_x (m/s)", CurrentVxTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("V_y (m/s)", CurrentVyTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("ω (rad/s)", CurrentWTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("X (m)", CurrentXTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("Y (m)", CurrentYTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("θ (rad)", CurrentThetaTextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("W1 Rear-L", CurrentW1TextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("W2 Front-L", CurrentW2TextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("W3 Rear-R", CurrentW3TextBox));
            _telemetryBoxes.Add(CreateTelemetryBox("W4 Front-R", CurrentW4TextBox));

            foreach (var box in _telemetryBoxes)
            {
                _monitorCard.Controls.Add(box);
            }

            StartGraphButton.Parent = _monitorCard;
            StartGraphButton.Text = "Bắt đầu vẽ";
            RegisterModernButton(StartGraphButton, ModernBtnRole.PrimaryBlue);

            PauseGraphButton.Parent = _monitorCard;
            PauseGraphButton.Text = "Tạm dừng";
            RegisterModernButton(PauseGraphButton, ModernBtnRole.OutlineWhite);

            StopGraphButton.Parent = _monitorCard;
            StopGraphButton.Text = "Dừng vẽ";
            RegisterModernButton(StopGraphButton, ModernBtnRole.OutlineWhite);

            ExportCSVButton.Parent = _monitorCard;
            ExportCSVButton.Text = "Xuất CSV";
            RegisterModernButton(ExportCSVButton, ModernBtnRole.OutlineWhite);
        }

        private ModernTelemetryBox CreateTelemetryBox(string caption, TextBox valueTextBox)
        {
            return new ModernTelemetryBox(caption, valueTextBox);
        }

        // =========================================================================
        // 4. MANUAL COCKPIT CARD: D-PAD, SPEED SLIDER & E-STOP
        // =========================================================================

        private void BuildManualCard()
        {
            _manualCard = new ModernCardPanel
            {
                CornerRadius = 18,
                HeaderTitle = "BUỒNG LÁI ĐIỀU KHIỂN (COCKPIT)",
                HeaderSubtitle = "Mecanum 4WD & Gimbal RS 3 Mini"
            };
            this.Controls.Add(_manualCard);

            // D-Pad 6 hướng
            UpButton.Parent = _manualCard;
            RegisterModernButton(UpButton, ModernBtnRole.DpadUp);

            DownButton.Parent = _manualCard;
            RegisterModernButton(DownButton, ModernBtnRole.DpadDown);

            LeftButton.Parent = _manualCard;
            RegisterModernButton(LeftButton, ModernBtnRole.DpadLeft);

            TurnLeftButton.Parent = _manualCard;
            RegisterModernButton(TurnLeftButton, ModernBtnRole.DpadTurnLeft);

            TurnRightButton.Parent = _manualCard;
            RegisterModernButton(TurnRightButton, ModernBtnRole.DpadTurnRight);

            RightButton.Parent = _manualCard;
            RegisterModernButton(RightButton, ModernBtnRole.DpadRight);

            // Wheel Velocity Inputs
            _lblW1Caption = CreateInputCaption("Rear-L Wheel (rad/s)", _manualCard);
            _w1InputPill = WrapTextBoxInPill(SetW1TextBox, _manualCard);

            _lblW2Caption = CreateInputCaption("Front-L Wheel (rad/s)", _manualCard);
            _w2InputPill = WrapTextBoxInPill(SetW2TextBox, _manualCard);

            _lblW3Caption = CreateInputCaption("Rear-R Wheel (rad/s)", _manualCard);
            _w3InputPill = WrapTextBoxInPill(SetW3TextBox, _manualCard);

            _lblW4Caption = CreateInputCaption("Front-R Wheel (rad/s)", _manualCard);
            _w4InputPill = WrapTextBoxInPill(SetW4TextBox, _manualCard);

            // Nút Reset & Set Wheel Velocity
            ResetButton.Parent = _manualCard;
            ResetButton.Text = "Reset W";
            RegisterModernButton(ResetButton, ModernBtnRole.OutlineWhite);

            SetMotorButton.Parent = _manualCard;
            SetMotorButton.Text = "Set W";
            RegisterModernButton(SetMotorButton, ModernBtnRole.PrimaryBlue);

            // Modern Speed Slider (Touch/Mouse Speed Regulation)
            _speedSlider = new ModernSpeedSlider
            {
                Parent = _manualCard,
                Minimum = 5.0f,
                Maximum = 25.0f,
                Value = 15.0f
            };
            _speedSlider.ValueChanged += (s, e) =>
            {
                string valStr = _speedSlider.Value.ToString("F1");
                SetW1TextBox.Text = valStr;
                SetW2TextBox.Text = valStr;
                SetW3TextBox.Text = valStr;
                SetW4TextBox.Text = valStr;
            };

            // Cụm điều khiển Gimbal RS 3 Mini
            _lblGimbalTitle = new Label
            {
                Parent = _manualCard,
                Text = "Gimbal:",
                ForeColor = TextHeading,
                Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
                AutoSize = true
            };

            if (_btnGimbalLeft != null)
            {
                _btnGimbalLeft.Parent = _manualCard;
                _btnGimbalLeft.Text = "";
                RegisterModernButton(_btnGimbalLeft, ModernBtnRole.GimbalLeft);
                new ToolTip().SetToolTip(_btnGimbalLeft, "Gimbal: Pan Trái");
            }
            if (_btnGimbalUp != null)
            {
                _btnGimbalUp.Parent = _manualCard;
                _btnGimbalUp.Text = "";
                RegisterModernButton(_btnGimbalUp, ModernBtnRole.GimbalUp);
                new ToolTip().SetToolTip(_btnGimbalUp, "Gimbal: Tilt Lên");
            }
            if (_btnGimbalDown != null)
            {
                _btnGimbalDown.Parent = _manualCard;
                _btnGimbalDown.Text = "";
                RegisterModernButton(_btnGimbalDown, ModernBtnRole.GimbalDown);
                new ToolTip().SetToolTip(_btnGimbalDown, "Gimbal: Tilt Xuống");
            }
            if (_btnGimbalRight != null)
            {
                _btnGimbalRight.Parent = _manualCard;
                _btnGimbalRight.Text = "";
                RegisterModernButton(_btnGimbalRight, ModernBtnRole.GimbalRight);
                new ToolTip().SetToolTip(_btnGimbalRight, "Gimbal: Pan Phải");
            }
            if (_btnGimbalCenter != null)
            {
                _btnGimbalCenter.Parent = _manualCard;
                _btnGimbalCenter.Text = "";
                RegisterModernButton(_btnGimbalCenter, ModernBtnRole.GimbalCenter);
                new ToolTip().SetToolTip(_btnGimbalCenter, "Căn giữa Gimbal RS 3 Mini (Center / Recenter)");
            }
            if (_btnGimbalMode != null)
            {
                _btnGimbalMode.Parent = _manualCard;
                _btnGimbalMode.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
                RegisterModernButton(_btnGimbalMode, ModernBtnRole.OutlineWhite);
                new ToolTip().SetToolTip(_btnGimbalMode, "Chế độ xoay Gimbal: PF (Pan Follow) / PTF (Pan-Tilt Follow) / FPV");
            }
        }

        // =========================================================================
        // 5. AUTO & CAMERA CARD
        // =========================================================================

        private void BuildAutoCard()
        {
            _autoCard = new ModernCardPanel
            {
                CornerRadius = 18,
                HeaderTitle = "TỰ HÀNH & CAMERA FPV",
                HeaderSubtitle = "Automation & Streaming"
            };
            this.Controls.Add(_autoCard);

            // Row 1 Actions: Circle Line | Return Home | EMERGENCY STOP
            CircleLineButton.Parent = _autoCard;
            CircleLineButton.Text = "Quỹ đạo tròn";
            RegisterModernButton(CircleLineButton, ModernBtnRole.OutlineWhite);

            ReturnHomeButton.Parent = _autoCard;
            ReturnHomeButton.Text = "Return Home";
            RegisterModernButton(ReturnHomeButton, ModernBtnRole.OutlineWhite);

            EmergencyStopButton.Parent = _autoCard;
            EmergencyStopButton.Text = "E-STOP (Space)";
            RegisterModernButton(EmergencyStopButton, ModernBtnRole.DangerRed);

            // Row 2 Camera Source & IP
            _camModePill = new ModernPillInputContainer { CornerRadius = 14 };
            cboCameraMode.Parent = _camModePill;
            cboCameraMode.FlatStyle = FlatStyle.Flat;
            cboCameraMode.BackColor = PillBgSoft;
            cboCameraMode.ForeColor = TextHeading;
            cboCameraMode.Font = new Font("Consolas", 8.8F, FontStyle.Bold);
            _autoCard.Controls.Add(_camModePill);

            _camIpPill = WrapTextBoxInPill(txtCameraIp, _autoCard, 14);

            // Row 3 Stream Buttons: Start | Stop | Switch
            StartStreamButton.Parent = _autoCard;
            StartStreamButton.Text = "Bật Camera";
            RegisterModernButton(StartStreamButton, ModernBtnRole.PrimaryBlue);

            StopStreamButton.Parent = _autoCard;
            StopStreamButton.Text = "Tắt Camera";
            RegisterModernButton(StopStreamButton, ModernBtnRole.OutlineWhite);

            SwitchCameraButton.Parent = _autoCard;
            SwitchCameraButton.Text = "Đổi Camera";
            RegisterModernButton(SwitchCameraButton, ModernBtnRole.OutlineWhite);

            // Row 4 Media: Photo | Start Record | Stop Record
            TakePhotoButton.Parent = _autoCard;
            TakePhotoButton.Text = "Chụp ảnh";
            RegisterModernButton(TakePhotoButton, ModernBtnRole.OutlineWhite);

            StartRecordVideoButton.Parent = _autoCard;
            StartRecordVideoButton.Text = "Quay Video";
            RegisterModernButton(StartRecordVideoButton, ModernBtnRole.OutlineWhite);

            StopRecordVideoButton.Parent = _autoCard;
            StopRecordVideoButton.Text = "Dừng Quay";
            RegisterModernButton(StopRecordVideoButton, ModernBtnRole.OutlineWhite);

            // Row 5 Auto & Hold
            _btnAutoToggle = new Button { Parent = _autoCard, Text = "TỰ HÀNH" };
            _btnAutoToggle.Click += (s, e) =>
            {
                _isAutoModeActive = !_isAutoModeActive;
                SendButtonSyncEvent("AUTO_MODE", _isAutoModeActive ? "AUTO" : "MANUAL");
                UpdateAutoModePC(_isAutoModeActive);
            };
            RegisterModernButton(_btnAutoToggle, ModernBtnRole.OutlineWhite);

            _btnAutoHold = new Button { Parent = _autoCard, Text = "GIỮ BÁM ĐUỔI" };
            _btnAutoHold.MouseDown += (s, e) =>
            {
                SendButtonSyncEvent("AUTO_HOLD", "DOWN");
                _heldButtons.Add(_btnAutoHold);
                _btnAutoHold.Invalidate();
            };
            _btnAutoHold.MouseUp += (s, e) =>
            {
                SendButtonSyncEvent("AUTO_HOLD", "UP");
                _heldButtons.Remove(_btnAutoHold);
                _btnAutoHold.Invalidate();
            };
            RegisterModernButton(_btnAutoHold, ModernBtnRole.PrimaryBlue);

            _btnAutoRecenterGimbal = null;

            _lblAutoStatus = new Label
            {
                Parent = _autoCard,
                Text = "Trạng thái: Thủ công",
                Font = new Font("Segoe UI", 8.2F, FontStyle.Bold),
                ForeColor = TextMuted,
                AutoSize = true
            };

            // Setpoint inputs (Forward, Strafe, Angular, X, Y, Theta)
            _lblVxCaption = CreateInputCaption("Vx_d (m/s)", _autoCard);
            _vxInputPill = WrapTextBoxInPill(Vx_dTextBox, _autoCard);

            _lblVyCaption = CreateInputCaption("Vy_d (m/s)", _autoCard);
            _vyInputPill = WrapTextBoxInPill(Vy_dTextBox, _autoCard);

            _lblWCaption = CreateInputCaption("ω_d (rad/s)", _autoCard);
            _wInputPill = WrapTextBoxInPill(W_dTextBox, _autoCard);

            _lblXCaption = CreateInputCaption("X_d (m)", _autoCard);
            _xInputPill = WrapTextBoxInPill(X_dTextBox, _autoCard);

            _lblYCaption = CreateInputCaption("Y_d (m)", _autoCard);
            _yInputPill = WrapTextBoxInPill(Y_dTextBox, _autoCard);

            _lblThetaCaption = CreateInputCaption("θ_d (rad)", _autoCard);
            _thetaInputPill = WrapTextBoxInPill(Theta_dTextBox, _autoCard);

            SetRobotButton.Parent = _autoCard;
            SetRobotButton.Text = "Set Robot";
            RegisterModernButton(SetRobotButton, ModernBtnRole.PrimaryBlue);

            ResetRobotButton.Parent = _autoCard;
            ResetRobotButton.Text = "Reset Robot";
            RegisterModernButton(ResetRobotButton, ModernBtnRole.OutlineWhite);
        }

        // =========================================================================
        // 6. RESPONSIVE LAYOUT ENGINE (FRONTEND DEVELOPER)
        // =========================================================================

        private void PerformModernLayout()
        {
            if (!_modernThemeInitialized || this.ClientSize.Width <= 100 || this.ClientSize.Height <= 100)
                return;

            int pad = 12;
            int gap = 12;
            int totalW = this.ClientSize.Width;
            int totalH = this.ClientSize.Height;

            // 1. Top Header Bar (Co giãn 1 hàng trên màn rộng >=1780px hoặc 2 hàng phân khu trên 1366x768 / 125%-150% DPI)
            bool isNarrowHeader = (totalW < 1780);
            int topBarH = isNarrowHeader ? 86 : 74;
            _topHeaderCard.SetBounds(pad, pad, totalW - pad * 2, topBarH);
            LayoutTopHeaderBar(_topHeaderCard.Width, topBarH);

            // 2. Main Content Area
            int contentY = pad + topBarH + gap;
            int contentH = Math.Max(420, totalH - contentY - pad);
            int availW = totalW - pad * 2 - gap;

            switch (_currentMode)
            {
                case FunctionalMode.Monitoring:
                    LayoutMonitoringMode(pad, contentY, availW, contentH, gap);
                    break;

                case FunctionalMode.Controlling:
                    LayoutControllingMode(pad, contentY, availW, contentH, gap);
                    break;

                case FunctionalMode.Overview:
                default:
                    LayoutOverviewMode(pad, contentY, availW, contentH, gap);
                    break;
            }
        }

        private void PerformTransitionLayout(float progress)
        {
            if (!_modernThemeInitialized) return;

            int pad = 12;
            int gap = 12;
            int totalW = this.ClientSize.Width;
            int totalH = this.ClientSize.Height;
            bool isNarrowHeader = (totalW < 1540);
            int topBarH = isNarrowHeader ? 86 : 74;
            int contentY = pad + topBarH + gap;
            int contentH = Math.Max(420, totalH - contentY - pad);
            int availW = totalW - pad * 2 - gap;

            // Tính toán chuyển đổi tỷ lệ chiều rộng mượt mà
            float fromLeftRatio = (_currentMode == FunctionalMode.Monitoring) ? 0.68f : (_currentMode == FunctionalMode.Controlling ? 0.38f : 0.535f);
            float toLeftRatio = (_targetMode == FunctionalMode.Monitoring) ? 0.68f : (_targetMode == FunctionalMode.Controlling ? 0.38f : 0.535f);
            float curLeftRatio = fromLeftRatio + (toLeftRatio - fromLeftRatio) * progress;

            int leftW = (int)(availW * curLeftRatio);
            int rightW = availW - leftW;
            int rightX = pad + leftW + gap;

            // Micro-slide offset: tạo cảm giác trượt nhẹ 14px
            int slideOffset = (int)((1.0f - progress) * 14.0f);

            _leftGraphCard.Visible = true;
            _leftGraphCard.SetBounds(pad, contentY, leftW, contentH);
            LayoutLeftGraphCard(leftW, contentH);

            if (_targetMode == FunctionalMode.Monitoring)
            {
                _monitorCard.Visible = true;
                _autoCard.Visible = true;
                _manualCard.Visible = false;

                int halfH = (contentH - gap) / 2;
                _monitorCard.SetBounds(rightX + slideOffset, contentY, rightW, halfH);
                LayoutMonitorCard(rightW, halfH);

                _autoCard.SetBounds(rightX + slideOffset, contentY + halfH + gap, rightW, halfH);
                LayoutAutoCard(rightW, halfH);
            }
            else if (_targetMode == FunctionalMode.Controlling)
            {
                _monitorCard.Visible = false;
                _manualCard.Visible = true;
                _autoCard.Visible = true;

                int manualH = (int)(contentH * 0.46f);
                int autoH = contentH - manualH - gap;

                _manualCard.SetBounds(rightX - slideOffset, contentY, rightW, manualH);
                LayoutManualCard(rightW, manualH);

                _autoCard.SetBounds(rightX - slideOffset, contentY + manualH + gap, rightW, autoH);
                LayoutAutoCard(rightW, autoH);
            }
            else
            {
                _monitorCard.Visible = true;
                _manualCard.Visible = true;
                _autoCard.Visible = true;

                int availRightH = contentH - gap * 2;
                int monH = (int)(availRightH * 0.30f);
                int manH = (int)(availRightH * 0.33f);
                int autH = availRightH - monH - manH;

                _monitorCard.SetBounds(rightX, contentY, rightW, monH);
                LayoutMonitorCard(rightW, monH);

                _manualCard.SetBounds(rightX, contentY + monH + gap, rightW, manH);
                LayoutManualCard(rightW, manH);

                _autoCard.SetBounds(rightX, contentY + monH + manH + gap * 2, rightW, autH);
                LayoutAutoCard(rightW, autH);
            }
        }

        private void LayoutOverviewMode(int pad, int contentY, int availW, int contentH, int gap)
        {
            int leftW = (int)(availW * 0.535f);
            int rightW = availW - leftW;
            int rightX = pad + leftW + gap;

            _leftGraphCard.Visible = true;
            _leftGraphCard.SetBounds(pad, contentY, leftW, contentH);
            LayoutLeftGraphCard(leftW, contentH);

            _monitorCard.Visible = true;
            _manualCard.Visible = true;
            _autoCard.Visible = true;

            int availRightH = contentH - gap * 2;
            int monitorH = (int)(availRightH * 0.30f);
            int manualH = (int)(availRightH * 0.33f);
            int autoH = availRightH - monitorH - manualH;

            _monitorCard.SetBounds(rightX, contentY, rightW, monitorH);
            LayoutMonitorCard(rightW, monitorH);

            _manualCard.SetBounds(rightX, contentY + monitorH + gap, rightW, manualH);
            LayoutManualCard(rightW, manualH);

            _autoCard.SetBounds(rightX, contentY + monitorH + manualH + gap * 2, rightW, autoH);
            LayoutAutoCard(rightW, autoH);
        }

        private void LayoutMonitoringMode(int pad, int contentY, int availW, int contentH, int gap)
        {
            // Mở rộng khu vực đồ thị ra ~68%
            int leftW = (int)(availW * 0.68f);
            int rightW = availW - leftW;
            int rightX = pad + leftW + gap;

            _leftGraphCard.Visible = true;
            _leftGraphCard.SetBounds(pad, contentY, leftW, contentH);
            LayoutLeftGraphCard(leftW, contentH);

            // Bên phải: Monitor Card (52%) + Camera Card (48%)
            _monitorCard.Visible = true;
            _manualCard.Visible = false;
            _autoCard.Visible = true;

            int monH = (int)((contentH - gap) * 0.50f);
            int autoH = contentH - monH - gap;

            _monitorCard.SetBounds(rightX, contentY, rightW, monH);
            LayoutMonitorCard(rightW, monH);

            _autoCard.SetBounds(rightX, contentY + monH + gap, rightW, autoH);
            LayoutAutoCard(rightW, autoH);
        }

        private void LayoutControllingMode(int pad, int contentY, int availW, int contentH, int gap)
        {
            // Bên trái: Thu gọn đồ thị xuống ~38% làm màn hình phụ giám sát quỹ đạo
            int leftW = (int)(availW * 0.38f);
            int rightW = availW - leftW;
            int rightX = pad + leftW + gap;

            _leftGraphCard.Visible = true;
            _leftGraphCard.SetBounds(pad, contentY, leftW, contentH);
            LayoutLeftGraphCard(leftW, contentH);

            _monitorCard.Visible = false;
            _manualCard.Visible = true;
            _autoCard.Visible = true;

            // Mở rộng Manual Cockpit (~47%) và Auto/Camera (~53%)
            int manH = (int)((contentH - gap) * 0.46f);
            int autoH = contentH - manH - gap;

            _manualCard.SetBounds(rightX, contentY, rightW, manH);
            LayoutManualCard(rightW, manH);

            _autoCard.SetBounds(rightX, contentY + manH + gap, rightW, autoH);
            LayoutAutoCard(rightW, autoH);
        }

        private void LayoutTopHeaderBar(int w, int h)
        {
            bool isNarrow = (w < 1780);
            UpdateModernStatusPill();
            UpdateModernGamepadPill();

            if (isNarrow)
            {
                // === BỐ CỤC 2 HÀNG PHÂN KHU (CHO MÀN HÌNH 1366x768 & DPI CAO) ===
                // HÀNG 1 (y = 8..40): KHU ĐIỀU HƯỚNG & TRẠNG THÁI HỆ THỐNG
                _lblAppTitle.Location = new Point(16, 8);
                _lblAppSubtitle.Location = new Point(16, 26);

                int navX = _lblAppSubtitle.Right + 16;
                int modeBtnW = 105;
                int btnH = 30;
                _btnModeMonitoring.SetBounds(navX, 8, modeBtnW, btnH);
                navX += modeBtnW + 4;
                _btnModeControlling.SetBounds(navX, 8, modeBtnW + 4, btnH);
                navX += modeBtnW + 8;
                _btnModeOverview.SetBounds(navX, 8, modeBtnW, btnH);

                // Badges đặt dồn sang phải hàng 1
                int badgeY = 8;
                int rx = w - 16;
                if (_motionBadge != null)
                {
                    rx -= (_motionBadge.Width + 6);
                    _motionBadge.Location = new Point(rx, badgeY);
                    _motionBadge.Height = btnH;
                }
                if (_mockSimBadge != null)
                {
                    rx -= (_mockSimBadge.Width + 6);
                    _mockSimBadge.Location = new Point(rx, badgeY);
                    _mockSimBadge.Height = btnH;
                }
                if (_gamepadPillBadge != null)
                {
                    rx -= (_gamepadPillBadge.Width + 6);
                    _gamepadPillBadge.Location = new Point(rx, badgeY);
                    _gamepadPillBadge.Height = btnH;
                }

                // HÀNG 2 (y = 46..78): KHU KẾT NỐI UDP SERVER (RÕ RÀNG, KHÔNG ĐÈ NHAU)
                int r2Y = 46;
                int pillH = 30;
                int cx = 16;
                _lblUdpTitle.Location = new Point(cx, r2Y + (pillH - _lblUdpTitle.Height) / 2);
                cx += _lblUdpTitle.Width + 8;

                _lblIpCaption.Location = new Point(cx, r2Y + (pillH - _lblIpCaption.Height) / 2);
                cx += _lblIpCaption.Width + 4;

                _ipInputPill.SetBounds(cx, r2Y, 136, pillH);
                IPComboBox.SetBounds(8, (pillH - IPComboBox.Height) / 2, _ipInputPill.Width - 16, IPComboBox.Height);
                cx += _ipInputPill.Width + 8;

                _lblPortCaption.Location = new Point(cx, r2Y + (pillH - _lblPortCaption.Height) / 2);
                cx += _lblPortCaption.Width + 4;

                _portInputPill.SetBounds(cx, r2Y, 58, pillH);
                PortTextBox.SetBounds(6, (pillH - PortTextBox.Height) / 2 + 1, _portInputPill.Width - 12, PortTextBox.Height);
                cx += _portInputPill.Width + 8;

                ScanIPButton.SetBounds(cx, r2Y, 62, pillH);
                cx += ScanIPButton.Width + 5;

                ConnectButton.SetBounds(cx, r2Y, 68, pillH);
                cx += ConnectButton.Width + 5;

                DisconnectButton.SetBounds(cx, r2Y, 78, pillH);
                cx += DisconnectButton.Width + 8;

                _statusPillBadge.Location = new Point(cx, r2Y);
                _statusPillBadge.Height = pillH;
                cx += _statusPillBadge.Width + 6;

                if (_piBtPillBadge != null)
                {
                    _piBtPillBadge.Location = new Point(cx, r2Y);
                    _piBtPillBadge.Height = pillH;
                    cx += _piBtPillBadge.Width + 6;
                }
                if (_eStopPillBadge != null)
                {
                    _eStopPillBadge.Location = new Point(cx, r2Y);
                    _eStopPillBadge.Height = pillH;
                }
            }
            else
            {
                // === BỐ CỤC 1 HÀNG TOÀN DIỆN (CHO MÀN HÌNH RỘNG >= 1920x1080) ===
                _lblAppTitle.Location = new Point(16, 9);
                _lblAppSubtitle.Location = new Point(16, 31);

                int cy = h / 2;
                int x = _lblAppSubtitle.Right + 18;

                // Mode Navigation Segmented Pill (Giám sát / Điều khiển / Tổng quan)
                int modeBtnW = 105;
                _btnModeMonitoring.SetBounds(x, cy - 16, modeBtnW, 32);
                x += modeBtnW + 4;
                _btnModeControlling.SetBounds(x, cy - 16, modeBtnW + 4, 32);
                x += modeBtnW + 8;
                _btnModeOverview.SetBounds(x, cy - 16, modeBtnW, 32);
                x += modeBtnW + 16;

                // UDP Connection Region
                _lblUdpTitle.Location = new Point(x, cy - _lblUdpTitle.Height / 2);
                x += _lblUdpTitle.Width + 8;

                int pillH = 32;
                _lblIpCaption.Location = new Point(x, cy - _lblIpCaption.Height / 2);
                x += _lblIpCaption.Width + 4;

                _ipInputPill.SetBounds(x, cy - pillH / 2, 140, pillH);
                IPComboBox.SetBounds(8, (pillH - IPComboBox.Height) / 2, _ipInputPill.Width - 16, IPComboBox.Height);
                x += _ipInputPill.Width + 8;

                _lblPortCaption.Location = new Point(x, cy - _lblPortCaption.Height / 2);
                x += _lblPortCaption.Width + 4;

                _portInputPill.SetBounds(x, cy - pillH / 2, 64, pillH);
                PortTextBox.SetBounds(8, (pillH - PortTextBox.Height) / 2 + 1, _portInputPill.Width - 16, PortTextBox.Height);
                x += _portInputPill.Width + 8;

                ScanIPButton.SetBounds(x, cy - pillH / 2, 62, pillH);
                x += ScanIPButton.Width + 5;

                ConnectButton.SetBounds(x, cy - pillH / 2, 68, pillH);
                x += ConnectButton.Width + 5;

                DisconnectButton.SetBounds(x, cy - pillH / 2, 78, pillH);
                x += DisconnectButton.Width + 8;

                _statusPillBadge.Location = new Point(x, cy - 15);
                _statusPillBadge.Height = 30;
                x += _statusPillBadge.Width + 6;

                if (_piBtPillBadge != null)
                {
                    _piBtPillBadge.Location = new Point(x, cy - 15);
                    _piBtPillBadge.Height = 30;
                    x += _piBtPillBadge.Width + 6;
                }

                if (_eStopPillBadge != null && _eStopPillBadge.Visible)
                {
                    _eStopPillBadge.Location = new Point(x, cy - 15);
                    _eStopPillBadge.Height = 30;
                    x += _eStopPillBadge.Width + 6;
                }

                if (_gamepadPillBadge != null)
                {
                    _gamepadPillBadge.Location = new Point(x, cy - 15);
                    _gamepadPillBadge.Height = 30;
                    UpdateModernGamepadPill();
                    x += _gamepadPillBadge.Width + 6;
                }

                if (_mockSimBadge != null)
                {
                    _mockSimBadge.Location = new Point(x, cy - 15);
                    _mockSimBadge.Height = 30;
                    x += _mockSimBadge.Width + 6;
                }

                if (_motionBadge != null)
                {
                    _motionBadge.Location = new Point(x, cy - 15);
                    _motionBadge.Height = 30;
                }
            }
        }

        private void LayoutLeftGraphCard(int w, int h)
        {
            int tabY = 12;
            int tabH = 30;
            int tx = 14;

            int[] tabWidths = { 88, 108, 102, 104, 126, 74, 104 };
            Button[] tabs = { _tabBtnMain, _tabBtnPos, _tabBtnVelRobot, _tabBtnVelMotors, _tabBtnGimbalBle, _tabBtnGallery, _tabBtnDualVideo };
            int totalReq = 0;
            for (int i = 0; i < tabWidths.Length; i++) totalReq += tabWidths[i];
            int availTabsW = Math.Max(300, w - 28 - (tabs.Length - 1) * 4);
            float scale = totalReq > availTabsW ? (float)availTabsW / totalReq : 1.0f;

            for (int i = 0; i < tabs.Length; i++)
            {
                if (tabs[i] == null) continue;
                int bw = Math.Max(56, (int)(tabWidths[i] * scale));
                tabs[i].SetBounds(tx, tabY, bw, tabH);
                tx += bw + 4;
            }

            int autoScaleH = 22;
            checkTrajectoryAutoScale.Location = new Point(24, h - autoScaleH - 8);

            int plotTop = tabY + tabH + 8;
            int plotH = Math.Max(100, (_activeTabIndex >= 4 ? (h - plotTop - 10) : (checkTrajectoryAutoScale.Top - plotTop - 4)));
            _plotHostPanel.SetBounds(10, plotTop, w - 20, plotH);
        }

        private void LayoutMonitorCard(int w, int h)
        {
            int padX = 14;
            int topY = 38;
            int btnH = 32;
            int btnY = h - btnH - 10;

            int gridAvailH = Math.Max(64, btnY - topY - 8);
            int rowGap = 6;
            int boxH = (gridAvailH - rowGap) / 2;

            int colGap = 6;
            int boxW = (w - padX * 2 - colGap * 4) / 5;

            for (int r = 0; r < 2; r++)
            {
                for (int c = 0; c < 5; c++)
                {
                    int idx = r * 5 + c;
                    if (idx < _telemetryBoxes.Count)
                    {
                        int bx = padX + c * (boxW + colGap);
                        int by = topY + r * (boxH + rowGap);
                        _telemetryBoxes[idx].SetBounds(bx, by, boxW, boxH);
                        _telemetryBoxes[idx].PerformInternalLayout();
                    }
                }
            }

            int btnGap = 8;
            int btnW = (w - padX * 2 - btnGap * 3) / 4;
            Button[] btns = { StartGraphButton, PauseGraphButton, StopGraphButton, ExportCSVButton };
            for (int i = 0; i < btns.Length; i++)
            {
                btns[i].SetBounds(padX + i * (btnW + btnGap), btnY, btnW, btnH);
            }
        }

        private void LayoutManualCard(int w, int h)
        {
            int padX = 14;
            int topY = 38;

            // Left D-Pad Region (~36% width)
            int dpadRegionW = (int)((w - padX * 2) * 0.36f);
            int dpadCenterX = padX + dpadRegionW / 2;

            int sqW = Math.Min(48, Math.Max(36, (dpadRegionW - 16) / 4));
            int sqH = Math.Min(40, Math.Max(30, (h - topY - 20) / 3));
            int wideW = sqW * 2 + 6;
            int rowGap = 6;

            int totalDpadH = sqH * 3 + rowGap * 2;
            int dpadStartY = topY + Math.Max(2, (h - topY - 10 - totalDpadH) / 2);

            UpButton.SetBounds(dpadCenterX - wideW / 2, dpadStartY, wideW, sqH);

            int midY = dpadStartY + sqH + rowGap;
            int totalMidW = sqW * 4 + 6 * 3;
            int midStartX = dpadCenterX - totalMidW / 2;

            LeftButton.SetBounds(midStartX, midY, sqW, sqH);
            TurnLeftButton.SetBounds(midStartX + (sqW + 6), midY, sqW, sqH);
            TurnRightButton.SetBounds(midStartX + (sqW + 6) * 2, midY, sqW, sqH);
            RightButton.SetBounds(midStartX + (sqW + 6) * 3, midY, sqW, sqH);

            DownButton.SetBounds(dpadCenterX - wideW / 2, midY + sqH + rowGap, wideW, sqH);

            // Right Region: Speed Slider + 2x2 Wheel Inputs + Set/Reset
            int rightX = padX + dpadRegionW + 12;
            int rightW = w - rightX - padX;

            // Speed Slider placed prominently above inputs
            int sliderH = 34;
            _speedSlider.SetBounds(rightX, topY, rightW, sliderH);

            int inputsTopY = topY + sliderH + 6;
            int colGap = 8;
            int colW = (rightW - colGap) / 2;

            int btnH = 28;
            int inputH = Math.Min(30, Math.Max(24, (h - inputsTopY - btnH - 36) / 2));

            int r1LblY = inputsTopY;
            int r1BoxY = r1LblY + 16;
            _lblW1Caption.Location = new Point(rightX, r1LblY);
            _w1InputPill.SetBounds(rightX, r1BoxY, colW, inputH);
            PositionInnerTextBox(SetW1TextBox, _w1InputPill);

            _lblW2Caption.Location = new Point(rightX + colW + colGap, r1LblY);
            _w2InputPill.SetBounds(rightX + colW + colGap, r1BoxY, colW, inputH);
            PositionInnerTextBox(SetW2TextBox, _w2InputPill);

            int r2LblY = r1BoxY + inputH + 4;
            int r2BoxY = r2LblY + 16;
            _lblW3Caption.Location = new Point(rightX, r2LblY);
            _w3InputPill.SetBounds(rightX, r2BoxY, colW, inputH);
            PositionInnerTextBox(SetW3TextBox, _w3InputPill);

            _lblW4Caption.Location = new Point(rightX + colW + colGap, r2LblY);
            _w4InputPill.SetBounds(rightX + colW + colGap, r2BoxY, colW, inputH);
            PositionInnerTextBox(SetW4TextBox, _w4InputPill);

            int btnY = Math.Min(h - btnH - 8, r2BoxY + inputH + 8);
            int setW = 58;
            int resetW = 66;
            SetMotorButton.SetBounds(w - padX - setW, btnY, setW, btnH);
            ResetButton.SetBounds(SetMotorButton.Left - 6 - resetW, btnY, resetW, btnH);

            // Cụm điều khiển Gimbal RS 3 Mini (Nằm gọn gàng bên trái nút Reset, không đè nút Mode)
            if (_lblGimbalTitle != null && _btnGimbalCenter != null)
            {
                int maxGimbalW = ResetButton.Left - rightX - 8;
                int centerW = 32;
                int modeW = 42;
                int gDirW = Math.Max(22, Math.Min(26, (maxGimbalW - _lblGimbalTitle.Width - centerW - modeW - 24) / 4));

                int gx = rightX;
                _lblGimbalTitle.Location = new Point(gx, btnY + (btnH - _lblGimbalTitle.Height) / 2);
                gx += _lblGimbalTitle.Width + 4;

                if (_btnGimbalLeft != null)
                {
                    _btnGimbalLeft.SetBounds(gx, btnY, gDirW, btnH);
                    gx += gDirW + 3;
                }
                if (_btnGimbalUp != null)
                {
                    _btnGimbalUp.SetBounds(gx, btnY, gDirW, btnH);
                    gx += gDirW + 3;
                }
                if (_btnGimbalDown != null)
                {
                    _btnGimbalDown.SetBounds(gx, btnY, gDirW, btnH);
                    gx += gDirW + 3;
                }
                if (_btnGimbalRight != null)
                {
                    _btnGimbalRight.SetBounds(gx, btnY, gDirW, btnH);
                    gx += gDirW + 4;
                }

                _btnGimbalCenter.SetBounds(gx, btnY, centerW, btnH);
                gx += centerW + 4;

                if (_btnGimbalMode != null)
                {
                    _btnGimbalMode.SetBounds(gx, btnY, modeW, btnH);
                }
            }
        }

        private void LayoutAutoCard(int w, int h)
        {
            int padX = 14;
            int topY = 40;
            int bottomPad = 10;
            int availH = Math.Max(120, h - topY - bottomPad);

            // Set / Reset Robot Buttons on top-right header
            int hdrBtnH = 26;
            int hdrSetW = 76;
            int hdrResetW = 82;
            SetRobotButton.SetBounds(w - padX - hdrSetW, 8, hdrSetW, hdrBtnH);
            ResetRobotButton.SetBounds(SetRobotButton.Left - 6 - hdrResetW, 8, hdrResetW, hdrBtnH);

            int totalInnerW = w - padX * 2;
            int leftW = (int)(totalInnerW * 0.54f);
            int rightX = padX + leftW + 12;
            int rightW = w - rightX - padX;

            int leftRowH = Math.Min(32, Math.Max(26, (availH - 24) / 5));
            int leftRowGap = Math.Max(4, (availH - leftRowH * 5) / 4);
            int btnGap = 6;
            int btn3W = (leftW - btnGap * 2) / 3;
            int btn2W = (leftW - btnGap) / 2;

            // Row 1: Quỹ đạo tròn | Return Home | EMERGENCY STOP (Highlight)
            int ry0 = topY;
            CircleLineButton.SetBounds(padX, ry0, btn3W, leftRowH);
            ReturnHomeButton.SetBounds(padX + btn3W + btnGap, ry0, btn3W, leftRowH);
            EmergencyStopButton.SetBounds(padX + (btn3W + btnGap) * 2, ry0, leftW - (btn3W + btnGap) * 2, leftRowH);

            // Row 2: Camera Source & IP
            int ry1 = ry0 + leftRowH + leftRowGap;
            _camModePill.SetBounds(padX, ry1, btn2W, leftRowH);
            cboCameraMode.SetBounds(8, (leftRowH - cboCameraMode.Height) / 2, _camModePill.Width - 16, cboCameraMode.Height);

            _camIpPill.SetBounds(padX + btn2W + btnGap, ry1, leftW - btn2W - btnGap, leftRowH);
            PositionInnerTextBox(txtCameraIp, _camIpPill);

            // Row 3: Bật Camera | Tắt Camera | Đổi Camera
            int ry2 = ry1 + leftRowH + leftRowGap;
            StartStreamButton.SetBounds(padX, ry2, btn3W, leftRowH);
            StopStreamButton.SetBounds(padX + btn3W + btnGap, ry2, btn3W, leftRowH);
            SwitchCameraButton.SetBounds(padX + (btn3W + btnGap) * 2, ry2, leftW - (btn3W + btnGap) * 2, leftRowH);

            // Row 4: Chụp ảnh | Quay Video | Dừng Quay
            int ry3 = ry2 + leftRowH + leftRowGap;
            TakePhotoButton.SetBounds(padX, ry3, btn3W, leftRowH);
            StartRecordVideoButton.SetBounds(padX + btn3W + btnGap, ry3, btn3W, leftRowH);
            StopRecordVideoButton.SetBounds(padX + (btn3W + btnGap) * 2, ry3, leftW - (btn3W + btnGap) * 2, leftRowH);

            // Auto Status label positioned cleanly
            if (_lblAutoStatus != null)
            {
                _lblAutoStatus.Location = new Point(padX, 26);
            }

            // Row 5: Auto Toggle & Auto Hold
            int ry4 = ry3 + leftRowH + leftRowGap;
            _btnAutoToggle.SetBounds(padX, ry4, btn2W, leftRowH);
            _btnAutoHold.SetBounds(padX + btn2W + btnGap, ry4, leftW - (btn2W + btnGap), leftRowH);

            // Right 3x2 Grid for Setpoints
            int colGap = 8;
            int colW = (rightW - colGap) / 2;
            int rightBottom = ry4 + leftRowH;
            int rightSpanH = rightBottom - topY;
            int inputH = Math.Min(30, Math.Max(24, (rightSpanH - 58) / 3));
            int rowStep = (rightSpanH - (inputH + 16) - 16) / 2;

            int gy0 = topY - 2;
            _lblVxCaption.Location = new Point(rightX, gy0);
            _vxInputPill.SetBounds(rightX, gy0 + 16, colW, inputH);
            PositionInnerTextBox(Vx_dTextBox, _vxInputPill);

            _lblVyCaption.Location = new Point(rightX + colW + colGap, gy0);
            _vyInputPill.SetBounds(rightX + colW + colGap, gy0 + 16, colW, inputH);
            PositionInnerTextBox(Vy_dTextBox, _vyInputPill);

            int gy1 = gy0 + rowStep;
            _lblWCaption.Location = new Point(rightX, gy1);
            _wInputPill.SetBounds(rightX, gy1 + 16, colW, inputH);
            PositionInnerTextBox(W_dTextBox, _wInputPill);

            _lblXCaption.Location = new Point(rightX + colW + colGap, gy1);
            _xInputPill.SetBounds(rightX + colW + colGap, gy1 + 16, colW, inputH);
            PositionInnerTextBox(X_dTextBox, _xInputPill);

            int gy2 = gy0 + rowStep * 2;
            _lblYCaption.Location = new Point(rightX, gy2);
            _yInputPill.SetBounds(rightX, gy2 + 16, colW, inputH);
            PositionInnerTextBox(Y_dTextBox, _yInputPill);

            _lblThetaCaption.Location = new Point(rightX + colW + colGap, gy2);
            _thetaInputPill.SetBounds(rightX + colW + colGap, gy2 + 16, colW, inputH);
            PositionInnerTextBox(Theta_dTextBox, _thetaInputPill);
        }

        public void TriggerRecenterGimbal()
        {
            if (_btnGimbalCenter != null) FlashButtonClicked(_btnGimbalCenter, BTN_BLUE_COLOR);
            SendButtonSyncEvent("GIMBAL_RECENTER", "CLICK");
            _gimbalController?.SendOneShot(UdpGimbalBleProtocol.GimbalCmdRecenter);
            LabelAnnouncement.Text = "Gimbal UDP 5001: Gửi lệnh Recenter (0x02)...";
        }

        // =========================================================================
        // 7. STATUS BADGE & AUTO MODE UPDATES
        // =========================================================================

        public void UpdateModernGamepadPill()
        {
            if (_gamepadPillBadge == null) return;

            if (_isControllerConnected)
            {
                string txt = $"• Gamepad ON ({maxGamepadSpeed:F1})";
                _gamepadPillBadge.StatusText = txt;
                _gamepadPillBadge.PillBackColor = SuccessGreenSoft;
                _gamepadPillBadge.PillTextColor = SuccessGreen;
            }
            else
            {
                _gamepadPillBadge.StatusText = "• No Gamepad";
                _gamepadPillBadge.PillBackColor = PillBgSoft;
                _gamepadPillBadge.PillTextColor = TextMuted;
            }
            _gamepadPillBadge.Invalidate();
        }

        private void UpdateModernStatusPill()
        {
            if (_statusPillBadge == null) return;

            if (_isMockSimulationActive)
            {
                _statusPillBadge.StatusText = "• MOCK ACTIVE (40Hz)";
                _statusPillBadge.PillBackColor = Color.FromArgb(224, 231, 255);
                _statusPillBadge.PillTextColor = Color.FromArgb(67, 56, 202);
                _statusPillBadge.Invalidate();
                return;
            }

            bool udpAlive = IsUdpLinkAlive(NowTickMs());
            if (udpAlive)
            {
                _statusPillBadge.StatusText = "• UDP 5001: Online";
                _statusPillBadge.PillBackColor = SuccessGreenSoft;
                _statusPillBadge.PillTextColor = SuccessGreen;
            }
            else if (isConnected)
            {
                _statusPillBadge.StatusText = "• UDP: Quá hạn (>1.8s)";
                _statusPillBadge.PillBackColor = DangerRedSoft;
                _statusPillBadge.PillTextColor = DangerRed;
            }
            else
            {
                _statusPillBadge.StatusText = "• UDP: Ngắt kết nối";
                _statusPillBadge.PillBackColor = DangerRedSoft;
                _statusPillBadge.PillTextColor = DangerRed;
            }
            _statusPillBadge.Invalidate();
        }

        public void UpdateAutoModePC(bool isAuto)
        {
            _isAutoModeActive = isAuto;
            if (_btnAutoToggle != null)
            {
                _btnAutoToggle.Text = isAuto ? "AUTO ON" : "TỰ HÀNH";
                _btnRoles[_btnAutoToggle] = isAuto ? ModernBtnRole.PrimaryBlue : ModernBtnRole.OutlineWhite;
                _btnAutoToggle.Invalidate();
            }
            if (_lblAutoStatus != null)
            {
                _lblAutoStatus.Text = isAuto ? "Trạng thái: TỰ HÀNH BÁM ĐUỔI" : "Trạng thái: Thủ công";
                _lblAutoStatus.ForeColor = isAuto ? PrimaryBlue : TextMuted;
            }
        }

        public void UpdateAutoSubModePC(string mode)
        {
            if (_lblAutoStatus != null)
            {
                _lblAutoStatus.Text = "Chế độ: " + mode;
            }
        }

        // =========================================================================
        // 8. BUTTON FACTORY & CUSTOM GDI+ RENDERING
        // =========================================================================

        private Label CreateInputCaption(string text, Control parent)
        {
            var lbl = new Label
            {
                Parent = parent,
                Text = text,
                Font = new Font("Segoe UI", 7.8F, FontStyle.Regular),
                ForeColor = TextMuted,
                AutoSize = true
            };
            return lbl;
        }

        private ModernPillInputContainer WrapTextBoxInPill(TextBox tb, Control parent, int radius = 10)
        {
            var container = new ModernPillInputContainer { CornerRadius = radius };
            parent.Controls.Add(container);

            tb.Parent = container;
            tb.BorderStyle = BorderStyle.None;
            tb.BackColor = PillBgSoft;
            tb.ForeColor = TextHeading;
            tb.Font = new Font("Consolas", 9.0F, FontStyle.Bold);

            return container;
        }

        private void PositionInnerTextBox(TextBox tb, Control container)
        {
            int padY = Math.Max(2, (container.Height - tb.PreferredHeight) / 2);
            tb.SetBounds(8, padY, Math.Max(10, container.Width - 16), tb.PreferredHeight);
        }

        private void RegisterModernButton(Button btn, ModernBtnRole role)
        {
            _btnRoles[btn] = role;
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = CardSurface;
            btn.UseVisualStyleBackColor = false;
            btn.Cursor = Cursors.Hand;
            btn.Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);

            btn.MouseEnter += (s, e) => { _hoveredButtons.Add(btn); btn.Invalidate(); };
            btn.MouseLeave += (s, e) => { _hoveredButtons.Remove(btn); btn.Invalidate(); };
            btn.MouseDown += (s, e) => { _heldButtons.Add(btn); btn.Invalidate(); };
            btn.MouseUp += (s, e) => { _heldButtons.Remove(btn); btn.Invalidate(); };

            btn.Paint -= ModernButton_Paint;
            btn.Paint += ModernButton_Paint;
        }

        private void ModernButton_Paint(object sender, PaintEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color parentBg = btn.Parent != null ? btn.Parent.BackColor : CardSurface;
            using (var clearBrush = new SolidBrush(parentBg))
            {
                g.FillRectangle(clearBrush, btn.ClientRectangle);
            }

            ModernBtnRole role = _btnRoles.ContainsKey(btn) ? _btnRoles[btn] : ModernBtnRole.OutlineWhite;
            bool isHovered = _hoveredButtons.Contains(btn);
            bool isPressed = _heldButtons.Contains(btn);
            bool isHeldOrFlashed = btn.BackColor == BTN_HELD_COLOR ||
                                   btn.BackColor == BTN_EMERGENCY_COLOR ||
                                   btn.BackColor == BTN_PURPLE_COLOR ||
                                   btn.BackColor == BTN_GREEN_COLOR ||
                                   btn.BackColor == BTN_AMBER_COLOR;

            bool isDpad = role >= ModernBtnRole.DpadUp && role <= ModernBtnRole.DpadTurnRight;
            bool isGimbalDir = role >= ModernBtnRole.GimbalLeft && role <= ModernBtnRole.GimbalRight;
            bool isGimbalCenter = role == ModernBtnRole.GimbalCenter;
            int radius = (isDpad || isGimbalDir || isGimbalCenter) ? 10 : Math.Max(10, (btn.Height - 2) / 2);

            // Tactile Inset Feedback: lõm 1px khi nhấn chuột
            int pressOffset = isPressed ? 1 : 0;
            Rectangle rect = new Rectangle(1, 1 + pressOffset, Math.Max(4, btn.Width - 3), Math.Max(4, btn.Height - 3 - pressOffset));

            Color fillColor = CardSurface;
            Color borderColor = Color.Empty;
            Color textColor = TextHeading;

            if (!btn.Enabled)
            {
                fillColor = Color.FromArgb(248, 250, 252);
                borderColor = Color.FromArgb(226, 232, 240);
                textColor = Color.FromArgb(148, 163, 184);
            }
            else if (isHeldOrFlashed)
            {
                fillColor = btn.BackColor;
                textColor = Color.White;
            }
            else
            {
                switch (role)
                {
                    case ModernBtnRole.PrimaryBlue:
                    case ModernBtnRole.GimbalCenter:
                    case ModernBtnRole.TabActive:
                    case ModernBtnRole.ModeNavActive:
                        fillColor = isPressed ? TechBlueActive : (isHovered ? TechBlueHover : TechBlue);
                        textColor = Color.White;
                        break;

                    case ModernBtnRole.DangerRed:
                        fillColor = isPressed ? Color.FromArgb(153, 27, 27) : (isHovered ? DangerRedHover : DangerRed);
                        textColor = Color.White;
                        break;

                    case ModernBtnRole.ModeNavInactive:
                        fillColor = isHovered ? Color.FromArgb(226, 238, 255) : PillBgSoft;
                        borderColor = isHovered ? TechBlue : PillBorderColor;
                        textColor = isHovered ? TechBlue : TextHeading;
                        break;

                    case ModernBtnRole.TabInactive:
                        fillColor = isHovered ? Color.FromArgb(224, 234, 248) : PillBgSoft;
                        textColor = TextHeading;
                        break;

                    case ModernBtnRole.GimbalLeft:
                    case ModernBtnRole.GimbalUp:
                    case ModernBtnRole.GimbalDown:
                    case ModernBtnRole.GimbalRight:
                    case ModernBtnRole.OutlineWhite:
                    default:
                        fillColor = (isGimbalDir && isPressed) ? Color.FromArgb(224, 238, 255) : (isHovered ? Color.FromArgb(241, 245, 249) : CardSurface);
                        borderColor = (isHovered || (isGimbalDir && isPressed)) ? TechBlue : PillBorderColor;
                        textColor = (btn == _btnGimbalMode) ? TechBlue : TextHeading;
                        break;
                }
            }

            using (GraphicsPath path = CreateRoundedRectPath(rect, radius))
            {
                using (var fillBrush = new SolidBrush(fillColor))
                {
                    g.FillPath(fillBrush, path);
                }

                // Subtle Hover Glow Border
                if (borderColor != Color.Empty)
                {
                    float penW = isHovered ? 1.5f : 1.1f;
                    using (var pen = new Pen(borderColor, penW))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }

            if (isDpad)
            {
                Color iconColor = isHeldOrFlashed || isPressed ? Color.White : TechBlue;
                Rectangle iconBounds = new Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
                DrawDpadVectorIcon(g, iconBounds, role, iconColor);
            }
            else if (isGimbalDir)
            {
                Color iconColor = isHeldOrFlashed ? Color.White : TechBlue;
                Rectangle iconBounds = new Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
                DrawGimbalVectorArrow(g, iconBounds, role, iconColor);
            }
            else if (isGimbalCenter)
            {
                Color iconColor = Color.White;
                Rectangle iconBounds = new Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
                DrawGimbalCenterIcon(g, iconBounds, iconColor);
            }
            else
            {
                StringFormat sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                Rectangle textBounds = new Rectangle(rect.X, rect.Y, rect.Width, rect.Height);
                using (var textBrush = new SolidBrush(textColor))
                {
                    g.DrawString(btn.Text, btn.Font, textBrush, textBounds, sf);
                }
            }
        }

        private void DrawDpadVectorIcon(Graphics g, Rectangle bounds, ModernBtnRole role, Color color)
        {
            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;
            float s = Math.Min(bounds.Width, bounds.Height) * 0.32f;

            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                PointF[] pts = null;
                switch (role)
                {
                    case ModernBtnRole.DpadUp:
                        pts = new PointF[] { new PointF(cx, cy - s), new PointF(cx - s * 0.9f, cy + s * 0.7f), new PointF(cx + s * 0.9f, cy + s * 0.7f) };
                        break;
                    case ModernBtnRole.DpadDown:
                        pts = new PointF[] { new PointF(cx, cy + s), new PointF(cx - s * 0.9f, cy - s * 0.7f), new PointF(cx + s * 0.9f, cy - s * 0.7f) };
                        break;
                    case ModernBtnRole.DpadLeft:
                        pts = new PointF[] { new PointF(cx - s, cy), new PointF(cx + s * 0.7f, cy - s * 0.9f), new PointF(cx + s * 0.7f, cy + s * 0.9f) };
                        break;
                    case ModernBtnRole.DpadRight:
                        pts = new PointF[] { new PointF(cx + s, cy), new PointF(cx - s * 0.7f, cy - s * 0.9f), new PointF(cx - s * 0.7f, cy + s * 0.9f) };
                        break;
                    case ModernBtnRole.DpadTurnLeft:
                    {
                        float r = Math.Min(bounds.Width, bounds.Height) * 0.26f;
                        float cyOffset = cy + 1.2f;
                        using (var turnPen = new Pen(color, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        {
                            g.DrawArc(turnPen, cx - r, cyOffset - r, r * 2, r * 2, 110f, -200f);
                        }
                        float tipX = cx - r * 0.60f;
                        float tipY = cyOffset - r;
                        PointF[] arrowL = {
                            new PointF(tipX, tipY),
                            new PointF(tipX + 7.5f, tipY - 5.5f),
                            new PointF(tipX + 7.5f, tipY + 5.5f)
                        };
                        g.FillPolygon(brush, arrowL);
                        return;
                    }
                    case ModernBtnRole.DpadTurnRight:
                    {
                        float r = Math.Min(bounds.Width, bounds.Height) * 0.26f;
                        float cyOffset = cy + 1.2f;
                        using (var turnPen = new Pen(color, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        {
                            g.DrawArc(turnPen, cx - r, cyOffset - r, r * 2, r * 2, 70f, 200f);
                        }
                        float tipX = cx + r * 0.60f;
                        float tipY = cyOffset - r;
                        PointF[] arrowR = {
                            new PointF(tipX, tipY),
                            new PointF(tipX - 7.5f, tipY - 5.5f),
                            new PointF(tipX - 7.5f, tipY + 5.5f)
                        };
                        g.FillPolygon(brush, arrowR);
                        return;
                    }
                }
                if (pts != null)
                {
                    g.FillPolygon(brush, pts);
                }
            }
        }

        private void DrawGimbalVectorArrow(Graphics g, Rectangle bounds, ModernBtnRole role, Color color)
        {
            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;
            float s = 5.5f;

            using (var brush = new SolidBrush(color))
            {
                PointF[] pts = null;
                switch (role)
                {
                    case ModernBtnRole.GimbalLeft:
                        pts = new PointF[] {
                            new PointF(cx - s, cy),
                            new PointF(cx + s * 0.75f, cy - s * 0.85f),
                            new PointF(cx + s * 0.75f, cy + s * 0.85f)
                        };
                        break;
                    case ModernBtnRole.GimbalUp:
                        pts = new PointF[] {
                            new PointF(cx, cy - s),
                            new PointF(cx - s * 0.85f, cy + s * 0.75f),
                            new PointF(cx + s * 0.85f, cy + s * 0.75f)
                        };
                        break;
                    case ModernBtnRole.GimbalDown:
                        pts = new PointF[] {
                            new PointF(cx, cy + s),
                            new PointF(cx - s * 0.85f, cy - s * 0.75f),
                            new PointF(cx + s * 0.85f, cy - s * 0.75f)
                        };
                        break;
                    case ModernBtnRole.GimbalRight:
                        pts = new PointF[] {
                            new PointF(cx + s, cy),
                            new PointF(cx - s * 0.75f, cy - s * 0.85f),
                            new PointF(cx - s * 0.75f, cy + s * 0.85f)
                        };
                        break;
                }
                if (pts != null)
                {
                    g.FillPolygon(brush, pts);
                }
            }
        }

        private void DrawGimbalCenterIcon(Graphics g, Rectangle bounds, Color color)
        {
            float cx = bounds.X + bounds.Width / 2f;
            float cy = bounds.Y + bounds.Height / 2f;
            float r = 6.2f;
            float dotR = 2.4f;

            using (var pen = new Pen(color, 1.8f))
            using (var brush = new SolidBrush(color))
            {
                g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
                g.FillEllipse(brush, cx - dotR, cy - dotR, dotR * 2, dotR * 2);
            }
        }

        internal static GraphicsPath CreateRoundedRectPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (d <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // =========================================================================
        // 9. CUSTOM UI COMPONENTS (CARDS, SLIDERS, TELEMETRY BOXES, STATUS BADGE)
        // =========================================================================

        private class ModernCardPanel : Panel
        {
            public int CornerRadius { get; set; } = 18;
            public string HeaderTitle { get; set; }
            public string HeaderSubtitle { get; set; }

            private static readonly Font TitleFont = new Font("Segoe UI", 10.0F, FontStyle.Bold);
            private static readonly Font SubtitleFont = new Font("Segoe UI", 8.2F, FontStyle.Regular);

            public ModernCardPanel()
            {
                this.DoubleBuffered = true;
                this.BackColor = CardSurface;
                this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                using (var parentBrush = new SolidBrush(BgCanvasIce))
                {
                    g.FillRectangle(parentBrush, this.ClientRectangle);
                }

                Rectangle rect = new Rectangle(1, 1, Math.Max(4, this.Width - 3), Math.Max(4, this.Height - 3));
                using (GraphicsPath path = CreateRoundedRectPath(rect, CornerRadius))
                {
                    using (var fillBrush = new SolidBrush(CardSurface))
                    {
                        g.FillPath(fillBrush, path);
                    }
                    using (var borderPen = new Pen(CardBorderColor, 1.2f))
                    {
                        g.DrawPath(borderPen, path);
                    }
                }

                if (!string.IsNullOrEmpty(HeaderTitle))
                {
                    using (var titleBrush = new SolidBrush(TechBlue))
                    {
                        g.DrawString(HeaderTitle, TitleFont, titleBrush, new PointF(16, 11));
                    }
                    if (!string.IsNullOrEmpty(HeaderSubtitle))
                    {
                        SizeF titleSz = g.MeasureString(HeaderTitle, TitleFont);
                        using (var subBrush = new SolidBrush(TextMuted))
                        {
                            g.DrawString(HeaderSubtitle, SubtitleFont, subBrush, new PointF(16 + titleSz.Width + 6, 13));
                        }
                    }
                }
            }
        }

        private class ModernPillInputContainer : Panel
        {
            public int CornerRadius { get; set; } = 10;

            public ModernPillInputContainer()
            {
                this.DoubleBuffered = true;
                this.BackColor = PillBgSoft;
                this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                Color parentBg = this.Parent != null ? this.Parent.BackColor : CardSurface;
                using (var clearBrush = new SolidBrush(parentBg))
                {
                    g.FillRectangle(clearBrush, this.ClientRectangle);
                }

                Rectangle rect = new Rectangle(1, 1, Math.Max(4, this.Width - 3), Math.Max(4, this.Height - 3));
                using (GraphicsPath path = CreateRoundedRectPath(rect, CornerRadius))
                {
                    using (var fillBrush = new SolidBrush(PillBgSoft))
                    {
                        g.FillPath(fillBrush, path);
                    }
                    using (var borderPen = new Pen(PillBorderColor, 1.0f))
                    {
                        g.DrawPath(borderPen, path);
                    }
                }
            }
        }

        private class ModernTelemetryBox : Panel
        {
            private readonly string _caption;
            private readonly TextBox _valueBox;
            private static readonly Font CaptionFont = new Font("Segoe UI", 7.8F, FontStyle.Regular);

            public ModernTelemetryBox(string caption, TextBox valueBox)
            {
                _caption = caption;
                _valueBox = valueBox;
                this.DoubleBuffered = true;
                this.BackColor = PillBgSoft;
                this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

                _valueBox.Parent = this;
                _valueBox.BorderStyle = BorderStyle.None;
                _valueBox.ReadOnly = true;
                _valueBox.BackColor = PillBgSoft;
                _valueBox.ForeColor = TechBlue;
                _valueBox.Font = new Font("Consolas", 9.5F, FontStyle.Bold);
                _valueBox.TabStop = false;
            }

            public void PerformInternalLayout()
            {
                int y = Math.Max(18, this.Height - _valueBox.PreferredHeight - 5);
                _valueBox.SetBounds(8, y, Math.Max(20, this.Width - 14), _valueBox.PreferredHeight);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                using (var clearBrush = new SolidBrush(CardSurface))
                {
                    g.FillRectangle(clearBrush, this.ClientRectangle);
                }

                Rectangle rect = new Rectangle(0, 0, Math.Max(4, this.Width - 1), Math.Max(4, this.Height - 1));
                using (GraphicsPath path = CreateRoundedRectPath(rect, 10))
                {
                    using (var fillBrush = new SolidBrush(PillBgSoft))
                    {
                        g.FillPath(fillBrush, path);
                    }
                }

                // Accent Line ở cạnh trái hộp Telemetry
                using (var lineBrush = new SolidBrush(TechBlue))
                {
                    g.FillRectangle(lineBrush, 0, 6, 3, Math.Max(4, this.Height - 12));
                }

                using (var capBrush = new SolidBrush(TextMuted))
                {
                    g.DrawString(_caption, CaptionFont, capBrush, new PointF(8, 4));
                }
            }
        }

        private class ModernStatusPill : Control
        {
            public string StatusText { get; set; } = "• Ready";
            public Color PillBackColor { get; set; } = SuccessGreenSoft;
            public Color PillTextColor { get; set; } = SuccessGreen;

            public ModernStatusPill()
            {
                this.DoubleBuffered = true;
                this.Font = new Font("Segoe UI", 8.2F, FontStyle.Bold);
                this.Size = new Size(82, 30);
                this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                using (var clearBrush = new SolidBrush(CardSurface))
                {
                    g.FillRectangle(clearBrush, this.ClientRectangle);
                }

                Rectangle rect = new Rectangle(1, 1, Math.Max(4, this.Width - 3), Math.Max(4, this.Height - 3));
                int radius = Math.Max(8, (this.Height - 2) / 2);
                using (GraphicsPath path = CreateRoundedRectPath(rect, radius))
                {
                    using (var fillBrush = new SolidBrush(PillBackColor))
                    {
                        g.FillPath(fillBrush, path);
                    }
                }

                StringFormat sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap
                };
                using (var textBrush = new SolidBrush(PillTextColor))
                {
                    g.DrawString(StatusText, this.Font, textBrush, this.ClientRectangle, sf);
                }
            }
        }

        // =========================================================================
        // 10. MODERN SPEED SLIDER (TOUCH & MOUSE ERGONOMIC CONTROL)
        // =========================================================================

        private class ModernSpeedSlider : Control
        {
            public float Minimum { get; set; } = 5.0f;
            public float Maximum { get; set; } = 25.0f;

            private float _value = 15.0f;
            public float Value
            {
                get => _value;
                set
                {
                    float clamped = Math.Max(Minimum, Math.Min(Maximum, value));
                    if (Math.Abs(_value - clamped) > 0.01f)
                    {
                        _value = clamped;
                        ValueChanged?.Invoke(this, EventArgs.Empty);
                        this.Invalidate();
                    }
                }
            }

            public event EventHandler ValueChanged;

            private bool _isDragging = false;
            private bool _isHovered = false;

            public ModernSpeedSlider()
            {
                this.DoubleBuffered = true;
                this.Height = 34;
                this.Cursor = Cursors.Hand;
                this.Font = new Font("Segoe UI", 8.2F, FontStyle.Bold);
                this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { _isHovered = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _isHovered = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    _isDragging = true;
                    UpdateValueFromX(e.X);
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (_isDragging)
                {
                    UpdateValueFromX(e.X);
                }
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                _isDragging = false;
                base.OnMouseUp(e);
            }

            private void UpdateValueFromX(int mouseX)
            {
                int trackLeft = 95;
                int trackRight = this.Width - 65;
                int trackW = Math.Max(20, trackRight - trackLeft);

                float ratio = Math.Max(0.0f, Math.Min(1.0f, (float)(mouseX - trackLeft) / trackW));
                this.Value = Minimum + ratio * (Maximum - Minimum);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                Color parentBg = this.Parent != null ? this.Parent.BackColor : CardSurface;
                using (var clearBrush = new SolidBrush(parentBg))
                {
                    g.FillRectangle(clearBrush, this.ClientRectangle);
                }

                // Left Caption
                using (var textBrush = new SolidBrush(TextHeading))
                {
                    g.DrawString("Tốc độ (Speed):", this.Font, textBrush, new PointF(2, 9));
                }

                // Track geometry
                int trackLeft = 95;
                int trackRight = this.Width - 65;
                int trackY = this.Height / 2 - 3;
                int trackH = 6;
                int trackW = Math.Max(20, trackRight - trackLeft);

                Rectangle bgTrackRect = new Rectangle(trackLeft, trackY, trackW, trackH);
                using (GraphicsPath trackPath = CreateRoundedRectPath(bgTrackRect, 3))
                {
                    using (var bgBrush = new SolidBrush(PillBgSoft))
                    {
                        g.FillPath(bgBrush, trackPath);
                    }
                    using (var borderPen = new Pen(PillBorderColor, 1.0f))
                    {
                        g.DrawPath(borderPen, trackPath);
                    }
                }

                // Active Gradient Track
                float progress = (_value - Minimum) / (Maximum - Minimum);
                int activeW = (int)(trackW * progress);
                if (activeW > 2)
                {
                    Rectangle activeRect = new Rectangle(trackLeft, trackY, activeW, trackH);
                    using (GraphicsPath activePath = CreateRoundedRectPath(activeRect, 3))
                    {
                        using (var gradBrush = new LinearGradientBrush(activeRect, TechBlue, Color.FromArgb(6, 182, 212), 0f))
                        {
                            g.FillPath(gradBrush, activePath);
                        }
                    }
                }

                // Thumb circle with glow
                int thumbX = trackLeft + activeW;
                int thumbY = this.Height / 2;
                int thumbR = _isDragging ? 9 : (_isHovered ? 8 : 7);

                using (var shadowBrush = new SolidBrush(Color.FromArgb(40, 29, 92, 229)))
                {
                    g.FillEllipse(shadowBrush, thumbX - thumbR - 2, thumbY - thumbR - 2, (thumbR + 2) * 2, (thumbR + 2) * 2);
                }
                using (var thumbBrush = new SolidBrush(CardSurface))
                {
                    g.FillEllipse(thumbBrush, thumbX - thumbR, thumbY - thumbR, thumbR * 2, thumbR * 2);
                }
                using (var thumbPen = new Pen(TechBlue, 2.5f))
                {
                    g.DrawEllipse(thumbPen, thumbX - thumbR, thumbY - thumbR, thumbR * 2, thumbR * 2);
                }

                // Right Value Badge (e.g., "15.0 rad/s")
                string valStr = _value.ToString("F1") + " r/s";
                Rectangle badgeRect = new Rectangle(trackRight + 8, this.Height / 2 - 11, 52, 22);
                using (GraphicsPath badgePath = CreateRoundedRectPath(badgeRect, 6))
                {
                    using (var badgeFill = new SolidBrush(TechBlueSoft))
                    {
                        g.FillPath(badgeFill, badgePath);
                    }
                    using (var badgePen = new Pen(Color.FromArgb(191, 219, 254), 1.0f))
                    {
                        g.DrawPath(badgePen, badgePath);
                    }
                }
                StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                using (var valBrush = new SolidBrush(TechBlue))
                {
                    g.DrawString(valStr, new Font("Consolas", 8.2F, FontStyle.Bold), valBrush, badgeRect, sf);
                }
            }
        }
    }
}
