package com.robotcamera.app;

import android.animation.Animator;
import android.animation.AnimatorListenerAdapter;
import android.animation.ArgbEvaluator;
import android.animation.ValueAnimator;
import android.annotation.SuppressLint;
import android.content.Context;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.os.SystemClock;
import android.util.TypedValue;
import android.view.MotionEvent;
import android.view.View;
import android.view.animation.DecelerateInterpolator;
import android.widget.LinearLayout;
import android.widget.TextView;

/**
 * Tiện ích giao diện dùng chung:
 * dp(), spacer, hiệu ứng chạm lò xo, chớp màn trập,
 * fade/slide chuyển tab (150-220 ms), color transition,
 * và E-STOP zero-latency wrapper.
 *
 * QUAN TRỌNG: Mọi animation trong file này đều KHÔNG block
 * thread UI quan trọng và KHÔNG delay lệnh UDP / E-STOP.
 * Lệnh điều khiển robot luôn được gửi TRƯỚC animation.
 */
public class MainActivityUiHelpers {

    // ===== DESIGN TOKENS (mirrors colors.xml) =====
    public static final int COL_TECH_BLUE       = 0xFF1D5CE5;
    public static final int COL_DANGER_RED      = 0xFFDC2626;
    public static final int COL_SUCCESS_GREEN   = 0xFF10B981;
    public static final int COL_SUCCESS_DARK    = 0xFF059669;
    public static final int COL_BG_CANVAS       = 0xFFEBF2FC;
    public static final int COL_CARD_GLASS      = 0xF5FFFFFF;
    public static final int COL_TEXT_HEADING    = 0xFF0F172A;
    public static final int COL_TEXT_BODY       = 0xFF334155;
    public static final int COL_TEXT_MUTED      = 0xFF64748B;
    public static final int COL_BORDER_SUBTLE   = 0xFFE2E8F0;
    public static final int COL_BORDER_MUTED    = 0xFFCBD5E1;
    public static final int COL_ESTOP_BG        = 0xFFDC2626;

    /** Animation durations (ms) — matches requirements 150-250 ms */
    public static final int ANIM_TAB_FADE_MS   = 180;
    public static final int ANIM_TAB_SLIDE_MS  = 220;
    public static final int ANIM_PRESS_MS      = 70;
    public static final int ANIM_RELEASE_MS    = 110;
    public static final int ANIM_COLOR_MS      = 200;

    // ===== TOUCH EFFECTS =====

    @SuppressLint("ClickableViewAccessibility")
    public static void applySpringTouchEffect(View view) {
        view.setOnTouchListener((v, event) -> {
            switch (event.getAction()) {
                case MotionEvent.ACTION_DOWN:
                    v.animate().scaleX(0.90f).scaleY(0.90f).setDuration(ANIM_PRESS_MS).start();
                    break;
                case MotionEvent.ACTION_UP:
                    v.animate().scaleX(1.0f).scaleY(1.0f).setDuration(ANIM_RELEASE_MS)
                            .withEndAction(v::performClick).start();
                    break;
                case MotionEvent.ACTION_CANCEL:
                    v.animate().scaleX(1.0f).scaleY(1.0f).setDuration(ANIM_RELEASE_MS).start();
                    break;
            }
            return true;
        });
    }

    /**
     * E-STOP safe touch: hành động NGAY LẬP TỨC khi ACTION_DOWN,
     * animation chạy sau (không delay lệnh).
     */
    @SuppressLint("ClickableViewAccessibility")
    public static void applyEStopTouchEffect(View view, Runnable immediateAction) {
        view.setOnTouchListener((v, event) -> {
            if (event.getAction() == MotionEvent.ACTION_DOWN) {
                // Gửi lệnh E-STOP TRƯỚC, animation sau
                if (immediateAction != null) immediateAction.run();
                v.animate().scaleX(0.92f).scaleY(0.92f).setDuration(60).start();
            } else if (event.getAction() == MotionEvent.ACTION_UP
                    || event.getAction() == MotionEvent.ACTION_CANCEL) {
                v.animate().scaleX(1.0f).scaleY(1.0f).setDuration(90).start();
                v.performClick();
            }
            return true;
        });
    }

