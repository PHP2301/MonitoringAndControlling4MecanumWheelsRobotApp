package com.robotcamera.app;

import android.content.SharedPreferences;
import android.os.Environment;
import android.os.SystemClock;
import android.text.InputType;
import android.widget.EditText;
import android.widget.TextView;
import org.json.JSONObject;
import java.io.File;
import java.io.FileOutputStream;
import java.nio.charset.StandardCharsets;
import java.text.SimpleDateFormat;
import java.util.ArrayDeque;
import java.util.Date;
import java.util.Locale;
import java.util.UUID;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

/** Optional v1 side channel on the same socket. Never infer a grant from a button or ACK. */
final class FilmSession implements RobotUdpManager.ControlGuard {
    final MainActivity act;
    final RobotUdpManager udp;
    final SharedPreferences prefs;
    final String device;
    volatile String session, owner, reason, actual, requested, transfer, pending;
    volatile String hmacSecret = "";
    volatile boolean strict, foreground, blocked;
    private volatile long until, uiPulse;
    private long lastBeat, lastTry, sequence, requestDeadline;
    private int attempts;
    private String transaction, payload;
    private boolean lastAllowed, seeking;
    private volatile String ownerSession = "";

    // LiDAR C1M1 summary (T2-B01) & Network Diagnostics / TEST04 Event Logger (T2-A04)
    volatile boolean lidarPersonFound, lidarDistanceValid, lidarSimulated, gamesirOverride;
    volatile float lidarDistanceM;
    volatile String lidarSource = "NONE", lidarState = "OFF";
    volatile double lastRttMs = 0, avgRttMs = 0, jitterMs = 0;
    private double prevRttMs = -1;
    private long lastHeartbeatSentAtMs = 0;
    private final ArrayDeque<String> eventLog = new ArrayDeque<>();

    synchronized void logEvent(String type, String detail) {
        String ts = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSSZ", Locale.US).format(new Date());
        if (eventLog.size() >= 1000) eventLog.removeFirst();
        String safe = detail == null ? "" : detail.replace("\"", "'").replace('\n', ' ');
        eventLog.addLast(ts + "," + type + ",\"" + safe + "\"");
    }

    synchronized String exportEventLogCsv() {
        try {
            File dir = act.getExternalFilesDir(Environment.DIRECTORY_DOCUMENTS);
            if (dir == null) dir = act.getFilesDir();
            if (!dir.exists()) dir.mkdirs();
            String name = "filmbot_events_" + new SimpleDateFormat("yyyyMMdd_HHmmss", Locale.US).format(new Date()) + ".csv";
            File out = new File(dir, name);
            StringBuilder sb = new StringBuilder("Timestamp,EventType,Detail\n");
            for (String line : eventLog) sb.append(line).append('\n');
            try (FileOutputStream fos = new FileOutputStream(out)) {
                fos.write(sb.toString().getBytes(StandardCharsets.UTF_8));
            }
            return out.getAbsolutePath();
        } catch (Exception e) {
            return null;
        }
    }

    FilmSession(MainActivity a) {
        act = a;
        udp = a.udpManager;
        prefs = a.getSharedPreferences("film_session", 0);
        device = prefs.getString("device", UUID.randomUUID().toString());
        prefs.edit().putString("device", device).apply();
        strict = prefs.getBoolean("strict", false);
        hmacSecret = prefs.getString("hmac_secret", "");
        reset();
        udp.guard = this;
    }

    public synchronized void reset() {
        session = UUID.randomUUID().toString();
        owner = reason = actual = requested = transfer = pending = "";
        lastBeat = until = 0;
        sequence = -1;
        lastAllowed = seeking = false;
        ownerSession = "";
    }

    private final Runnable pulse = new Runnable() {
        public void run() {
            if (!foreground) return;
            uiPulse = SystemClock.elapsedRealtime();
            act.uiHandler.postDelayed(this, 150);
        }
    };

    synchronized void visible(boolean value) {
        act.uiHandler.removeCallbacks(pulse);
        foreground = value;
        if (value) pulse.run();
        else if (udp.isConnected && (seeking || udp.isActivelyDriving() || udp.isGimbalVelocityActive()
                || act.autoFollowManager.isDrivingPermitted() || until > 0)) halt("Ứng dụng mất tiêu điểm");
    }

    boolean link() {
        long now = System.currentTimeMillis();
        return udp.isUdpLinkAlive(now);
    }

    public boolean permits() {
        long now = SystemClock.elapsedRealtime();
        RobotUdpManager.BleStatus ble = udp.getLatestBleStatus();
        return foreground && now - uiPulse < 900 && !blocked && link()
                && act.currentRole == MainActivity.AppRole.CONTROLLER
                && (ble == null || !ble.emergencyStop)
                && (!strict || (now < until && device.equals(owner) && transfer.isEmpty()));
    }

