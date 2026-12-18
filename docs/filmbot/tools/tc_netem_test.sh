#!/usr/bin/env bash
# ==============================================================================
# FILMBOT TEST03 / APP-T19 — Kịch bản gây lỗi mạng bằng Linux tc/netem
# Tự động lưu cấu hình qdisc trước khi chạy và KHÔI PHỤC bằng trap khi thoát!
#
# Cách dùng trên Raspberry Pi:
#   sudo bash tc_netem_test.sh wlan0 60 20 5 5 60
#   (IFACE DELAY_MS JITTER_MS LOSS_PCT REORDER_PCT DURATION_SEC)
# Khôi phục thủ công nếu cần:
#   sudo tc qdisc del dev wlan0 root
# ==============================================================================
set -euo pipefail

IFACE="${1:-wlan0}"
DELAY_MS="${2:-60}"
JITTER_MS="${3:-20}"
LOSS_PCT="${4:-5}"
REORDER_PCT="${5:-5}"
DURATION_SEC="${6:-60}"

if [[ $EUID -ne 0 ]]; then
  echo "[ERROR] Cần chạy với sudo (ví dụ: sudo bash $0 $IFACE)"
  exit 1
fi

echo "=== [1/4] Trạng thái qdisc ban đầu trên ${IFACE} ==="
tc qdisc show dev "${IFACE}"

cleanup() {
  echo ""
  echo "=== [4/4] Khôi phục mạng sạch trên ${IFACE} ==="
  tc qdisc del dev "${IFACE}" root 2>/dev/null || true
  tc qdisc show dev "${IFACE}"
  echo "[OK] Đã gỡ bỏ tc/netem an toàn."
}
trap cleanup EXIT INT TERM

echo "=== [2/4] Áp dụng netem: delay=${DELAY_MS}ms ±${JITTER_MS}ms, loss=${LOSS_PCT}%, reorder=${REORDER_PCT}% ==="
tc qdisc del dev "${IFACE}" root 2>/dev/null || true
tc qdisc add dev "${IFACE}" root netem \
  delay "${DELAY_MS}ms" "${JITTER_MS}ms" distribution normal \
  loss "${LOSS_PCT}%" \
  reorder "${REORDER_PCT}%" 50%

tc qdisc show dev "${IFACE}"
echo "=== [3/4] Đang giữ trạng thái lỗi mạng trong ${DURATION_SEC}s (Ctrl+C để khôi phục ngay) ==="
sleep "${DURATION_SEC}"