    @SuppressLint("ClickableViewAccessibility")
    public static void applyShutterTouchAnimation(
            MainActivity act,
            View container,
            View innerCore,
            Runnable onTrigger
    ) {
        container.setOnTouchListener((v, event) -> {
            switch (event.getAction()) {
                case MotionEvent.ACTION_DOWN:
                    innerCore.animate().scaleX(0.80f).scaleY(0.80f).setDuration(70).start();
                    container.animate().scaleX(0.95f).scaleY(0.95f).setDuration(70).start();
                    break;
                case MotionEvent.ACTION_UP: {
                    float targetScale = (act.currentMode == MainActivity.CameraMode.VIDEO
                            && act.isRecordingVideo) ? 0.55f :
                            (act.currentMode == MainActivity.CameraMode.VIDEO) ? 0.85f : 1.0f;
                    innerCore.animate().scaleX(targetScale).scaleY(targetScale).setDuration(120).start();
                    container.animate().scaleX(1.0f).scaleY(1.0f).setDuration(120)
                            .withEndAction(onTrigger).start();
                    break;
                }
                case MotionEvent.ACTION_CANCEL: {
                    float targetScale = (act.currentMode == MainActivity.CameraMode.VIDEO
                            && act.isRecordingVideo) ? 0.55f :
                            (act.currentMode == MainActivity.CameraMode.VIDEO) ? 0.85f : 1.0f;
                    innerCore.animate().scaleX(targetScale).scaleY(targetScale).setDuration(100).start();
                    container.animate().scaleX(1.0f).scaleY(1.0f).setDuration(100).start();
                    break;
                }
            }
            return true;
        });
    }

    // ===== TAB TRANSITION ANIMATIONS =====

    /**
     * Chuyển tab với fade + slide ngang nhẹ (150-220 ms).
     * Không ảnh hưởng tới luồng UDP hay lệnh robot.
     *
     * @param outView  View đang hiện (sẽ ẩn)
     * @param inView   View cần hiện (sẽ show)
     * @param slideLeft true = slide trái (tab phải), false = slide phải (tab trái)
     */
    public static void animateTabSwitch(View outView, View inView, boolean slideLeft) {
        animateGroupSwitch(
                outView == null ? new View[0] : new View[]{outView},
                inView == null ? new View[0] : new View[]{inView},
                slideLeft);
    }

    /**
     * Chuyển nhóm view (fade + slide nhẹ). An toàn khi bấm liên tục:
     * ViewPropertyAnimator mới sẽ huỷ animation cũ (withEndAction cũ không chạy),
     * view đang hiện dở sẽ tiếp tục từ alpha hiện tại, không nháy.
     */
    public static void animateGroupSwitch(View[] outs, View[] ins, boolean slideLeft) {
        Context ctx = null;
        for (View v : ins) if (v != null) { ctx = v.getContext(); break; }
        if (ctx == null) for (View v : outs) if (v != null) { ctx = v.getContext(); break; }
        if (ctx == null) return;

        final boolean reduced = isReducedMotion(ctx);
        final float offset = dp(ctx, 16f) * (slideLeft ? 1f : -1f);

        for (View v : outs) {
            if (v == null) continue;
            if (reduced || v.getVisibility() != View.VISIBLE) {
                v.animate().cancel();
                v.setVisibility(View.GONE);
                v.setAlpha(1f);
                v.setTranslationX(0f);
                continue;
            }
            v.animate()
                    .alpha(0f)
                    .translationX(-offset)
                    .setDuration(ANIM_TAB_FADE_MS)
                    .setInterpolator(new DecelerateInterpolator())
                    .withEndAction(() -> {
                        v.setVisibility(View.GONE);
                        v.setAlpha(1f);
                        v.setTranslationX(0f);
                    })
                    .start();
        }
        for (View v : ins) {
            if (v == null) continue;
            v.animate().cancel();
            if (reduced) {
                v.setAlpha(1f);
                v.setTranslationX(0f);
                v.setVisibility(View.VISIBLE);
                continue;
            }
            if (v.getVisibility() != View.VISIBLE) {
                v.setAlpha(0f);
                v.setTranslationX(offset);
                v.setVisibility(View.VISIBLE);
            }
            v.animate()
                    .alpha(1f)
                    .translationX(0f)
                    .setDuration(ANIM_TAB_SLIDE_MS)
                    .setInterpolator(new DecelerateInterpolator())
                    .start();
        }
    }

    /**
     * Animate màu nền của một GradientDrawable (trạng thái kết nối).
     */
    public static void animateBackgroundColor(View view, int fromColor, int toColor) {
        ValueAnimator anim = ValueAnimator.ofObject(new ArgbEvaluator(), fromColor, toColor);
        anim.setDuration(ANIM_COLOR_MS);
        anim.addUpdateListener(a -> {
            if (view.getBackground() instanceof GradientDrawable) {
                ((GradientDrawable) view.getBackground()).setColor((int) a.getAnimatedValue());
            }
        });
        anim.start();
    }

    /**
     * Animate màu chữ (trạng thái kết nối, tab active).
     */
    public static void animateTextColor(TextView tv, int fromColor, int toColor) {
        ValueAnimator anim = ValueAnimator.ofObject(new ArgbEvaluator(), fromColor, toColor);
        anim.setDuration(ANIM_COLOR_MS);
        anim.addUpdateListener(a -> tv.setTextColor((int) a.getAnimatedValue()));
        anim.start();
    }

