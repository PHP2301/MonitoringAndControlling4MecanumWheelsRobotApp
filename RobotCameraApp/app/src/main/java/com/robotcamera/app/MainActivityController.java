package com.robotcamera.app;

import android.content.Context;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.util.DisplayMetrics;
import android.util.Log;
import android.view.Gravity;
import android.view.View;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.RelativeLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.net.HttpURLConnection;
import java.net.URL;

/**
 * Vai trò THIẾT BỊ ĐIỀU KHIỂN:
 * - Bố cục Full-Screen FPV Cockpit (Video toàn màn hình + lớp phủ Joystick & các thanh Pill trắng nổi).
 */
public class MainActivityController {

    private static final String TAG = "MainActivityController";

    public static void startControllerRole(MainActivity act) {
        act.setRequestedOrientation(ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR);

        if (act.viewfinderOverlay != null) act.viewfinderOverlay.setVisibility(View.GONE);
        if (act.overlayContainer != null) act.overlayContainer.setVisibility(View.GONE);
        if (act.fpvHudOverlay != null) act.fpvHudOverlay.setVisibility(View.GONE);

        if (act.controlDashboardView != null) act.controlDashboardView.setVisibility(View.VISIBLE);
        if (act.controllerTopLeftBar != null) {
            act.controllerTopLeftBar.setVisibility(View.VISIBLE);
            act.controllerTopLeftBar.bringToFront();
        }

        // Tự động kết nối UDP tới Robot nếu chưa kết nối
        SharedPreferences prefs = act.getSharedPreferences("robot_app_prefs", Context.MODE_PRIVATE);
        String savedUdp = prefs.getString("pref_udp_ip_port", "192.168.2.93:5001");
        if (savedUdp == null) savedUdp = "192.168.2.93:5001";

        if (!act.udpManager.isConnected) {
            String[] parts = savedUdp.split(":");
            String ip = parts[0].trim();
            int port = 5001;
            if (parts.length > 1) {
                try {
                    port = Integer.parseInt(parts[1].trim());
                } catch (Exception ignored) {}
            }
            act.udpManager.connect(ip, port);
        } else {
            updateUdpUiState(act, true, "Đã kết nối UDP tới " + savedUdp);
        }
        if (act.etUdpAddress != null && act.etUdpAddress.getText().toString().isEmpty()) {
            act.etUdpAddress.setText(savedUdp);
        }

        // Mặc định vào chế độ nhận luồng FPV từ xa (REMOTE)
        String savedSource = prefs.getString("pref_controller_cam_source", "REMOTE");
        if ("LOCAL".equals(savedSource)) {
            switchToLocalCamMode(act);
        } else {
            switchToRemoteFpvMode(act, null);
        }
    }

    public static void switchToLocalCamMode(MainActivity act) {
        act.controllerCamSource = "LOCAL";
        act.getSharedPreferences("robot_app_prefs", Context.MODE_PRIVATE)
                .edit().putString("pref_controller_cam_source", "LOCAL").apply();

        if (act.remoteMjpegView != null) {
            act.remoteMjpegView.stopStream();
            act.remoteMjpegView.setVisibility(View.GONE);
        }

        if (act.previewView != null) act.previewView.setVisibility(View.VISIBLE);
        if (act.controllerLocalCamBar != null) {
            act.controllerLocalCamBar.setVisibility(View.VISIBLE);
            act.controllerLocalCamBar.bringToFront();
        }
        if (act.controllerTopLeftBar != null) {
            act.controllerTopLeftBar.setVisibility(View.VISIBLE);
            act.controllerTopLeftBar.bringToFront();
        }

        updateControllerLayoutDimensions(act);

        if (act.allPermissionsGranted()) {
            act.startCamera();
        } else {
            act.requestPermissions();
        }
        if (!act.isStreaming || act.mjpegServer == null || !act.mjpegServer.isAlive()) {
            act.startStreaming();
        }
        updateControllerLocalIpDisplay(act);
        Toast.makeText(act, "Đang dùng Camera máy & phát stream cổng 8080", Toast.LENGTH_SHORT).show();
    }

