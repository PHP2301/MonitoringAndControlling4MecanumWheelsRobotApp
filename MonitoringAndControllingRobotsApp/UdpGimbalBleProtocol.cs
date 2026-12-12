using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MonitoringAndControllingRobotsApp
{
    /// <summary>
    /// Đặc tả giao thức nhị phân UDP 5001 cho Gimbal DJI RS 3 Mini (0x20/0x21)
    /// và Trạng thái BLE trên Raspberry Pi (0x22).
    /// Khớp chính xác byte-by-byte với Android RobotUdpManager.java và app_udp_protocol_spec.md.
    /// </summary>
    public static class UdpGimbalBleProtocol
    {
        public const byte Stx = 0xAA;
        public const byte Etx = 0x55;

        public const byte FrameTypeGimbalCmd = 0x20;
        public const byte FrameTypeGimbalTelemetry = 0x21;
        public const byte FrameTypeBleStatus = 0x22;

        public const byte GimbalCmdStop = 0x00;
        public const byte GimbalCmdMoveVel = 0x01;
        public const byte GimbalCmdRecenter = 0x02;
        public const byte GimbalCmdSleep = 0x03;
        public const byte GimbalCmdWake = 0x04;
        public const byte GimbalCmdMotorToggle = 0x05;
        public const byte GimbalCmdCalibrateZero = 0x06;
        public const byte GimbalCmdCalibrateClear = 0x07;
        public const byte GimbalCmdTelemetryRefresh = 0x08;
        public const byte GimbalCmdReserved = 0x09;

        public const byte BleDevGameSirT1d = 0x01;
        public const byte BleDevDjiRs3Mini = 0x02;

        public const byte BleStateDisconnected = 0;
        public const byte BleStateConnecting = 1;
        public const byte BleStateConnected = 2;
        public const byte BleStateError = 3;

        public const int MaxBleDevices = 12;

        public const int UdpLinkTimeoutMs = 1800;
        public const int BleStaleTimeoutMs = 3500;
        public const int GimbalStaleTimeoutMs = 5000;

        public const int MoveVelIntervalMs = 65;   // ~15.4 Hz (nằm trong 10-20 Hz)
        public const int RetryIntervalMs = 90;     // 80-100 ms theo đặc tả
        public const int MaxRetries = 3;

        public static string GetGimbalCmdName(byte cmd)
        {
            switch (cmd)
            {
                case GimbalCmdStop: return "STOP";
                case GimbalCmdMoveVel: return "MOVE_VEL";
                case GimbalCmdRecenter: return "RECENTER";
                case GimbalCmdSleep: return "SLEEP";
                case GimbalCmdWake: return "WAKE";
                case GimbalCmdMotorToggle: return "MOTOR_TOGGLE";
                case GimbalCmdCalibrateZero: return "CALIBRATE_ZERO";
                case GimbalCmdCalibrateClear: return "CALIBRATE_CLEAR";
                case GimbalCmdTelemetryRefresh: return "TELEMETRY_REFRESH";
                default: return $"CMD_0x{cmd:X2}";
            }
        }

        public static ushort CalculateCrc16Modbus(byte[] data, int length)
        {
            if (data == null || length < 0 || length > data.Length)
                throw new ArgumentOutOfRangeException(nameof(length));

            ushort crc = 0xFFFF;
            for (int pos = 0; pos < length; pos++)
            {
                crc ^= data[pos];
                for (int i = 0; i < 8; i++)
                {
                    if ((crc & 0x0001) != 0)
                    {
                        crc >>= 1;
                        crc ^= 0xA001;
                    }
                    else
                    {
                        crc >>= 1;
                    }
                }
            }
            return crc;
        }

        public static float ClampUnit(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0f;
            if (v < -1.0f) return -1.0f;
            if (v > 1.0f) return 1.0f;
            return v;
        }

        public static byte NormalizeSpeedPct(int speedPct)
        {
            if (speedPct == 0) return 0; // Pi dùng mặc định 75%
            if (speedPct < 10) return 10;
            if (speedPct > 100) return 100;
            return (byte)speedPct;
        }

        /// <summary>
        /// Đóng gói Frame 0x20 dài đúng 21 byte:
        /// [0]=0xAA [1]=0x20 [2..3]=SEQ(LE) [4]=CMD [5..8]=PAN(f32 LE) [9..12]=TILT(f32 LE)
        /// [13..16]=ROLL(f32 LE) [17]=SPEED_PCT [18..19]=CRC16(0..17, LE) [20]=0x55
        /// </summary>
        public static byte[] BuildGimbalCmdFrame(ushort seq, byte cmd, float pan, float tilt, float roll, int speedPct)
        {
            byte[] f = new byte[21];
            f[0] = Stx;
            f[1] = FrameTypeGimbalCmd;
            f[2] = (byte)(seq & 0xFF);
            f[3] = (byte)((seq >> 8) & 0xFF);
            f[4] = cmd;

            WriteFloatLE(f, 5, ClampUnit(pan));
            WriteFloatLE(f, 9, ClampUnit(tilt));
            WriteFloatLE(f, 13, ClampUnit(roll));
            f[17] = NormalizeSpeedPct(speedPct);

            ushort crc = CalculateCrc16Modbus(f, 18);
            f[18] = (byte)(crc & 0xFF);
            f[19] = (byte)((crc >> 8) & 0xFF);
            f[20] = Etx;
            return f;
        }

        public static bool IsRobotTelemetry86(byte[] data)
        {
            if (data == null || data.Length != 86) return false;
            if (data[0] != Stx || data[85] != Etx) return false;
            ushort rxCrc = (ushort)(data[83] | (data[84] << 8));
            ushort calcCrc = CalculateCrc16Modbus(data, 83);
            return rxCrc == calcCrc;
        }

        /// <summary>
        /// Giải mã Frame 0x21 (24 byte, CRC trên 21 byte đầu).
        /// </summary>
        public static bool TryParseGimbalTelemetry(byte[] data, long nowMs, out GimbalTelemetryFrame tel)
        {
            tel = null;
            if (data == null || data.Length != 24) return false;
            if (data[0] != Stx || data[1] != FrameTypeGimbalTelemetry || data[23] != Etx) return false;

            ushort rxCrc = (ushort)(data[21] | (data[22] << 8));
            ushort calcCrc = CalculateCrc16Modbus(data, 21);
            if (rxCrc != calcCrc) return false;

            ushort seq = (ushort)(data[2] | (data[3] << 8));
            byte flags = data[4];
            byte batteryPct = data[5];
            float panDeg = SanitizeFloat(ReadFloatLE(data, 6));
            float tiltDeg = SanitizeFloat(ReadFloatLE(data, 10));
            float rollDeg = SanitizeFloat(ReadFloatLE(data, 14));
            byte lastCmd = data[18];
            ushort lastCmdSeq = (ushort)(data[19] | (data[20] << 8));

            tel = new GimbalTelemetryFrame(seq, flags, batteryPct, panDeg, tiltDeg, rollDeg, lastCmd, lastCmdSeq, nowMs);
            return true;
        }

        /// <summary>
        /// Giải mã Frame 0x22 (9 + 6*N byte, 0 <= N <= 12, CRC trên 6 + 6*N byte đầu, RSSI signed int8).
        /// </summary>
        public static bool TryParseBleStatus(byte[] data, long nowMs, out BleStatusFrame status)
        {
            status = null;
            if (data == null || data.Length < 9) return false;
            if (data[0] != Stx || data[1] != FrameTypeBleStatus) return false;

            int n = data[5];
            if (n > MaxBleDevices) return false;
            int expectedLen = 9 + 6 * n;
            if (data.Length != expectedLen) return false;
            if (data[expectedLen - 1] != Etx) return false;

            int crcOffset = 6 + 6 * n;
            ushort rxCrc = (ushort)(data[crcOffset] | (data[crcOffset + 1] << 8));
            ushort calcCrc = CalculateCrc16Modbus(data, crcOffset);
            if (rxCrc != calcCrc) return false;

            ushort seq = (ushort)(data[2] | (data[3] << 8));
            byte adapterFlags = data[4];
            var devs = new List<BleDeviceInfo>(n);
            for (int i = 0; i < n; i++)
            {
                int off = 6 + i * 6;
                byte devId = data[off];
                byte state = data[off + 1];
                byte devFlags = data[off + 2];
                sbyte rssi = unchecked((sbyte)data[off + 3]);
                byte bat = data[off + 4];
                byte err = data[off + 5];
                devs.Add(new BleDeviceInfo(devId, state, devFlags, rssi, bat, err));
            }

            status = new BleStatusFrame(seq, adapterFlags, devs, nowMs);
            return true;
        }

        private static void WriteFloatLE(byte[] buf, int offset, float value)
        {
            byte[] b = BitConverter.GetBytes(value);
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            Buffer.BlockCopy(b, 0, buf, offset, 4);
        }

        private static float ReadFloatLE(byte[] buf, int offset)
        {
            if (BitConverter.IsLittleEndian)
            {
                return BitConverter.ToSingle(buf, offset);
            }
            byte[] b = new byte[4];
            Buffer.BlockCopy(buf, offset, b, 0, 4);
            Array.Reverse(b);
            return BitConverter.ToSingle(b, 0);
        }

        private static float SanitizeFloat(float v)
        {
            return (float.IsNaN(v) || float.IsInfinity(v)) ? 0f : v;
        }
    }

    public sealed class GimbalTelemetryFrame
    {
        public ushort Seq { get; }
        public byte Flags { get; }
        public bool MotorAwake { get; }
        public bool Moving { get; }
        public bool RefZeroSet { get; }
        public bool TelemetryValid { get; }
        public byte BatteryPct { get; }
        public float PanDeg { get; }
        public float TiltDeg { get; }
        public float RollDeg { get; }
        public byte LastCmd { get; }
        public ushort LastCmdSeq { get; }
        public long ReceivedAtMs { get; }

        public GimbalTelemetryFrame(
            ushort seq, byte flags, byte batteryPct,
            float panDeg, float tiltDeg, float rollDeg,
            byte lastCmd, ushort lastCmdSeq, long receivedAtMs)
        {
            Seq = seq;
            Flags = flags;
            MotorAwake = (flags & 0x01) != 0;
            Moving = (flags & 0x02) != 0;
            RefZeroSet = (flags & 0x04) != 0;
            TelemetryValid = (flags & 0x08) != 0;
            BatteryPct = batteryPct;
            PanDeg = panDeg;
            TiltDeg = tiltDeg;
            RollDeg = rollDeg;
            LastCmd = lastCmd;
            LastCmdSeq = lastCmdSeq;
            ReceivedAtMs = receivedAtMs;
        }
    }

    public sealed class BleDeviceInfo
    {
        public byte DevId { get; }
        public byte State { get; }
        public byte DevFlags { get; }
        public bool Ready { get; }
        public bool Active { get; }
        public sbyte RssiDbm { get; }
        public byte BatteryPct { get; }
        public byte ErrCode { get; }

        public BleDeviceInfo(byte devId, byte state, byte devFlags, sbyte rssiDbm, byte batteryPct, byte errCode)
        {
            DevId = devId;
            State = state;
            DevFlags = devFlags;
            Ready = (devFlags & 0x01) != 0;
            Active = (devFlags & 0x02) != 0;
            RssiDbm = rssiDbm;
            BatteryPct = batteryPct;
            ErrCode = errCode;
        }

        public string DisplayName
        {
            get
            {
                if (DevId == UdpGimbalBleProtocol.BleDevGameSirT1d) return "GameSir T1d";
                if (DevId == UdpGimbalBleProtocol.BleDevDjiRs3Mini) return "DJI RS 3 Mini";
                return $"BLE 0x{DevId:X2}";
            }
        }

        public string StateLabel
        {
            get
            {
                switch (State)
                {
                    case UdpGimbalBleProtocol.BleStateConnected: return "Connected";
                    case UdpGimbalBleProtocol.BleStateConnecting: return "Connecting";
                    case UdpGimbalBleProtocol.BleStateError: return $"Error ({ErrCode})";
                    case UdpGimbalBleProtocol.BleStateDisconnected:
                    default: return "Disconnected";
                }
            }
        }

        public string RssiLabel => RssiDbm == 0 ? "--" : $"{RssiDbm} dBm";
        public string BatteryLabel => BatteryPct == 255 ? "--" : $"{BatteryPct}%";
    }

    public sealed class BleStatusFrame
    {
        public ushort Seq { get; }
        public byte AdapterFlags { get; }
        public bool Hci0Up { get; }
        public bool Scanning { get; }
        public bool EmergencyStop { get; }
        public IReadOnlyList<BleDeviceInfo> Devices { get; }
        public long ReceivedAtMs { get; }

        public BleStatusFrame(ushort seq, byte adapterFlags, List<BleDeviceInfo> devices, long receivedAtMs)
        {
            Seq = seq;
            AdapterFlags = adapterFlags;
            Hci0Up = (adapterFlags & 0x01) != 0;
            Scanning = (adapterFlags & 0x02) != 0;
            EmergencyStop = (adapterFlags & 0x04) != 0;
            Devices = devices.AsReadOnly();
            ReceivedAtMs = receivedAtMs;
        }

        public BleDeviceInfo FindDevice(byte devId)
        {
            for (int i = 0; i < Devices.Count; i++)
            {
                if (Devices[i].DevId == devId) return Devices[i];
            }
            return null;
        }
    }

    /// <summary>
    /// Bộ điều phối lệnh Gimbal 0x20 trên UDP 5001:
    /// - Vòng gửi MOVE_VEL 10-20 Hz (~15.4 Hz) không race với STOP.
    /// - Hủy vòng gửi TRƯỚC rồi mới gửi STOP khi nhả/mất focus/rời màn hình.
    /// - Lệnh một lần (STOP & 0x02..0x08): retry tối đa 3 lần cách 90ms cùng SEQ, wrap uint16,
    ///   chỉ xác nhận khi 0x21 hợp lệ có cả LAST_CMD_SEQ và LAST_CMD khớp.
    /// - Cho phép STOP gửi ngay cả khi đang chờ ACK của lệnh khác.
    /// </summary>
    public sealed class GimbalUdpController : IDisposable
    {
        private readonly object _lock = new object();
        private readonly Func<bool> _isTransportReady;
        private readonly Action<byte[]> _sendRaw;

        private ushort _seq = 0;
        private byte _speedPct = 75; // 10..100 hoặc 0 (= Pi mặc định 75%)
        private bool _velActive = false;
        private float _velPan = 0f;
        private float _velTilt = 0f;
        private float _velRoll = 0f;
        private long _velEpoch = 0;
        private Timer _velTimer;

        private PendingOneShot _pending;
        private bool _disposed = false;

        private sealed class PendingOneShot
        {
            public readonly byte Cmd;
            public readonly ushort Seq;
            public readonly byte[] Frame;
            public int RetriesSent;
            public Timer RetryTimer;

            public PendingOneShot(byte cmd, ushort seq, byte[] frame)
            {
                Cmd = cmd;
                Seq = seq;
                Frame = frame;
            }
        }

        public event Action<byte, ushort, bool, int, string> OnCommandResult;

        public GimbalUdpController(Func<bool> isTransportReady, Action<byte[]> sendRaw)
        {
            _isTransportReady = isTransportReady ?? throw new ArgumentNullException(nameof(isTransportReady));
            _sendRaw = sendRaw ?? throw new ArgumentNullException(nameof(sendRaw));
        }

        public byte SpeedPct
        {
            get { lock (_lock) return _speedPct; }
            set { lock (_lock) _speedPct = UdpGimbalBleProtocol.NormalizeSpeedPct(value); }
        }

        public bool IsVelocityActive
        {
            get { lock (_lock) return _velActive; }
        }

        public ushort CurrentSeq
        {
            get { lock (_lock) return _seq; }
        }

        // Chỉ dùng trong kiểm thử wrap uint16
        public void SetInitialSeqForTest(ushort seq)
        {
            lock (_lock) _seq = seq;
        }

        private ushort NextSeqLocked()
        {
            _seq = unchecked((ushort)(_seq + 1));
            return _seq;
        }

        private void CancelVelocityLocked()
        {
            _velActive = false;
            _velPan = 0f;
            _velTilt = 0f;
            _velRoll = 0f;
            _velEpoch++;
            if (_velTimer != null)
            {
                try { _velTimer.Dispose(); } catch { }
                _velTimer = null;
            }
        }

        private void CancelPendingLocked()
        {
            if (_pending != null)
            {
                try { _pending.RetryTimer?.Dispose(); } catch { }
                _pending.RetryTimer = null;
                _pending = null;
            }
        }

        public void SetVelocity(float pan, float tilt, float roll)
        {
            float cp = UdpGimbalBleProtocol.ClampUnit(pan);
            float ct = UdpGimbalBleProtocol.ClampUnit(tilt);
            float cr = UdpGimbalBleProtocol.ClampUnit(roll);

            if (Math.Abs(cp) < 1e-4f && Math.Abs(ct) < 1e-4f && Math.Abs(cr) < 1e-4f)
            {
                StopMotion(true);
                return;
            }

            byte[] immediateFrame = null;
            lock (_lock)
            {
                if (_disposed) return;
                if (!_isTransportReady())
                {
                    CancelVelocityLocked();
                    return;
                }

                _velPan = cp;
                _velTilt = ct;
                _velRoll = cr;
                bool wasActive = _velActive;
                _velActive = true;
                long myEpoch = ++_velEpoch;

                ushort seq = NextSeqLocked();
                immediateFrame = UdpGimbalBleProtocol.BuildGimbalCmdFrame(
                    seq, UdpGimbalBleProtocol.GimbalCmdMoveVel, _velPan, _velTilt, _velRoll, _speedPct);

                if (!wasActive || _velTimer == null)
                {
                    try { _velTimer?.Dispose(); } catch { }
                    _velTimer = new Timer(_ => VelocityTick(myEpoch), null,
                        UdpGimbalBleProtocol.MoveVelIntervalMs,
                        UdpGimbalBleProtocol.MoveVelIntervalMs);
                }
            }

            if (immediateFrame != null)
            {
                SafeSend(immediateFrame);
            }
        }

        private void VelocityTick(long expectedEpoch)
        {
            byte[] frame = null;
            lock (_lock)
            {
                if (_disposed || !_velActive || _velEpoch != expectedEpoch) return;
                if (!_isTransportReady())
                {
                    CancelVelocityLocked();
                    return;
                }
                ushort seq = NextSeqLocked();
                frame = UdpGimbalBleProtocol.BuildGimbalCmdFrame(
                    seq, UdpGimbalBleProtocol.GimbalCmdMoveVel, _velPan, _velTilt, _velRoll, _speedPct);
            }

            if (frame != null)
            {
                SafeSend(frame);
            }
        }

        /// <summary>
        /// Hủy vòng gửi MOVE_VEL TRƯỚC, sau đó gửi lệnh STOP (0x00) có retry/ACK nếu socket còn khả dụng.
        /// Cho phép STOP chen ngang ngay cả khi đang chờ ACK của lệnh một lần khác.
        /// </summary>
        public ushort? StopMotion(bool sendStopPacket = true)
        {
            lock (_lock)
            {
                CancelVelocityLocked();
            }
            if (!sendStopPacket) return null;
            return SendOneShot(UdpGimbalBleProtocol.GimbalCmdStop);
        }

        public ushort? SendOneShot(byte cmd)
        {
            if (cmd == UdpGimbalBleProtocol.GimbalCmdMoveVel || cmd == UdpGimbalBleProtocol.GimbalCmdReserved)
                return null;

            byte[] frame;
            ushort assignedSeq;
            PendingOneShot pending;

            lock (_lock)
            {
                if (_disposed || !_isTransportReady()) return null;

                // Nếu lệnh là STOP hoặc lệnh một lần khác: hủy vòng quay vận tốc nếu là STOP/RECENTER/SLEEP
                if (cmd == UdpGimbalBleProtocol.GimbalCmdStop
                    || cmd == UdpGimbalBleProtocol.GimbalCmdRecenter
                    || cmd == UdpGimbalBleProtocol.GimbalCmdSleep)
                {
                    CancelVelocityLocked();
                }

                // Hủy lệnh cũ đang chờ ACK (đặc biệt cho phép STOP gửi ngay lập tức)
                CancelPendingLocked();

                assignedSeq = NextSeqLocked();
                frame = UdpGimbalBleProtocol.BuildGimbalCmdFrame(assignedSeq, cmd, 0f, 0f, 0f, _speedPct);
                pending = new PendingOneShot(cmd, assignedSeq, frame);
                _pending = pending;

                pending.RetryTimer = new Timer(_ => RetryTick(pending), null,
                    UdpGimbalBleProtocol.RetryIntervalMs,
                    UdpGimbalBleProtocol.RetryIntervalMs);
            }

            SafeSend(frame);
            return assignedSeq;
        }

        private void RetryTick(PendingOneShot target)
        {
            bool resend = false;
            bool timedOut = false;
            int retriesUsed = 0;

            lock (_lock)
            {
                if (_disposed || _pending != target || !_isTransportReady())
                {
                    try { target.RetryTimer?.Dispose(); } catch { }
                    target.RetryTimer = null;
                    if (_pending == target) _pending = null;
                    return;
                }

                if (target.RetriesSent < UdpGimbalBleProtocol.MaxRetries)
                {
                    target.RetriesSent++;
                    resend = true;
                }
                else
                {
                    retriesUsed = target.RetriesSent;
                    timedOut = true;
                    CancelPendingLocked();
                }
            }

            if (resend)
            {
                SafeSend(target.Frame);
            }
            else if (timedOut)
            {
                string msg = $"{UdpGimbalBleProtocol.GetGimbalCmdName(target.Cmd)} #{target.Seq}: Hết thời gian chờ ACK (đã thử lại {retriesUsed} lần)";
                OnCommandResult?.Invoke(target.Cmd, target.Seq, false, retriesUsed, msg);
            }
        }

        public bool OnGimbalTelemetryReceived(GimbalTelemetryFrame tel)
        {
            if (tel == null) return false;
            PendingOneShot matched = null;
            int retriesUsed = 0;

            lock (_lock)
            {
                if (_pending != null
                    && tel.LastCmdSeq == _pending.Seq
                    && tel.LastCmd == _pending.Cmd)
                {
                    matched = _pending;
                    retriesUsed = matched.RetriesSent;
                    CancelPendingLocked();
                }
            }

            if (matched != null)
            {
                string retrySuffix = retriesUsed > 0 ? $" (retry {retriesUsed})" : "";
                string msg = $"{UdpGimbalBleProtocol.GetGimbalCmdName(matched.Cmd)} #{matched.Seq}: ACK OK{retrySuffix}";
                OnCommandResult?.Invoke(matched.Cmd, matched.Seq, true, retriesUsed, msg);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Reset sạch trạng thái khi Connect/Disconnect để sau reconnect tuyệt đối không tự xoay lại.
        /// Nếu đang xoay khi Disconnect, hủy vòng lặp trước rồi gửi 1 gói STOP cuối.
        /// </summary>
        public void ResetOnTransportChange(bool sendFinalStopIfMoving)
        {
            byte[] finalStop = null;
            lock (_lock)
            {
                bool wasMoving = _velActive;
                CancelVelocityLocked();
                CancelPendingLocked();
                if (sendFinalStopIfMoving && wasMoving && _isTransportReady())
                {
                    ushort seq = NextSeqLocked();
                    finalStop = UdpGimbalBleProtocol.BuildGimbalCmdFrame(
                        seq, UdpGimbalBleProtocol.GimbalCmdStop, 0f, 0f, 0f, _speedPct);
                }
            }
            if (finalStop != null)
            {
                SafeSend(finalStop);
            }
        }

        private void SafeSend(byte[] frame)
        {
            try
            {
                _sendRaw(frame);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("GimbalUdpController send error: " + ex.Message);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                CancelVelocityLocked();
                CancelPendingLocked();
            }
        }
    }
}
