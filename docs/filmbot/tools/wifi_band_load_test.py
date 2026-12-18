#!/usr/bin/env python3
"""
FILMBOT G-T08 / G-T09 / TEST05 — Công cụ đo thực địa 30 phút Wi-Fi (2.4 GHz vs 5 GHz).
Đo đồng thời:
  1. UDP 5001 Lease HEARTBEAT -> STATUS RTT (p50, p95, max), Jitter (RFC 3550),
     tỷ lệ mất gói telemetry 86B (SEQ gaps) và thời gian gián đoạn tối đa.
  2. Tải phụ đồng thời (tuỳ chọn): kéo luồng MJPEG / tải file HTTP 8080 (TEST05).
Xuất báo cáo CSV + tóm tắt trung thực (không tự điền số giả).

Ví dụ chạy:
  python wifi_band_load_test.py --pi 192.168.2.93 --duration 1800 --band 5GHz --stream http://192.168.2.93:8000/stream --out gt09_5ghz.csv
"""
import argparse
import csv
import json
import socket
import statistics
import struct
import threading
import time
import urllib.request
import uuid


def crc16_modbus(data: bytes) -> int:
    crc = 0xFFFF
    for b in data:
        crc ^= b
        for _ in range(8):
            if crc & 1:
                crc = (crc >> 1) ^ 0xA001
            else:
                crc >>= 1
    return crc


def stream_worker(url: str, stop_evt: threading.Event, stats: dict):
    while not stop_evt.is_set():
        try:
            with urllib.request.urlopen(url, timeout=5) as resp:
                while not stop_evt.is_set():
                    chunk = resp.read(16384)
                    if not chunk:
                        break
                    stats["http_bytes"] += len(chunk)
        except Exception:
            stats["http_errors"] += 1
            time.sleep(1.0)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--pi", default="192.168.2.93")
    ap.add_argument("--port", type=int, default=5001)
    ap.add_argument("--duration", type=int, default=60, help="Thời lượng giây (1800 = 30 phút)")
    ap.add_argument("--band", default="5GHz", choices=["2.4GHz", "5GHz", "LAN"])
    ap.add_argument("--stream", default="", help="URL MJPEG/HTTP tải song song (tuỳ chọn)")
    ap.add_argument("--out", default="wifi_load_result.csv")
    args = ap.parse_args()

    dev = "PROBE-" + uuid.uuid4().hex[:8]
    sess = uuid.uuid4().hex[:16]
    hb = json.dumps({
        "film": 1, "device": dev, "session": sess, "role": "OBSERVER", "op": "HEARTBEAT"
    }, separators=(",", ":")).encode("utf-8")

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(0.1)

    stop_evt = threading.Event()
    http_stats = {"http_bytes": 0, "http_errors": 0}
    if args.stream:
        threading.Thread(target=stream_worker, args=(args.stream, stop_evt, http_stats), daemon=True).start()

    start_t = time.monotonic()
    next_hb = start_t
    last_hb_sent = 0.0
    rtts = []
    jitter = 0.0
    prev_rtt = None
    rx_86 = 0
    lost_86 = 0
    expected_seq = None
    rx_21 = 0
    rx_22 = 0
    rows = []

    print(f"[INFO] Bắt đầu đo {args.duration}s tới {args.pi}:{args.port} (băng tần={args.band}, stream={args.stream or 'OFF'})")
    try:
        while time.monotonic() - start_t < args.duration:
            now = time.monotonic()
            if now >= next_hb:
                sock.sendto(hb, (args.pi, args.port))
                last_hb_sent = now
                next_hb = now + 0.5

            try:
                data, _ = sock.recvfrom(2048)
            except socket.timeout:
                continue

            rx_t = time.monotonic()
            if data[:1] == b"{":
                try:
                    msg = json.loads(data.decode("utf-8"))
                    if msg.get("op") == "STATUS" and last_hb_sent > 0:
                        rtt_ms = (rx_t - last_hb_sent) * 1000.0
                        if rtt_ms < 2000:
                            rtts.append(rtt_ms)
                            if prev_rtt is not None:
                                jitter += (abs(rtt_ms - prev_rtt) - jitter) / 16.0
                            prev_rtt = rtt_ms
                            rows.append((round(rx_t - start_t, 3), round(rtt_ms, 2), round(jitter, 2), rx_86, lost_86, http_stats["http_bytes"]))
                except Exception:
                    pass
            elif len(data) == 86 and data[0] == 0xAA and data[85] == 0x55:
                if struct.unpack_from("<H", data, 83)[0] == crc16_modbus(data[:83]):
                    seq = struct.unpack_from("<H", data, 1)[0]
                    if expected_seq is not None:
                        diff = (seq - expected_seq) & 0xFFFF
                        if 0 < diff < 32768:
                            lost_86 += diff
                    expected_seq = (seq + 1) & 0xFFFF
                    rx_86 += 1
            elif len(data) == 24 and data[0] == 0xAA and data[1] == 0x21 and data[23] == 0x55:
                rx_21 += 1
            elif len(data) >= 9 and data[0] == 0xAA and data[1] == 0x22 and data[-1] == 0x55:
                rx_22 += 1
    finally:
        stop_evt.set()
        sock.close()

    with open(args.out, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["elapsed_s", "rtt_ms", "jitter_ms", "rx_86b", "lost_86b", "http_bytes"])
        w.writerows(rows)

    total_86 = rx_86 + lost_86
    loss_pct = (100.0 * lost_86 / total_86) if total_86 else 0.0
    print("\n================ KẾT QUẢ ĐO THỰC ĐỊA ================")
    print(f"Băng tần : {args.band} | Thời lượng: {args.duration}s")
    print(f"UDP 86B  : rx={rx_86}, lost={lost_86} ({loss_pct:.2f}%) | 0x21={rx_21} | 0x22={rx_22}")
    if rtts:
        s = sorted(rtts)
        p95 = s[int(0.95 * (len(s) - 1))]
        print(f"RTT (ms) : count={len(rtts)}, p50={statistics.median(s):.2f}, p95={p95:.2f}, max={max(s):.2f}, jitter={jitter:.2f}")
    else:
        print("RTT (ms) : KHÔNG NHẬN ĐƯỢC STATUS TỪ PI")
    if args.stream:
        mb = http_stats["http_bytes"] / (1024 * 1024)
        print(f"HTTP Load: {mb:.2f} MiB, errors={http_stats['http_errors']}")
    print(f"CSV đã lưu: {args.out}")


if __name__ == "__main__":
    main()