    /**
     * Hiệu ứng pulse nhẹ cho badge trạng thái kết nối (một lần).
     */
    public static void pulseView(View view) {
        view.animate()
                .scaleX(1.08f).scaleY(1.08f)
                .setDuration(120)
                .withEndAction(() ->
                        view.animate().scaleX(1f).scaleY(1f).setDuration(120).start())
                .start();
    }

    // ===== SHUTTER FLASH =====

    public static void triggerShutterFlash(MainActivity act) {
        if (act.shutterFlashOverlay != null) {
            act.shutterFlashOverlay.setVisibility(View.VISIBLE);
            act.shutterFlashOverlay.setAlpha(0.65f);
            act.shutterFlashOverlay.animate()
                    .alpha(0.0f)
                    .setDuration(180)
                    .withEndAction(() -> act.shutterFlashOverlay.setVisibility(View.GONE))
                    .start();
        }
    }

    // ===== UTILITY =====

    public static int dp(Context ctx, float value) {
        return (int) TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP,
                value,
                ctx.getResources().getDisplayMetrics()
        );
    }

    /** Kiểm tra Accessibility "Remove animations" */
    public static boolean isReducedMotion(Context ctx) {
        float scale = android.provider.Settings.Global.getFloat(
                ctx.getContentResolver(),
                android.provider.Settings.Global.ANIMATOR_DURATION_SCALE,
                1f
        );
        return scale == 0f;
    }

    public static boolean isLandscape(Context ctx) {
        return ctx.getResources().getConfiguration().orientation
                == Configuration.ORIENTATION_LANDSCAPE;
    }

    public static View createFlexSpacer(Context ctx) {
        View v = new View(ctx);
        v.setLayoutParams(new LinearLayout.LayoutParams(0, 1, 1f));
        return v;
    }

    public static View createHorizontalSpacer(Context ctx, int sizeDp) {
        View v = new View(ctx);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                dp(ctx, sizeDp), 1);
        v.setLayoutParams(lp);
        return v;
    }

    public static View createVerticalSpacer(Context ctx, int sizeDp) {
        View v = new View(ctx);
        v.setLayoutParams(new LinearLayout.LayoutParams(1, dp(ctx, sizeDp)));
        return v;
    }

    public static GradientDrawable glassContainerBg(Context ctx, float radiusDp) {
        GradientDrawable gd = new GradientDrawable();
        gd.setShape(GradientDrawable.RECTANGLE);
        gd.setCornerRadius((float) dp(ctx, radiusDp));
        gd.setColor(Color.parseColor("#2EFFFFFF"));
        gd.setStroke(dp(ctx, 1f), Color.parseColor("#66FFFFFF"));
        return gd;
    }

    public static GradientDrawable glassChipBg(Context ctx, float radiusDp) {
        GradientDrawable gd = new GradientDrawable();
        gd.setShape(GradientDrawable.RECTANGLE);
        gd.setCornerRadius((float) dp(ctx, radiusDp));
        gd.setColor(Color.parseColor("#33FFFFFF"));
        gd.setStroke(dp(ctx, 1f), Color.parseColor("#55FFFFFF"));
        return gd;
    }

    public static void applyGlassTextStyle(TextView tv) {
        tv.setTextColor(Color.WHITE);
        tv.setShadowLayer(3f, 0f, 1f, Color.parseColor("#99000000"));
    }

    /**
     * Tạo GradientDrawable cho card nổi (rounded rect, nhẹ).
     */
    public static GradientDrawable makeCardBg(Context ctx, float radiusDp,
                                              int fillColor, int strokeColor) {
        GradientDrawable gd = new GradientDrawable();
        gd.setShape(GradientDrawable.RECTANGLE);
        gd.setCornerRadius(dp(ctx, radiusDp));
        gd.setColor(fillColor);
        gd.setStroke(dp(ctx, 1f), strokeColor);
        return gd;
    }

    /**
     * Style tab active / inactive cho manual/auto tab.
     */
    public static void styleTabActive(TextView tab, Context ctx) {
        GradientDrawable bg = new GradientDrawable();
        bg.setShape(GradientDrawable.RECTANGLE);
        bg.setCornerRadius(dp(ctx, 12f));
        bg.setColor(COL_TECH_BLUE);
        tab.setBackground(bg);
        tab.setTextColor(Color.WHITE);
    }

    public static void styleTabInactive(TextView tab, Context ctx) {
        tab.setBackground(null);
        tab.setTextColor(COL_TEXT_MUTED);
    }
}