    synchronized void halt(String why) {
        blocked = true;
        seeking = false;
        lastAllowed = false;
        reason = why;
        pending = requested = "";
        until = 0;
        udp.stopGimbalMotion();
        udp.emergencyStop();
        udp.stopMotors();
        act.runOnUiThread(() -> {
            act.panels.releaseHold();
            act.filmController.input.cancel();
            act.filmController.stopAuto();
            MainActivityGamepad.cancelMotion(act);
        });
    }

    private boolean controller() { return act.currentRole == MainActivity.AppRole.CONTROLLER; }

    public synchronized void tick() {
        long now = SystemClock.elapsedRealtime();
        if (seeking && (now >= requestDeadline || !link() || !foreground
                || udp.permissionMode == RobotUdpManager.ControlPermission.VIEWER)) {
            seeking = false;
            pending = "";
            reason = "Chưa được cấp quyền · Xin lại khi có tín hiệu";
        }
        boolean allowed = udp.permitsMotion();
        if (!allowed && ((lastAllowed && foreground && controller() && udp.permissionMode != RobotUdpManager.ControlPermission.VIEWER) || udp.isActivelyDriving() || udp.isGimbalVelocityActive()
                || udp.stateRun == 0x0D || until > 0 && now >= until)) {
            halt("Mất quyền hoặc tín hiệu. Kiểm tra xe trước khi mở lại.");
        }
        lastAllowed = allowed;
        if (!udp.isConnected) return;
        if (!link() && foreground && now - lastBeat >= 500) {
            udp.sendRawPacket(new byte[]{(byte)0xaa,(byte)0xff,0,0,0x55});
            if (!strict) lastBeat = now;
        }
        if (!strict || !foreground) return;
        if (now - lastBeat >= 500) {
            lastBeat = now;
            lastHeartbeatSentAtMs = now;
            send("HEARTBEAT", "", "");
        }
        if (!pending.isEmpty() && now - lastTry >= 500) {
            if (attempts >= 4) {
                if ("REQUEST".equals(pending)) seeking = false;
                reason = "Không nhận ACK · " + pending;
                pending = "";
                return;
            }
            lastTry = now;
            attempts++;
            send(pending, transaction, payload);
        }
    }

    static String computeHmacSha256Hex16(String secret, String canonical) {
        if (secret == null || secret.isEmpty()) return "";
        try {
            Mac mac = Mac.getInstance("HmacSHA256");
            mac.init(new SecretKeySpec(secret.getBytes(StandardCharsets.UTF_8), "HmacSHA256"));
            byte[] raw = mac.doFinal((canonical == null ? "" : canonical).getBytes(StandardCharsets.UTF_8));
            StringBuilder sb = new StringBuilder(16);
            for (int i = 0; i < 8; i++) sb.append(String.format(Locale.US, "%02x", raw[i] & 0xFF));
            return sb.toString();
        } catch (Exception e) {
            return "";
        }
    }

    private void send(String operation, String id, String data) {
        try {
            String roleStr = !controller() ? "CAMERA" : udp.permitsMotion() ? "OPERATOR" : "OBSERVER";
            String tid = id == null ? "" : id;
            String val = data == null ? "" : data;
            JSONObject o = new JSONObject().put("film", 1).put("device", device).put("session", session)
                    .put("role", roleStr)
                    .put("op", operation).put("id", tid).put("value", val);
            if (hmacSecret != null && !hmacSecret.isEmpty()) {
                String canon = device + "|" + session + "|" + roleStr + "|" + operation + "|" + tid + "|" + val;
                o.put("mac", computeHmacSha256Hex16(hmacSecret, canon));
            }
            udp.sendRawPacket(o.toString().getBytes(StandardCharsets.UTF_8));
        } catch (Exception error) { reason = "Không gửi được giao dịch"; }
    }

    synchronized void submit(String op, String value) {
        if (!strict || !foreground || !controller() || !udp.isConnected || !pending.isEmpty()) return;
        if (op.equals("TRANSFER") || op.equals("RELEASE")) {
            if (!udp.permitsMotion()) return;
            halt("Chờ Pi xác nhận xe và gimbal dừng");
            transfer = op;
        } else if (op.equals("REQUEST")) {
            if (!transfer.isEmpty() || !link()) return;
            blocked = false;
            seeking = true;
            requestDeadline = SystemClock.elapsedRealtime()+3000;
            reason = "Chờ Pi cấp quyền";
        } else {
            if (!udp.permitsMotion()) return;
            requested = value;
        }
        transaction = UUID.randomUUID().toString();
        payload = value;
        attempts = 0;
        lastTry = 0;
        pending = op;
    }

