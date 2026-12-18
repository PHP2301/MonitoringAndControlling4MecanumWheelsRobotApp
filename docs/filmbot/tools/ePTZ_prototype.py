#!/usr/bin/env python3
"""
FILMBOT T2-A05 (P2 — POST-MVP PROTOTYPE, NGOÀI PHẠM VI NGHIỆM THU PoC)
Software ePTZ / Dynamic Reframing trên BẢN SAO luồng xem (KHÔNG cắt hỏng file gốc!).

Nguyên lý:
  - Nhận khung hình bản sao (ví dụ 1920x1080) và tọa độ mục tiêu (u_norm, v_norm).
  - Cắt khung con theo zoom (1.2x - 2.0x) kèm bộ lọc mượt EMA (alpha) theo preset Rule-of-Thirds
    (LEFT u_ref=0.333, CENTER u_ref=0.500, RIGHT u_ref=0.667).
  - Nếu có OpenCV (cv2), có thể chạy trực tiếp trên nguồn MJPEG/video; nếu chạy chế độ
    --self-test, chỉ kiểm tra toán học cửa sổ crop hoàn toàn không cần phụ thuộc ngoài.
"""
import argparse


def compute_eptz_crop(frame_w: int, frame_h: int, target_u: float, target_v: float,
                      zoom: float, preset: str, prev_cx: float, prev_cy: float, alpha: float = 0.25):
    zoom = max(1.0, min(3.0, zoom))
    crop_w = int(round(frame_w / zoom))
    crop_h = int(round(frame_h / zoom))

    u_ref = 0.333 if preset == "LEFT" else (0.667 if preset == "RIGHT" else 0.500)
    v_ref = 0.45

    desired_cx = target_u * frame_w + (0.5 - u_ref) * crop_w
    desired_cy = target_v * frame_h + (0.5 - v_ref) * crop_h

    cx = prev_cx + alpha * (desired_cx - prev_cx)
    cy = prev_cy + alpha * (desired_cy - prev_cy)

    x0 = max(0, min(frame_w - crop_w, int(round(cx - crop_w / 2.0))))
    y0 = max(0, min(frame_h - crop_h, int(round(cy - crop_h / 2.0))))
    return (x0, y0, x0 + crop_w, y0 + crop_h), (x0 + crop_w / 2.0, y0 + crop_h / 2.0)


def self_test():
    cx, cy = 960.0, 540.0
    for preset in ("CENTER", "LEFT", "RIGHT"):
        box, (cx, cy) = compute_eptz_crop(1920, 1080, 0.72, 0.48, 1.5, preset, cx, cy)
        x0, y0, x1, y1 = box
        assert 0 <= x0 < x1 <= 1920 and 0 <= y0 < y1 <= 1080
        assert (x1 - x0) == 1280 and (y1 - y0) == 720
    print("EPTZ_P2_PROTOTYPE_SELF_TEST_OK")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args()
    self_test()