    public static void switchToRemoteFpvMode(MainActivity act, String targetIp) {
        act.controllerCamSource = "REMOTE";
        act.getSharedPreferences("robot_app_prefs", Context.MODE_PRIVATE)
                .edit().putString("pref_controller_cam_source", "REMOTE").apply();

        try {
            if (act.cameraProvider != null) act.cameraProvider.unbindAll();
            act.camera = null;
        } catch (Exception ignored) {}

        if (act.previewView != null) act.previewView.setVisibility(View.GONE);
        if (act.controllerLocalCamBar != null) {
            act.controllerLocalCamBar.setVisibility(View.GONE);
        }
        if (act.controllerTopLeftBar != null) {
            act.controllerTopLeftBar.setVisibility(View.VISIBLE);
            act.controllerTopLeftBar.bringToFront();
        }

        if (!act.isStreaming || act.mjpegServer == null || !act.mjpegServer.isAlive()) {
            act.startStreaming();
        }

        if (act.remoteMjpegView != null) {
            act.remoteMjpegView.setVisibility(View.VISIBLE);
            updateControllerLayoutDimensions(act);
            act.remoteMjpegView.startStream(targetIp);
        }
    }

    public static LinearLayout createControllerLocalCamBar(MainActivity act) {
        LinearLayout bar = new LinearLayout(act);
        bar.setId(View.generateViewId());
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);

        RelativeLayout.LayoutParams lp = new RelativeLayout.LayoutParams(
                RelativeLayout.LayoutParams.WRAP_CONTENT,
                RelativeLayout.LayoutParams.WRAP_CONTENT
        );
        lp.addRule(RelativeLayout.ALIGN_PARENT_TOP);
        lp.addRule(RelativeLayout.ALIGN_PARENT_END);
        lp.setMargins(0, MainActivityUiHelpers.dp(act, 10f), MainActivityUiHelpers.dp(act, 14f), 0);
        bar.setLayoutParams(lp);