    public synchronized void receive(byte[] bytes, int length) {
        if (!strict) return;
        try {
            JSONObject o = new JSONObject(new String(bytes, 0, length, StandardCharsets.UTF_8));
            if (o.optInt("film") != 1 || !session.equals(o.optString("session"))) return;
            if ("REJECT".equals(o.optString("op"))) {
                String why = o.optString("reason", "Pi từ chối lệnh");
                reason = "Pi từ chối: " + why;
                logEvent("CommandRejected", why);
                return;
            }
            if ("ACK".equals(o.optString("op"))) {
                if (!pending.isEmpty() && transaction.equals(o.optString("id"))) {
                    if (!o.optBoolean("accepted",true)) {
                        if ("REQUEST".equals(pending)) seeking=false;
                        requested="";
                        reason=o.optString("reason","Pi từ chối");
                        logEvent("CommandRejected", pending + ": " + reason);
                    } else {
                        reason = o.optString("reason", "Pi nhận lệnh · Chờ trạng thái");
                        logEvent("CommandAccepted", pending + ": " + reason);
                    }
                    pending = "";
                }
                return;
            }
            if (!"STATUS".equals(o.optString("op")) || o.getLong("seq") <= sequence) return;
            long nowRx = SystemClock.elapsedRealtime();
            if (lastHeartbeatSentAtMs > 0) {
                double rtt = Math.max(0.1, nowRx - lastHeartbeatSentAtMs);
                if (rtt < 2000) {
                    lastRttMs = rtt;
                    avgRttMs = avgRttMs <= 0 ? rtt : (avgRttMs * 0.8 + rtt * 0.2);
                    if (prevRttMs >= 0) jitterMs += (Math.abs(rtt - prevRttMs) - jitterMs) / 16.0;
                    prevRttMs = rtt;
                }
            }
            if (o.has("lidar_state")) {
                lidarPersonFound = o.optBoolean("person_found", false);
                lidarDistanceValid = o.optBoolean("distance_valid", false);
                lidarDistanceM = lidarDistanceValid ? (float) o.optDouble("distance_m", 0.0) : 0f;
                lidarSource = o.optString("distance_source", "NONE");
                lidarState = o.optString("lidar_state", "OFF");
                lidarSimulated = o.optBoolean("lidar_simulated", false);
            }
            gamesirOverride = o.optBoolean("gamesir_override", false);
            String holder = o.getString("owner");
            int ttl = o.getInt("ttl_ms");
            sequence = o.getLong("seq");
            long now=SystemClock.elapsedRealtime();
            if (until>0 && now>=until) halt("Quyền lái đã hết hạn");
            if (seeking && now>=requestDeadline) seeking=false;
            boolean had = until > 0;
            owner = holder;
            ownerSession = o.optString("owner_session");
            actual = o.optString("mode", "—") + " · " + o.optString("framing", "—");
            if (!blocked && !o.optString("reason").isEmpty()) reason = o.optString("reason");
            if (requested.equals(o.optString("mode")) || requested.equals(o.optString("framing"))) requested="";
            if (o.optBoolean("vehicle_stopped") && o.optBoolean("gimbal_stopped")
                    && !device.equals(holder) && !transfer.isEmpty()) {
                transfer = "";
                reason = "Pi xác nhận xe và gimbal đã dừng";
            }
            boolean safety = "SAFETY_STOP".equals(o.optString("mode"));
            until = foreground && link() && controller() && (seeking || had) && session.equals(ownerSession)
                    && udp.permissionMode != RobotUdpManager.ControlPermission.VIEWER && !blocked && transfer.isEmpty() && !safety && device.equals(owner)
                    && ttl > 0 ? SystemClock.elapsedRealtime() + Math.min(2000,ttl) : 0;
            if (until > 0) {
                if (seeking) reason = "Pi đã cấp quyền";
                seeking = false;
            }
            if ((had && until == 0) || (safety && !blocked && controller()))
                halt(reason.isEmpty() ? "Pi đã thu hồi quyền" : reason);
        } catch (Exception ignored) { /* Incomplete messages cannot renew a lease. */ }
    }

