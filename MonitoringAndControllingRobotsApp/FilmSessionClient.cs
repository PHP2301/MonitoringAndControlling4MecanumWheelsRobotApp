using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MonitoringAndControllingRobotsApp
{
    public sealed class FilmEventEntry
    {
        public DateTime TimestampUtc { get; set; }
        public string EventType { get; set; }
        public string Detail { get; set; }
    }

    public sealed class FilmLeaseSnapshot
    {
        public string DeviceId { get; set; }
        public string SessionId { get; set; }
        public string Role { get; set; }
        public bool StrictLeaseEnabled { get; set; }
        public bool HasPiStatus { get; set; }
        public bool IsOwner { get; set; }
        public string OwnerDevice { get; set; }
        public string OwnerSession { get; set; }
        public long TtlMs { get; set; }
        public bool VehicleStopped { get; set; }
        public bool GimbalStopped { get; set; }
        public string ActualMode { get; set; }
        public string RequestedMode { get; set; }
        public string ActualFraming { get; set; }
        public string RequestedFraming { get; set; }
        public bool GameSirOverride { get; set; }
        public string Reason { get; set; }
        public string LastAckText { get; set; }
        public bool LastAckOk { get; set; }
        public string LastRejectReason { get; set; }
        public long LastStatusAtMs { get; set; }

        // LiDAR / Perception summary (T2-B01)
        public bool PersonFound { get; set; }
        public bool DistanceValid { get; set; }
        public float DistanceM { get; set; }
        public string DistanceSource { get; set; }
        public string LidarState { get; set; }
        public bool LidarSimulated { get; set; }

        // Network Diagnostics (T2-A04 / TEST01 / TEST02)
        public double LastRttMs { get; set; }
        public double AvgRttMs { get; set; }
        public double JitterMs { get; set; }
        public long UdpRxPackets { get; set; }
        public long UdpLostPackets { get; set; }
        public double UdpLossPercent { get; set; }
    }

    /// <summary>
    /// Lease v1 JSON side-channel client over existing UDP 5001 socket.
    /// Wire-compatible with Pi film_lease.hpp and Android FilmSession.java.
    /// </summary>
    public sealed class FilmSessionClient : IDisposable
    {
        public const string RoleObserver = "OBSERVER";
        public const string RoleOperator = "OPERATOR";
        public const string RoleCamera = "CAMERA";

        private readonly Func<bool> _isTransportReady;
        private readonly Action<byte[]> _sendRawUdp;
        private readonly object _sync = new object();

        private readonly string _deviceId;
        private string _sessionId;
        private string _role = RoleObserver;
        private bool _strictLeaseEnabled = true;
        private string _hmacSecret = "";

        private bool _hasPiStatus;
        private string _ownerDevice = "";
        private string _ownerSession = "";
        private long _ttlMs;
        private bool _vehicleStopped;
        private bool _gimbalStopped;
        private string _actualMode = "IDLE";
        private string _requestedMode = "IDLE";
        private string _actualFraming = "CENTER";
        private string _requestedFraming = "CENTER";
        private bool _gameSirOverride;
        private string _reason = "Chưa kết nối Lease Pi";
        private string _lastAckText = "Chưa có lệnh Lease";
        private bool _lastAckOk = true;
        private string _lastRejectReason = "";
        private long _lastStatusAtMs;
        private long _lastStatusSeq;

        // LiDAR summary
        private bool _personFound;
        private bool _distanceValid;
        private float _distanceM;
        private string _distanceSource = "NONE";
        private string _lidarState = "OFF";
        private bool _lidarSimulated;

        // Pending transaction retry (4 attempts @ 500 ms with identical id)
        private string _pendingId;
        private string _pendingOp;
        private string _pendingValue;
        private byte[] _pendingWire;
        private int _pendingAttempts;
        private long _pendingNextAtMs;
        private long _pendingSentAtMs;

        // RTT / Jitter / Loss stats
        private long _lastHeartbeatSentMs;
        private double _lastRttMs;
        private double _avgRttMs;
        private double _jitterMs;
        private double _prevRttMs = -1;
        private long _udpRxPackets;
        private long _udpLostPackets;

        private readonly List<FilmEventEntry> _events = new List<FilmEventEntry>();
        private const int MaxEvents = 2000;

        private Timer _loopTimer;
        private bool _disposed;

        public event Action<FilmLeaseSnapshot> OnStateChanged;

        public FilmSessionClient(Func<bool> isTransportReady, Action<byte[]> sendRawUdp, string deviceIdOverride = null)
        {
            _isTransportReady = isTransportReady ?? throw new ArgumentNullException(nameof(isTransportReady));
            _sendRawUdp = sendRawUdp ?? throw new ArgumentNullException(nameof(sendRawUdp));
            _deviceId = string.IsNullOrWhiteSpace(deviceIdOverride) ? LoadOrCreateDeviceId() : SanitizeToken(deviceIdOverride);
            _sessionId = NewToken();

            _loopTimer = new Timer(_ => Tick(), null, 500, 100);
        }

        public string DeviceId => _deviceId;

        public bool StrictLeaseEnabled
        {
            get { lock (_sync) return _strictLeaseEnabled; }
            set
            {
                lock (_sync) _strictLeaseEnabled = value;
                LogEvent("ConfigChanged", "StrictLeaseEnabled=" + value);
                RaiseChanged();
            }
        }

        public string HmacSecret
        {
            get { lock (_sync) return _hmacSecret; }
            set { lock (_sync) _hmacSecret = value ?? ""; }
        }

        public string Role
        {
            get { lock (_sync) return _role; }
        }

        public void SetRole(string role)
        {
            if (role != RoleObserver && role != RoleOperator && role != RoleCamera) return;
            lock (_sync)
            {
                if (_role == role) return;
                _role = role;
                if (role == RoleCamera)
                {
                    _ownerDevice = "";
                    _ownerSession = "";
                    _ttlMs = 0;
                }
            }
            LogEvent("RoleChanged", "Role=" + role);
            SendHeartbeatNow();
            RaiseChanged();
        }

        public void OnTransportConnected(string endpointInfo)
        {
            lock (_sync)
            {
                _sessionId = NewToken();
                _hasPiStatus = false;
                _ownerDevice = "";
                _ownerSession = "";
                _ttlMs = 0;
                _lastStatusSeq = 0;
                _lastStatusAtMs = 0;
                _pendingId = null;
                _pendingWire = null;
                _udpRxPackets = 0;
                _udpLostPackets = 0;
                _prevRttMs = -1;
            }
            LogEvent("ClientConnected", $"Endpoint={endpointInfo} Device={_deviceId} Session={_sessionId}");
            SendHeartbeatNow();
            RaiseChanged();
        }

        public void OnTransportDisconnected(string reason)
        {
            lock (_sync)
            {
                _hasPiStatus = false;
                _ownerDevice = "";
                _ownerSession = "";
                _ttlMs = 0;
                _pendingId = null;
                _pendingWire = null;
                _reason = reason ?? "Disconnected";
            }
            LogEvent("ClientDisconnected", _reason);
            RaiseChanged();
        }

        public void RecordTelemetrySeqStats(int receivedIncrement, int lostIncrement)
        {
            lock (_sync)
            {
                _udpRxPackets += Math.Max(0, receivedIncrement);
                _udpLostPackets += Math.Max(0, lostIncrement);
            }
        }

        public void LogEvent(string eventType, string detail)
        {
            lock (_sync)
            {
                if (_events.Count >= MaxEvents) _events.RemoveAt(0);
                _events.Add(new FilmEventEntry
                {
                    TimestampUtc = DateTime.UtcNow,
                    EventType = eventType ?? "Info",
                    Detail = detail ?? ""
                });
            }
        }

        public List<FilmEventEntry> GetEventsSnapshot()
        {
            lock (_sync)
            {
                return _events.ToList();
            }
        }

        public void ExportEventsCsv(string filePath)
        {
            var list = GetEventsSnapshot();
            var sb = new StringBuilder();
            sb.AppendLine("TimestampUtc,EventType,Detail");
            foreach (var e in list)
            {
                string detail = (e.Detail ?? "").Replace("\"", "\"\"");
                sb.AppendLine($"{e.TimestampUtc:O},{e.EventType},\"{detail}\"");
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        public void ExportEventsJsonLines(string filePath)
        {
            var list = GetEventsSnapshot();
            var sb = new StringBuilder();
            foreach (var e in list)
            {
                string detail = (e.Detail ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
                sb.AppendLine($"{{\"ts\":\"{e.TimestampUtc:O}\",\"type\":\"{e.EventType}\",\"detail\":\"{detail}\"}}");
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        public bool IsOperatorOwner()
        {
            long now = NowMs();
            lock (_sync)
            {
                return _hasPiStatus &&
                       (now - _lastStatusAtMs) <= 2200 &&
                       _ownerDevice == _deviceId &&
                       _ownerSession == _sessionId &&
                       _ttlMs > 0;
            }
        }

        /// <summary>
        /// Returns true if this Windows client is authorized to send motion commands (drive/gimbal/mode).
        /// Note: STOP and E-Stop MUST NEVER be blocked by PermitsMotion().
        /// </summary>
        public bool PermitsMotion()
        {
            long now = NowMs();
            lock (_sync)
            {
                if (_role == RoleCamera) return false;
                if (!_strictLeaseEnabled) return _role != RoleObserver;
                if (_role == RoleObserver) return false;
                if (!_hasPiStatus || (now - _lastStatusAtMs) > 2200) return false;
                if (_gameSirOverride) return false;
                if (_actualMode == "SAFETY_STOP") return false;
                return _ownerDevice == _deviceId && _ownerSession == _sessionId && _ttlMs > 0;
            }
        }

        public void RequestLease()
        {
            lock (_sync)
            {
                if (_role == RoleCamera) _role = RoleObserver;
            }
            SendHeartbeatNow();
            EnqueueTransaction("REQUEST", "");
        }

        public void ReleaseLease()
        {
            EnqueueTransaction("RELEASE", "");
        }

        public void TransferLease(string targetDeviceId)
        {
            string clean = SanitizeToken(targetDeviceId);
            if (string.IsNullOrEmpty(clean))
            {
                lock (_sync)
                {
                    _lastAckOk = false;
                    _lastAckText = "Nhập Device ID đích hợp lệ (chỉ chữ/số/-/_)";
                }
                RaiseChanged();
                return;
            }
            EnqueueTransaction("TRANSFER", clean);
        }

        public void SetCinematicMode(string mode)
        {
            string m = (mode ?? "").Trim().ToUpperInvariant();
            if (m != "IDLE" && m != "GIMBAL_ONLY" && m != "FOLLOW" && m != "ORBIT_360") return;
            lock (_sync) { _requestedMode = m; }
            EnqueueTransaction("MODE", m);
            RaiseChanged();
        }

        public void SetFramingPreset(string framing)
        {
            string f = (framing ?? "").Trim().ToUpperInvariant();
            if (f != "CENTER" && f != "LEFT" && f != "RIGHT") return;
            lock (_sync) { _requestedFraming = f; }
            EnqueueTransaction("FRAMING", f);
            RaiseChanged();
        }

        public void SetSimulatedLidar(bool enabled, bool personFound, bool distanceValid, float distanceM, string lidarState)
        {
            lock (_sync)
            {
                _lidarSimulated = enabled;
                _personFound = personFound;
                _distanceValid = distanceValid;
                _distanceM = distanceValid ? distanceM : 0f;
                _distanceSource = enabled ? "SIM" : "NONE";
                _lidarState = enabled ? (lidarState ?? "OK") : "OFF";
            }
            RaiseChanged();
        }

        private void EnqueueTransaction(string op, string value)
        {
            if (!_isTransportReady())
            {
                lock (_sync)
                {
                    _lastAckOk = false;
                    _lastAckText = $"Chưa kết nối UDP 5001 ({op})";
                }
                LogEvent("CommandRejected", $"{op}:{value} — Transport disconnected");
                RaiseChanged();
                return;
            }

            byte[] wire;
            long now = NowMs();
            lock (_sync)
            {
                string id = NewToken();
                string sendRole = (_role == RoleOperator && IsOwnerUnlocked()) ? RoleOperator : (_role == RoleCamera ? RoleCamera : RoleObserver);
                string json = BuildFlatJson(_deviceId, _sessionId, sendRole, op, id, value ?? "", _hmacSecret);
                wire = Encoding.UTF8.GetBytes(json);
                _pendingId = id;
                _pendingOp = op;
                _pendingValue = value ?? "";
                _pendingWire = wire;
                _pendingAttempts = 1;
                _pendingSentAtMs = now;
                _pendingNextAtMs = now + 500;
                _lastAckOk = true;
                _lastAckText = $"Đang gửi {op} {(string.IsNullOrEmpty(value) ? "" : value)}...";
            }
            _sendRawUdp(wire);
            RaiseChanged();
        }

        private bool IsOwnerUnlocked()
        {
            return _hasPiStatus && _ownerDevice == _deviceId && _ownerSession == _sessionId && _ttlMs > 0;
        }

        public void SendHeartbeatNow()
        {
            if (!_isTransportReady()) return;
            byte[] wire;
            long now = NowMs();
            lock (_sync)
            {
                string effRole = _role;
                if (effRole == RoleOperator && !IsOwnerUnlocked())
                {
                    effRole = RoleObserver;
                }
                string json = BuildFlatJson(_deviceId, _sessionId, effRole, "HEARTBEAT", "", "", _hmacSecret);
                wire = Encoding.UTF8.GetBytes(json);
                _lastHeartbeatSentMs = now;
            }
            _sendRawUdp(wire);
        }

        private long _lastHeartbeatTickMs;

        private void Tick()
        {
            if (_disposed) return;
            if (!_isTransportReady()) return;

            long now = NowMs();
            byte[] hbWire = null;
            byte[] retryWire = null;
            bool changed = false;

            lock (_sync)
            {
                // Expire local status if Pi silent > 2200ms
                if (_hasPiStatus && _lastStatusAtMs > 0 && (now - _lastStatusAtMs) > 2200)
                {
                    bool wasOwner = _ownerDevice == _deviceId && _ownerSession == _sessionId && _ttlMs > 0;
                    _ttlMs = 0;
                    if (wasOwner)
                    {
                        _ownerDevice = "";
                        _ownerSession = "";
                        _reason = "Lease heartbeat timeout (>2.2s)";
                        LogEvent("TimeoutReconnect", _reason);
                        changed = true;
                    }
                }

                // Heartbeat every 500 ms
                if (now - _lastHeartbeatTickMs >= 500)
                {
                    _lastHeartbeatTickMs = now;
                    string effRole = _role;
                    if (effRole == RoleOperator && !IsOwnerUnlocked()) effRole = RoleObserver;
                    string json = BuildFlatJson(_deviceId, _sessionId, effRole, "HEARTBEAT", "", "", _hmacSecret);
                    hbWire = Encoding.UTF8.GetBytes(json);
                    _lastHeartbeatSentMs = now;
                }

                // Pending transaction retry (max 4 sends total, every 500ms)
                if (_pendingWire != null && now >= _pendingNextAtMs)
                {
                    if (_pendingAttempts < 4)
                    {
                        _pendingAttempts++;
                        _pendingNextAtMs = now + 500;
                        retryWire = _pendingWire;
                    }
                    else
                    {
                        string failedOp = _pendingOp;
                        _pendingId = null;
                        _pendingWire = null;
                        _lastAckOk = false;
                        _lastAckText = $"Timeout {failedOp} (4 lần gửi không nhận ACK)";
                        LogEvent("NetworkError", _lastAckText);
                        changed = true;
                    }
                }
            }

            if (hbWire != null) _sendRawUdp(hbWire);
            if (retryWire != null) _sendRawUdp(retryWire);
            if (changed) RaiseChanged();
        }

        public bool OnJsonPacket(byte[] data)
        {
            if (data == null || data.Length < 2 || data[0] != (byte)'{') return false;
            string text;
            try { text = Encoding.UTF8.GetString(data); }
            catch { return false; }

            var fields = ParseFlatJson(text);
            if (fields == null) return false;
            if (!fields.TryGetValue("film", out string filmVer) || filmVer != "1") return false;
            if (!fields.TryGetValue("op", out string op)) return false;

            long now = NowMs();
            bool changed = false;

            lock (_sync)
            {
                if (fields.TryGetValue("session", out string sess) && !string.IsNullOrEmpty(sess) && sess != _sessionId)
                {
                    return true; // Stale session response ignored
                }

                if (op == "STATUS")
                {
                    long seq = ParseLong(fields, "seq", 0);
                    if (seq > 0 && seq < _lastStatusSeq) return true;
                    _lastStatusSeq = seq;

                    if (_lastHeartbeatSentMs > 0)
                    {
                        double rtt = Math.Max(0.1, now - _lastHeartbeatSentMs);
                        if (rtt < 2000)
                        {
                            _lastRttMs = rtt;
                            _avgRttMs = (_avgRttMs <= 0) ? rtt : (_avgRttMs * 0.8 + rtt * 0.2);
                            if (_prevRttMs >= 0)
                            {
                                double d = Math.Abs(rtt - _prevRttMs);
                                _jitterMs += (d - _jitterMs) / 16.0;
                            }
                            _prevRttMs = rtt;
                        }
                    }

                    bool prevOwner = IsOwnerUnlocked();
                    _hasPiStatus = true;
                    _lastStatusAtMs = now;
                    _ownerDevice = GetStr(fields, "owner", "");
                    _ownerSession = GetStr(fields, "owner_session", "");
                    _ttlMs = ParseLong(fields, "ttl_ms", 0);
                    _vehicleStopped = ParseBool(fields, "vehicle_stopped", false);
                    _gimbalStopped = ParseBool(fields, "gimbal_stopped", false);
                    _actualMode = GetStr(fields, "mode", _actualMode);
                    _requestedMode = GetStr(fields, "requested_mode", _requestedMode);
                    _actualFraming = GetStr(fields, "framing", _actualFraming);
                    _requestedFraming = GetStr(fields, "requested_framing", _requestedFraming);
                    _gameSirOverride = ParseBool(fields, "gamesir_override", false);
                    _reason = GetStr(fields, "reason", "");

                    if (fields.ContainsKey("lidar_state"))
                    {
                        _personFound = ParseBool(fields, "person_found", false);
                        _distanceValid = ParseBool(fields, "distance_valid", false);
                        _distanceM = ParseFloat(fields, "distance_m", 0f);
                        _distanceSource = GetStr(fields, "distance_source", "NONE");
                        _lidarState = GetStr(fields, "lidar_state", "OFF");
                        _lidarSimulated = ParseBool(fields, "lidar_simulated", false);
                    }

                    bool nowOwner = IsOwnerUnlocked();
                    if (nowOwner) _role = RoleOperator;
                    else if (prevOwner && _role == RoleOperator) _role = RoleObserver;

                    if (!prevOwner && nowOwner) LogEvent("OperatorGranted", $"Owner={_ownerDevice} Session={_ownerSession}");
                    else if (prevOwner && !nowOwner) LogEvent("OperatorRevoked", $"Reason={_reason}");
                    changed = true;
                }
                else if (op == "ACK")
                {
                    string id = GetStr(fields, "id", "");
                    bool accepted = ParseBool(fields, "accepted", false);
                    string why = GetStr(fields, "reason", "");
                    if (_pendingId != null && _pendingId == id)
                    {
                        string finishedOp = _pendingOp;
                        string finishedVal = _pendingValue;
                        _pendingId = null;
                        _pendingWire = null;
                        _lastAckOk = accepted;
                        _lastAckText = $"{finishedOp} {(accepted ? "OK" : "TỪ CHỐI")}: {why}";
                        if (accepted && finishedOp == "REQUEST") _role = RoleOperator;
                        if (accepted && (finishedOp == "RELEASE" || finishedOp == "TRANSFER")) _role = RoleObserver;
                        LogEvent(accepted ? "CommandAccepted" : "CommandRejected", $"{finishedOp}({finishedVal}) -> {why}");
                        changed = true;
                    }
                }
                else if (op == "REJECT")
                {
                    string why = GetStr(fields, "reason", "Command rejected by Pi");
                    _lastRejectReason = why;
                    _lastAckOk = false;
                    _lastAckText = "Pi từ chối: " + why;
                    LogEvent("CommandRejected", why);
                    changed = true;
                }
            }

            if (changed) RaiseChanged();
            return true;
        }

        public FilmLeaseSnapshot GetSnapshot()
        {
            long now = NowMs();
            lock (_sync)
            {
                bool fresh = _hasPiStatus && (now - _lastStatusAtMs) <= 2200;
                long total = _udpRxPackets + _udpLostPackets;
                double lossPct = total > 0 ? (100.0 * _udpLostPackets / total) : 0.0;
                return new FilmLeaseSnapshot
                {
                    DeviceId = _deviceId,
                    SessionId = _sessionId,
                    Role = _role,
                    StrictLeaseEnabled = _strictLeaseEnabled,
                    HasPiStatus = fresh,
                    IsOwner = fresh && _ownerDevice == _deviceId && _ownerSession == _sessionId && _ttlMs > 0,
                    OwnerDevice = fresh ? _ownerDevice : "",
                    OwnerSession = fresh ? _ownerSession : "",
                    TtlMs = fresh ? _ttlMs : 0,
                    VehicleStopped = fresh && _vehicleStopped,
                    GimbalStopped = fresh && _gimbalStopped,
                    ActualMode = fresh ? _actualMode : "IDLE",
                    RequestedMode = _requestedMode,
                    ActualFraming = fresh ? _actualFraming : _actualFraming,
                    RequestedFraming = _requestedFraming,
                    GameSirOverride = fresh && _gameSirOverride,
                    Reason = _reason,
                    LastAckText = _lastAckText,
                    LastAckOk = _lastAckOk,
                    LastRejectReason = _lastRejectReason,
                    LastStatusAtMs = _lastStatusAtMs,
                    PersonFound = _personFound,
                    DistanceValid = _distanceValid,
                    DistanceM = _distanceM,
                    DistanceSource = _distanceSource,
                    LidarState = _lidarState,
                    LidarSimulated = _lidarSimulated,
                    LastRttMs = _lastRttMs,
                    AvgRttMs = _avgRttMs,
                    JitterMs = _jitterMs,
                    UdpRxPackets = _udpRxPackets,
                    UdpLostPackets = _udpLostPackets,
                    UdpLossPercent = lossPct
                };
            }
        }

        private void RaiseChanged()
        {
            var handler = OnStateChanged;
            if (handler != null) handler(GetSnapshot());
        }

        public static string ComputeHmacSha256Hex16(string secret, string canonical)
        {
            if (string.IsNullOrEmpty(secret)) return "";
            using (var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
            {
                byte[] mac = hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical ?? ""));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++) sb.Append(mac[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string BuildFlatJson(string device, string session, string role, string op, string id, string value, string hmacSecret = "")
        {
            string d = SanitizeToken(device), s = SanitizeToken(session), r = SanitizeToken(role),
                   o = SanitizeToken(op), tid = SanitizeToken(id), v = SanitizeToken(value);
            var sb = new StringBuilder(220);
            sb.Append("{\"film\":1,\"device\":\"").Append(d)
              .Append("\",\"session\":\"").Append(s)
              .Append("\",\"role\":\"").Append(r)
              .Append("\",\"op\":\"").Append(o).Append('"');
            if (!string.IsNullOrEmpty(tid))
                sb.Append(",\"id\":\"").Append(tid).Append('"');
            if (!string.IsNullOrEmpty(v))
                sb.Append(",\"value\":\"").Append(v).Append('"');
            if (!string.IsNullOrEmpty(hmacSecret))
            {
                string canon = d + "|" + s + "|" + r + "|" + o + "|" + tid + "|" + v;
                sb.Append(",\"mac\":\"").Append(ComputeHmacSha256Hex16(hmacSecret, canon)).Append('"');
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static Dictionary<string, string> ParseFlatJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int i = 0;
            int n = json.Length;
            void SkipWs() { while (i < n && char.IsWhiteSpace(json[i])) i++; }

            SkipWs();
            if (i >= n || json[i] != '{') return null;
            i++;

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            SkipWs();
            if (i < n && json[i] == '}') return map;

            while (i < n)
            {
                SkipWs();
                string key = ReadJsonString(json, ref i);
                if (key == null) return null;
                SkipWs();
                if (i >= n || json[i] != ':') return null;
                i++;
                SkipWs();
                if (i >= n) return null;

                string val;
                if (json[i] == '"')
                {
                    val = ReadJsonString(json, ref i);
                    if (val == null) return null;
                }
                else
                {
                    int start = i;
                    while (i < n && json[i] != ',' && json[i] != '}' && !char.IsWhiteSpace(json[i])) i++;
                    val = json.Substring(start, i - start);
                }
                map[key] = val;
                SkipWs();
                if (i < n && json[i] == ',') { i++; continue; }
                if (i < n && json[i] == '}') { i++; break; }
                return null;
            }
            return map;
        }

        private static string ReadJsonString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char esc = s[i++];
                    if (esc == '"' || esc == '\\' || esc == '/') sb.Append(esc);
                    else if (esc == 'n') sb.Append('\n');
                    else if (esc == 'r') sb.Append('\r');
                    else if (esc == 't') sb.Append('\t');
                    else sb.Append(esc);
                }
                else sb.Append(c);
            }
            return null;
        }

        private static string GetStr(Dictionary<string, string> d, string k, string def) =>
            d.TryGetValue(k, out string v) ? v : def;

        private static long ParseLong(Dictionary<string, string> d, string k, long def) =>
            d.TryGetValue(k, out string v) && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long r) ? r : def;

        private static float ParseFloat(Dictionary<string, string> d, string k, float def) =>
            d.TryGetValue(k, out string v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float r) ? r : def;

        private static bool ParseBool(Dictionary<string, string> d, string k, bool def) =>
            d.TryGetValue(k, out string v) ? string.Equals(v, "true", StringComparison.OrdinalIgnoreCase) : def;

        public static string SanitizeToken(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(Math.Min(raw.Length, 80));
            foreach (char c in raw)
            {
                if ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '-' || c == '_')
                {
                    sb.Append(c);
                    if (sb.Length >= 80) break;
                }
            }
            return sb.ToString();
        }

        private static string NewToken() => Guid.NewGuid().ToString("N").Substring(0, 16);

        private static string LoadOrCreateDeviceId()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FilmBotCache");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "device_id.txt");
                if (File.Exists(path))
                {
                    string existing = SanitizeToken(File.ReadAllText(path).Trim());
                    if (!string.IsNullOrEmpty(existing)) return existing;
                }
                string created = "PC-" + SanitizeToken(Environment.MachineName) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                File.WriteAllText(path, created);
                return created;
            }
            catch
            {
                return "PC-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            }
        }

        private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public void Dispose()
        {
            _disposed = true;
            _loopTimer?.Dispose();
            _loopTimer = null;
        }
    }
}