        GradientDrawable bg = new GradientDrawable();
        bg.setShape(GradientDrawable.RECTANGLE);
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 26f));
        bg.setColor(Color.parseColor("#F5FFFFFF"));
        bg.setStroke(MainActivityUiHelpers.dp(act, 1f), Color.parseColor("#E2E8F0"));
        bar.setBackground(bg);
        bar.setElevation((float) MainActivityUiHelpers.dp(act, 6f));
        bar.setPadding(
                MainActivityUiHelpers.dp(act, 12f),
                MainActivityUiHelpers.dp(act, 5f),
                MainActivityUiHelpers.dp(act, 10f),
                MainActivityUiHelpers.dp(act, 5f)
        );
        bar.setVisibility(View.GONE);

        act.tvControllerLocalIp = new TextView(act);
        act.tvControllerLocalIp.setText("Camera IP: Đang lấy...");
        act.tvControllerLocalIp.setTextSize(10.5f);
        act.tvControllerLocalIp.setTypeface(Typeface.create(Typeface.MONOSPACE, Typeface.BOLD));
        act.tvControllerLocalIp.setTextColor(Color.parseColor("#0F172A"));
        act.tvControllerLocalIp.setPadding(0, 0, MainActivityUiHelpers.dp(act, 8f), 0);
        bar.addView(act.tvControllerLocalIp);

        TextView btnSwitchToFpv = new TextView(act);
        btnSwitchToFpv.setText("FPV từ xa");
        btnSwitchToFpv.setTextSize(10.5f);
        btnSwitchToFpv.setTypeface(Typeface.DEFAULT_BOLD);
        btnSwitchToFpv.setTextColor(Color.WHITE);
        btnSwitchToFpv.setGravity(Gravity.CENTER);

        GradientDrawable fpvBg = new GradientDrawable();
        fpvBg.setShape(GradientDrawable.RECTANGLE);
        fpvBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        fpvBg.setColor(Color.parseColor("#1D5CE5"));
        btnSwitchToFpv.setBackground(fpvBg);
        btnSwitchToFpv.setPadding(
                MainActivityUiHelpers.dp(act, 12f),
                MainActivityUiHelpers.dp(act, 5f),
                MainActivityUiHelpers.dp(act, 12f),
                MainActivityUiHelpers.dp(act, 5f)
        );
        btnSwitchToFpv.setOnClickListener(v -> switchToRemoteFpvMode(act, null));
        bar.addView(btnSwitchToFpv);

        View spacer = new View(act);
        spacer.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 6f), 1));
        bar.addView(spacer);

        TextView btnFlipCam = new TextView(act);
        btnFlipCam.setText("Đổi camera");
        btnFlipCam.setTextSize(10.5f);
        btnFlipCam.setTypeface(Typeface.DEFAULT_BOLD);
        btnFlipCam.setTextColor(Color.parseColor("#0F172A"));
        btnFlipCam.setGravity(Gravity.CENTER);

        GradientDrawable flipBg = new GradientDrawable();
        flipBg.setShape(GradientDrawable.RECTANGLE);
        flipBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        flipBg.setColor(Color.WHITE);
        flipBg.setStroke(MainActivityUiHelpers.dp(act, 1.2f), Color.parseColor("#CBD5E1"));
        btnFlipCam.setBackground(flipBg);
        btnFlipCam.setPadding(
                MainActivityUiHelpers.dp(act, 10f),
                MainActivityUiHelpers.dp(act, 5f),
                MainActivityUiHelpers.dp(act, 10f),
                MainActivityUiHelpers.dp(act, 5f)
        );
        btnFlipCam.setOnClickListener(v -> act.switchCamera());
        bar.addView(btnFlipCam);

        return bar;
    }

    public static LinearLayout createControllerTopLeftBar(MainActivity act) {
        LinearLayout bar = new LinearLayout(act);
        bar.setId(View.generateViewId());
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);

        RelativeLayout.LayoutParams lp = new RelativeLayout.LayoutParams(
                RelativeLayout.LayoutParams.WRAP_CONTENT,
                RelativeLayout.LayoutParams.WRAP_CONTENT
        );
        lp.addRule(RelativeLayout.ALIGN_PARENT_TOP);
        lp.addRule(RelativeLayout.ALIGN_PARENT_START);
        lp.setMargins(MainActivityUiHelpers.dp(act, 14f), MainActivityUiHelpers.dp(act, 10f), 0, 0);
        bar.setLayoutParams(lp);

        GradientDrawable bg = new GradientDrawable();
        bg.setShape(GradientDrawable.RECTANGLE);
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 26f));
        bg.setColor(Color.parseColor("#F5FFFFFF"));
        bg.setStroke(MainActivityUiHelpers.dp(act, 1f), Color.parseColor("#E2E8F0"));
        bar.setBackground(bg);
        bar.setElevation((float) MainActivityUiHelpers.dp(act, 6f));
        bar.setPadding(
                MainActivityUiHelpers.dp(act, 10f),
                MainActivityUiHelpers.dp(act, 6f),
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f)
        );
        bar.setVisibility(View.GONE);

        // 1. Nút Cài đặt
        TextView btnSettings = new TextView(act);
        btnSettings.setText("Cài đặt");
        btnSettings.setTextSize(10.5f);
        btnSettings.setTypeface(Typeface.DEFAULT_BOLD);
        btnSettings.setTextColor(Color.parseColor("#0F172A"));
        btnSettings.setGravity(Gravity.CENTER);
        btnSettings.setSingleLine(true);

        GradientDrawable setBg = new GradientDrawable();
        setBg.setShape(GradientDrawable.RECTANGLE);
        setBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        setBg.setColor(Color.WHITE);
        setBg.setStroke(MainActivityUiHelpers.dp(act, 1.2f), Color.parseColor("#CBD5E1"));
        btnSettings.setBackground(setBg);
        btnSettings.setPadding(
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f),
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f)
        );
        btnSettings.setOnClickListener(v -> {
            if (act.controlDashboardView != null) {
                act.controlDashboardView.showParametersBottomSheet();
            }
        });
        bar.addView(btnSettings);

        View sp1 = new View(act);
        sp1.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 6f), 1));
        bar.addView(sp1);

        // 2. Nút Chọn vai trò thiết bị
        TextView btnRole = new TextView(act);
        btnRole.setText("Vai trò");
        btnRole.setTextSize(10.5f);
        btnRole.setTypeface(Typeface.DEFAULT_BOLD);
        btnRole.setTextColor(Color.parseColor("#0F172A"));
        btnRole.setGravity(Gravity.CENTER);
        btnRole.setSingleLine(true);

        GradientDrawable roleBg = new GradientDrawable();
        roleBg.setShape(GradientDrawable.RECTANGLE);
        roleBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        roleBg.setColor(Color.WHITE);
        roleBg.setStroke(MainActivityUiHelpers.dp(act, 1.2f), Color.parseColor("#CBD5E1"));
        btnRole.setBackground(roleBg);
        btnRole.setPadding(
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f),
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f)
        );
        btnRole.setOnClickListener(v -> act.showRoleSelection());
        bar.addView(btnRole);

        View sp2 = new View(act);
        sp2.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 10f), 1));
        bar.addView(sp2);

        // 3. Cụm điều khiển IP UDP của Robot
        TextView tvUdpLabel = new TextView(act);
        tvUdpLabel.setText("UDP");
        tvUdpLabel.setTextSize(10.5f);
        tvUdpLabel.setTextColor(Color.parseColor("#475569"));
        tvUdpLabel.setSingleLine(true);
        tvUdpLabel.setPadding(0, 0, MainActivityUiHelpers.dp(act, 6f), 0);
        // (Nhãn UDP gộp vào chip kết nối)

        SharedPreferences prefs = act.getSharedPreferences("robot_app_prefs", Context.MODE_PRIVATE);
        String savedUdp = prefs.getString("pref_udp_ip_port", "192.168.2.93:5001");
        if (savedUdp == null) savedUdp = "192.168.2.93:5001";

        act.etUdpAddress = new EditText(act);
        act.etUdpAddress.setText(savedUdp);
        act.etUdpAddress.setTextSize(10.5f);
        act.etUdpAddress.setTypeface(Typeface.create(Typeface.MONOSPACE, Typeface.BOLD));
        act.etUdpAddress.setTextColor(Color.parseColor("#0F172A"));

        GradientDrawable ipEtBg = new GradientDrawable();
        ipEtBg.setShape(GradientDrawable.RECTANGLE);
        ipEtBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        ipEtBg.setColor(Color.parseColor("#F1F5F9"));
        ipEtBg.setStroke(MainActivityUiHelpers.dp(act, 1f), Color.parseColor("#CBD5E1"));
        act.etUdpAddress.setBackground(ipEtBg);
        act.etUdpAddress.setPadding(
                MainActivityUiHelpers.dp(act, 12f),
                MainActivityUiHelpers.dp(act, 2f),
                MainActivityUiHelpers.dp(act, 12f),
                MainActivityUiHelpers.dp(act, 2f)
        );
        act.etUdpAddress.setLayoutParams(new LinearLayout.LayoutParams(
                MainActivityUiHelpers.dp(act, 136f),
                MainActivityUiHelpers.dp(act, 30f)
        ));
        act.etUdpAddress.setSingleLine(true);
        act.etUdpAddress.setGravity(Gravity.CENTER_VERTICAL);
        // IP:Port chỉnh trong panel riêng (showConnectionPanel); EditText giữ làm model

        View sp3 = new View(act);
        sp3.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 6f), 1));
        bar.addView(sp3);

        act.btnConnectUdp = new TextView(act);
        act.btnConnectUdp.setText("Nối");
        act.btnConnectUdp.setTextSize(10.5f);
        act.btnConnectUdp.setTypeface(Typeface.DEFAULT_BOLD);
        act.btnConnectUdp.setTextColor(Color.WHITE);
        act.btnConnectUdp.setGravity(Gravity.CENTER);
        act.btnConnectUdp.setSingleLine(true);

        GradientDrawable connBg = new GradientDrawable();
        connBg.setShape(GradientDrawable.RECTANGLE);
        connBg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        connBg.setColor(Color.parseColor("#1D5CE5"));
        act.btnConnectUdp.setBackground(connBg);
        act.btnConnectUdp.setPadding(
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f),
                MainActivityUiHelpers.dp(act, 14f),
                MainActivityUiHelpers.dp(act, 6f)
        );
        act.btnConnectUdp.setOnClickListener(v -> toggleUdpConnection(act));
        bar.addView(act.btnConnectUdp);

        View sp4 = new View(act);
        sp4.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 8f), 1));
        bar.addView(sp4);

        act.tvUdpStatusBadge = new TextView(act);
        act.tvUdpStatusBadge.setText("Chưa nối");
        act.tvUdpStatusBadge.setTextSize(10.5f);
        act.tvUdpStatusBadge.setTextColor(Color.parseColor("#475569"));
        act.tvUdpStatusBadge.setSingleLine(true);
        act.tvUdpStatusBadge.setPadding(MainActivityUiHelpers.dp(act, 4f), 0, MainActivityUiHelpers.dp(act, 4f), 0);
        act.tvUdpStatusBadge.setOnClickListener(v -> showConnectionPanel(act));
        act.tvUdpStatusBadge.setFocusable(true);
        act.tvUdpStatusBadge.setMinHeight(MainActivityUiHelpers.dp(act, 32f));
        act.tvUdpStatusBadge.setGravity(Gravity.CENTER_VERTICAL);
        act.tvUdpStatusBadge.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        act.tvUdpStatusBadge.setMaxWidth(MainActivityUiHelpers.dp(act, 170f));
        act.tvUdpStatusBadge.setContentDescription("Kết nối UDP, chạm để mở cài đặt IP và Port");
        styleConnectionChip(act, act.udpManager.isConnected);
        // Chip đặt trước nút Nối/Ngắt để trạng thái luôn thấy ngay
        bar.addView(act.tvUdpStatusBadge, bar.indexOfChild(act.btnConnectUdp));
        View spChip = new View(act);
        spChip.setLayoutParams(new LinearLayout.LayoutParams(MainActivityUiHelpers.dp(act, 6f), 1));
        bar.addView(spChip, bar.indexOfChild(act.btnConnectUdp));

        act.udpManager.setOnPermissionChanged((mode, reason) -> {
            if (reason != null && !reason.isEmpty() && act.controlDashboardView != null) {
                act.controlDashboardView.updatePermissionStatusText(reason);
            }
        });

        return bar;
    }

    public static void toggleUdpConnection(MainActivity act) {
        if (act.udpManager.isConnected) {
            act.udpManager.disconnect();
            updateUdpUiState(act, false, "Đã ngắt kết nối UDP");
            Toast.makeText(act, "Đã ngắt kết nối UDP", Toast.LENGTH_SHORT).show();
        } else {
            String raw = act.etUdpAddress != null ? act.etUdpAddress.getText().toString().trim() : "";
            if (raw.isEmpty()) return;
            String[] parts = raw.split(":");
            String ip = parts[0].trim();
            int port = 5001;
            if (parts.length > 1) {
                try {
                    port = Integer.parseInt(parts[1].trim());
                } catch (Exception ignored) {}
            }

            act.getSharedPreferences("robot_app_prefs", Context.MODE_PRIVATE)
                    .edit().putString("pref_udp_ip_port", ip + ":" + port).apply();

            act.udpManager.connect(ip, port);
            updateUdpUiState(act, true, "Đã kết nối UDP tới " + ip + ":" + port);
            Toast.makeText(act, "Đang kết nối UDP tới " + ip + ":" + port, Toast.LENGTH_SHORT).show();
        }
    }

    public static void updateUdpUiState(MainActivity act, boolean connected, String statusText) {
        act.runOnUiThread(() -> {
            if (act.btnConnectUdp != null) {
                act.btnConnectUdp.setText(connected ? "Ngắt" : "Nối");
                if (act.btnConnectUdp.getBackground() instanceof GradientDrawable) {
                    ((GradientDrawable) act.btnConnectUdp.getBackground()).setColor(
                            connected ? Color.parseColor("#DC2626") : Color.parseColor("#1D5CE5")
                    );
                }
            }
            if (act.tvUdpStatusBadge != null) {
                styleConnectionChip(act, connected);
                if (!MainActivityUiHelpers.isReducedMotion(act)) {
                    MainActivityUiHelpers.pulseView(act.tvUdpStatusBadge);
                }
            }
            if (act.controlDashboardView != null) {
                act.controlDashboardView.updateUdpBannerState(connected, statusText);
            }
        });
    }

    /** Chip kết nối: chấm trạng thái + địa chỉ, luôn hiển thị ở thanh trên. */
    static void styleConnectionChip(MainActivity act, boolean connected) {
        if (act.tvUdpStatusBadge == null) return;
        String addr = act.etUdpAddress != null ? act.etUdpAddress.getText().toString().trim() : "";
        if (addr.isEmpty()) addr = "Chưa cấu hình";
        act.tvUdpStatusBadge.setText((connected ? "● " : "○ ") + addr);
        act.tvUdpStatusBadge.setTextColor(connected ? Color.parseColor("#15803D") : Color.parseColor("#475569"));
        GradientDrawable bg = new GradientDrawable();
        bg.setShape(GradientDrawable.RECTANGLE);
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 16f));
        bg.setColor(connected ? Color.parseColor("#DCFCE7") : Color.parseColor("#F1F5F9"));
        bg.setStroke(MainActivityUiHelpers.dp(act, 1f), connected ? Color.parseColor("#86EFAC") : Color.parseColor("#CBD5E1"));
        act.tvUdpStatusBadge.setBackground(bg);
        act.tvUdpStatusBadge.setPadding(
                MainActivityUiHelpers.dp(act, 12f), MainActivityUiHelpers.dp(act, 6f),
                MainActivityUiHelpers.dp(act, 12f), MainActivityUiHelpers.dp(act, 6f));
    }

    /** Panel riêng cài đặt IP/Port + quyền điều khiển (hỗ trợ bàn phím, cuộn). */
    public static void showConnectionPanel(MainActivity act) {
        android.app.Dialog dialog = new android.app.Dialog(act);
        if (dialog.getWindow() != null) {
            dialog.getWindow().setBackgroundDrawableResource(android.R.color.transparent);
            dialog.getWindow().setSoftInputMode(
                    android.view.WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE
                            | android.view.WindowManager.LayoutParams.SOFT_INPUT_STATE_HIDDEN);
        }
        int p = MainActivityUiHelpers.dp(act, 20f);
        android.widget.ScrollView scroll = new android.widget.ScrollView(act);
        LinearLayout card = new LinearLayout(act);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(p, p, p, p);
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 22f));
        bg.setColor(Color.WHITE);
        card.setBackground(bg);
        scroll.addView(card);

        TextView title = new TextView(act);
        title.setText("Kết nối Robot (UDP)");
        title.setTextSize(16f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setTextColor(Color.parseColor("#0F172A"));
        card.addView(title);

        TextView state = new TextView(act);
        boolean connected = act.udpManager.isConnected;
        state.setText(connected ? "● Đang kết nối" : "○ Chưa kết nối");
        state.setTextColor(connected ? Color.parseColor("#15803D") : Color.parseColor("#64748B"));
        state.setPadding(0, MainActivityUiHelpers.dp(act, 4f), 0, MainActivityUiHelpers.dp(act, 12f));
        card.addView(state);

        String raw = act.etUdpAddress != null ? act.etUdpAddress.getText().toString().trim() : "";
        String[] parts = raw.split(":");
        EditText etIp = panelField(act, card, "Địa chỉ IP", parts.length > 0 ? parts[0] : "",
                android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_VARIATION_URI);
        EditText etPort = panelField(act, card, "Port", parts.length > 1 ? parts[1] : "5001",
                android.text.InputType.TYPE_CLASS_NUMBER);
        etIp.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_NEXT);
        etPort.setImeOptions(android.view.inputmethod.EditorInfo.IME_ACTION_DONE);

        TextView perm = panelButton(act, "Quyền điều khiển: đổi chế độ", false);
        perm.setOnClickListener(v -> {
            RobotUdpManager.ControlPermission nextMode = act.udpManager.cyclePermissionMode();
            String msg;
            switch (nextMode) {
                case MASTER: msg = "Quyền Độc quyền (Master)"; break;
                case VIEWER: msg = "Quyền Chỉ xem (Viewer)"; break;
                case AUTO:
                default: msg = "Quyền Tự động"; break;
            }
            perm.setText("Quyền: " + msg);
        });
        card.addView(perm);

        LinearLayout row = new LinearLayout(act);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setPadding(0, MainActivityUiHelpers.dp(act, 12f), 0, 0);
        TextView close = panelButton(act, "Đóng", false);
        close.setOnClickListener(v -> dialog.dismiss());
        TextView action = panelButton(act, connected ? "Ngắt kết nối" : "Kết nối", true);
        if (connected) {
            ((GradientDrawable) action.getBackground()).setColor(Color.parseColor("#DC2626"));
        }
        action.setOnClickListener(v -> {
            String ip = etIp.getText().toString().trim();
            String port = etPort.getText().toString().trim();
            if (!act.udpManager.isConnected) {
                if (ip.isEmpty()) { etIp.setError("Nhập IP"); return; }
                int portNum;
                try { portNum = Integer.parseInt(port); } catch (Exception e) { portNum = -1; }
                if (portNum <= 0 || portNum > 65535) { etPort.setError("Port 1-65535"); return; }
                if (act.etUdpAddress != null) act.etUdpAddress.setText(ip + ":" + portNum);
            }
            toggleUdpConnection(act);
            dialog.dismiss();
        });
        LinearLayout.LayoutParams half = new LinearLayout.LayoutParams(0, MainActivityUiHelpers.dp(act, 48f), 1f);
        half.rightMargin = MainActivityUiHelpers.dp(act, 8f);
        row.addView(close, half);
        row.addView(action, new LinearLayout.LayoutParams(0, MainActivityUiHelpers.dp(act, 48f), 1f));
        card.addView(row);

        dialog.setContentView(scroll);
        if (dialog.getWindow() != null) {
            int w = Math.min(act.getResources().getDisplayMetrics().widthPixels - MainActivityUiHelpers.dp(act, 32f),
                    MainActivityUiHelpers.dp(act, 420f));
            dialog.getWindow().setLayout(w, android.view.ViewGroup.LayoutParams.WRAP_CONTENT);
        }
        dialog.show();
    }

    private static EditText panelField(MainActivity act, LinearLayout parent, String label, String value, int inputType) {
        TextView tv = new TextView(act);
        tv.setText(label);
        tv.setTextSize(12f);
        tv.setTextColor(Color.parseColor("#64748B"));
        tv.setPadding(0, MainActivityUiHelpers.dp(act, 6f), 0, MainActivityUiHelpers.dp(act, 4f));
        parent.addView(tv);
        EditText et = new EditText(act);
        et.setText(value);
        et.setSingleLine(true);
        et.setInputType(inputType);
        et.setTextSize(15f);
        et.setTypeface(Typeface.MONOSPACE);
        et.setTextColor(Color.parseColor("#0F172A"));
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 12f));
        bg.setColor(Color.parseColor("#F1F5F9"));
        bg.setStroke(MainActivityUiHelpers.dp(act, 1f), Color.parseColor("#CBD5E1"));
        et.setBackground(bg);
        int ph = MainActivityUiHelpers.dp(act, 12f);
        et.setPadding(ph, 0, ph, 0);
        parent.addView(et, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, MainActivityUiHelpers.dp(act, 48f)));
        return et;
    }

    private static TextView panelButton(MainActivity act, String text, boolean primary) {
        TextView b = new TextView(act);
        b.setText(text);
        b.setTextSize(13f);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        b.setGravity(Gravity.CENTER);
        b.setFocusable(true);
        b.setClickable(true);
        b.setMinHeight(MainActivityUiHelpers.dp(act, 48f));
        b.setTextColor(primary ? Color.WHITE : Color.parseColor("#0F172A"));
        GradientDrawable bg = new GradientDrawable();
        bg.setCornerRadius((float) MainActivityUiHelpers.dp(act, 14f));
        bg.setColor(primary ? Color.parseColor("#1D5CE5") : Color.WHITE);
        if (!primary) bg.setStroke(MainActivityUiHelpers.dp(act, 1f), Color.parseColor("#CBD5E1"));
        b.setBackground(bg);
        return b;
    }

    public static void updateControllerLocalIpDisplay(MainActivity act) {
        String ip = MainActivityStreamer.getWifiIpAddress(act);
        act.runOnUiThread(() -> {
            if (act.tvControllerLocalIp != null) {
                if (ip != null) {
                    act.tvControllerLocalIp.setText("Camera: " + ip + ":8080");
                    act.tvControllerLocalIp.setTextColor(Color.parseColor("#0F172A"));
                } else {
                    act.tvControllerLocalIp.setText("Chưa có WiFi");
                    act.tvControllerLocalIp.setTextColor(Color.parseColor("#DC2626"));
                }
            }
        });
    }

    public static void updateControllerLayoutDimensions(MainActivity act) {
        if (act.currentRole != MainActivity.AppRole.CONTROLLER) return;
        DisplayMetrics dm = act.getResources().getDisplayMetrics();
        int w = dm.widthPixels;
        int h = dm.heightPixels;
        boolean isLandscape = act.getResources().getConfiguration().orientation == Configuration.ORIENTATION_LANDSCAPE;

        RelativeLayout.LayoutParams fullScreenLp = new RelativeLayout.LayoutParams(
                RelativeLayout.LayoutParams.MATCH_PARENT,
                RelativeLayout.LayoutParams.MATCH_PARENT
        );

        if ("LOCAL".equals(act.controllerCamSource)) {
            if (act.previewView != null) {
                act.previewView.setLayoutParams(fullScreenLp);
                act.previewView.setVisibility(View.VISIBLE);
            }
            if (act.remoteMjpegView != null) {
                act.remoteMjpegView.setVisibility(View.GONE);
            }
            if (act.controllerLocalCamBar != null) {
                act.controllerLocalCamBar.setVisibility(View.VISIBLE);
                act.controllerLocalCamBar.bringToFront();
            }
        } else {
            if (act.remoteMjpegView != null) {
                act.remoteMjpegView.setLayoutParams(fullScreenLp);
                act.remoteMjpegView.setVisibility(View.VISIBLE);
            }
            if (act.previewView != null) {
                act.previewView.setVisibility(View.GONE);
            }
            if (act.controllerLocalCamBar != null) {
                act.controllerLocalCamBar.setVisibility(View.GONE);
            }
        }

        if (act.remoteMjpegView != null) {
            act.remoteMjpegView.updateOrientation(isLandscape);
        }

        RelativeLayout.LayoutParams dashLp = new RelativeLayout.LayoutParams(
                RelativeLayout.LayoutParams.MATCH_PARENT,
                RelativeLayout.LayoutParams.MATCH_PARENT
        );
        if (act.controlDashboardView != null) {
            act.controlDashboardView.setLayoutParams(dashLp);
            act.controlDashboardView.applyControlSizes(w, h);
            act.controlDashboardView.setVisibility(View.VISIBLE);
            act.controlDashboardView.bringToFront();
        }

        if (act.controllerTopLeftBar != null) {
            act.controllerTopLeftBar.setVisibility(View.VISIBLE);
            act.controllerTopLeftBar.bringToFront();
        }
        if ("LOCAL".equals(act.controllerCamSource) && act.controllerLocalCamBar != null) {
            RelativeLayout.LayoutParams camLp = (RelativeLayout.LayoutParams) act.controllerLocalCamBar.getLayoutParams();
            if (camLp != null) {
                camLp.topMargin = !isLandscape ? MainActivityUiHelpers.dp(act, 56f) : MainActivityUiHelpers.dp(act, 10f);
                act.controllerLocalCamBar.setLayoutParams(camLp);
            }
            act.controllerLocalCamBar.setVisibility(View.VISIBLE);
            act.controllerLocalCamBar.bringToFront();
        }
    }

    public static void sendHttpCommandToStreamer(MainActivity act, String endpoint) {
        SharedPreferences prefs = act.getSharedPreferences("robot_remote_cam_prefs", Context.MODE_PRIVATE);
        String camIp = prefs.getString("remote_cam_ip", "192.168.2.80:8080");
        if (camIp == null) camIp = "192.168.2.80:8080";

        String host = (camIp.startsWith("http://") || camIp.startsWith("https://")) ? camIp : "http://" + camIp;
        if (host.endsWith("/video.mjpeg")) host = host.substring(0, host.length() - 12);
        if (host.endsWith("/video")) host = host.substring(0, host.length() - 6);
        while (host.endsWith("/")) host = host.substring(0, host.length() - 1);
        final String cleanHost = host;

        new Thread(() -> {
            try {
                URL url = new URL(cleanHost + endpoint);
                HttpURLConnection conn = (HttpURLConnection) url.openConnection();
                conn.setConnectTimeout(1500);
                conn.setReadTimeout(1500);
                conn.getResponseCode();
                conn.disconnect();
            } catch (Exception e) {
                Log.w(TAG, "sendHttpCommandToStreamer error: " + e.getMessage());
            }
        }).start();
    }
}