    void connection(FilmPanels p) {
        p.section("Quyền do Pi cấp");
        TextView status = p.status();
        p.watch(() -> FilmUi.update(status, (strict ? "Chủ quyền lái · " + (owner.isEmpty() ? "—" : owner)
                + "\nPhiên giữ quyền · " + ownerSession + "\nID máy · " + device : "UDP cũ · Không xác nhận được độc quyền")
                + (reason.isEmpty() ? "" : "\n" + reason), udp.permitsMotion() ? FilmUi.GREEN : FilmUi.GOLD));
        if (!strict) {
            p.options(p.command("Mở lại sau dừng", false, () -> blocked && link() && (udp.getLatestBleStatus()==null || !udp.getLatestBleStatus().emergencyStop), () -> {
                blocked = false;
                reason = "";
            }), p.command("Dùng Lease v1", false, () -> !udp.isActivelyDriving()
                    && !act.autoFollowManager.isDrivingPermitted(), () -> {
                strict = true;
                prefs.edit().putBoolean("strict", true).apply();
                reset();
                p.replace(FilmPanels.Page.CONNECTION);
            }));
            p.note("Chỉ bật Lease v1 nếu Pi hỗ trợ. Khi bật, không có xác nhận sẽ không lái được.");
            return;
        }
        p.options(p.command("Xin quyền", true, () -> !seeking && link() && !udp.permitsMotion() && transfer.isEmpty()
                && pending.isEmpty() && udp.permissionMode != RobotUdpManager.ControlPermission.VIEWER,
                () -> submit("REQUEST","")), p.command("Nhả quyền", false, udp::permitsMotion, () -> submit("RELEASE","")));
        EditText target = p.input("Device ID nhận quyền", "", InputType.TYPE_CLASS_TEXT);
        p.add(target,10);
        p.options(p.command("Chuyển quyền", false, udp::permitsMotion, () -> {
            String id = target.getText().toString().trim();
            if (id.isEmpty() || id.equals(device) || id.length() > 80) p.invalid(target,"Kiểm tra ID máy nhận");
            else submit("TRANSFER",id);
        }));
        p.options(p.command("Về UDP cũ khi đã ngắt kết nối",false, () -> !udp.isConnected, () -> {
            strict = false;
            prefs.edit().putBoolean("strict", false).apply();
            reset();
            p.replace(FilmPanels.Page.CONNECTION);
        }));
    }

    void cinematic(FilmPanels p) {
        p.section("Chế độ quay do Pi xác nhận");
        TextView state = p.status();
        p.watch(() -> FilmUi.update(state, !strict ? "Cần Pi hỗ trợ Lease v1" :
                "Thực tế · " + (link() ? actual : "Mất tín hiệu") + "\nYêu cầu · " + requested + "  " + pending
                        + "\n" + reason, FilmUi.GOLD));
        p.options(choice(p,"Nghỉ","IDLE"),choice(p,"Chỉ gimbal","GIMBAL_ONLY"));
        p.options(choice(p,"Bám","FOLLOW"),choice(p,"Quỹ đạo","ORBIT_360"));
        p.options(choice(p,"Trái ⅓","LEFT"),choice(p,"Giữa","CENTER"),choice(p,"Phải ⅓","RIGHT"));
        p.section("LiDAR C1M1 & Chẩn đoán mạng (T2-B01 / T2-A04)");
        TextView lidarView = p.status();
        p.watch(() -> {
            String distStr = lidarDistanceValid ? String.format(Locale.US, "%.2f m", lidarDistanceM) : "—";
            String simTag = lidarSimulated ? " [MÔ PHỎNG]" : "";
            String gsTag = gamesirOverride ? " · GameSir ưu tiên" : "";
            String txt = "LiDAR · person=" + (lidarPersonFound ? 1 : 0)
                    + " · valid=" + (lidarDistanceValid ? 1 : 0) + " (" + distStr + ") · " + lidarSource
                    + " · " + lidarState + simTag + gsTag
                    + String.format(Locale.US, "\nMạng · RTT %.1f ms (TB %.1f) · Jitter %.1f ms · Log %d dòng",
                    lastRttMs, avgRttMs, jitterMs, eventLog.size());
            int color = "SAFETY_STOP".equals(lidarState) ? FilmUi.RED
                    : ("LIDAR_SLOW".equals(lidarState) ? FilmUi.GOLD : FilmUi.GREEN);
            FilmUi.update(lidarView, txt, color);
        });
        p.options(p.command("Xuất Event Log (TEST04)", false, () -> true, () -> {
            String path = exportEventLogCsv();
            p.announce(path != null ? "Đã xuất: " + path : "Không xuất được Event Log", path == null);
        }));
    }

    private TextView choice(FilmPanels p, String label, String value) {
        boolean frame = value.equals("LEFT") || value.equals("RIGHT") || value.equals("CENTER");
        return p.command(label,false, () -> strict && udp.permitsMotion() && pending.isEmpty()
                && !udp.isActivelyDriving() && !act.autoFollowManager.isDrivingPermitted(),
                () -> submit(frame ? "FRAMING" : "MODE",value));
    }
}
