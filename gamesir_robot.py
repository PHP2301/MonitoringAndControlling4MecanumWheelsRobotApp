    #!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
========================================================================================
  GAMESIR T1D (51FC) BLUETOOTH CONTROLLER CHO XE ROBOT MECANUM (CHUẨN FORM1 APP WINDOWS)
  - Cần Trái (LS) / D-Pad : Tiến / Lùi / Dạt ngang Trái - Phải (Snap thẳng ±1.00)
  - Cần Phải (RS) X       : Xoay tròn thân xe tại chỗ Trái / Phải (Snap ±1.00)
  - Cần Phải (RS) Y       : Tăng / Giảm tốc độ xe mượt mà (2.0 - 30.0 rad/s)
  - Nút C1 / C2           : Đổi nhanh chế độ tốc độ (10.0 <-> 20.0 rad/s)
  - Nút X                 : DỪNG KHẨN CẤP (EmergencyStopButton -> Khóa/Mở phanh)
  - Nút Y                 : CHẠY QUỸ ĐẠO TRÒN (CircleLineButton -> Mode 0x04)
  - Nút A                 : QUAY VỀ GỐC TỌA ĐỘ (ReturnHomeButton -> Mode 0x05)
  - Nút B                 : DỪNG MỀM & RESET (ResetRobotButton -> Mode 0x01)
  - Cò LT (L2)            : Chụp ảnh độ phân giải cao (TakePhotoButton -> 0x07)
  - Cò RT (R2)            : Đổi Camera Trước <-> Sau (SwitchCameraButton -> 0x0A)
  - Nút LB (L1)           : Bắt đầu quay Video MP4 (StartRecordButton -> 0x08)
  - Nút RB (R1)           : Dừng quay Video MP4 (StopRecordButton -> 0x09)
========================================================================================
"""

import sys
import os
import struct
import socket
import asyncio
import subprocess
from bleak import BleakScanner, BleakClient

UDP_IP = "127.0.0.1"
if len(sys.argv) > 1 and not sys.argv[1].startswith("-"):
    UDP_IP = sys.argv[1]

UDP_PORT = 5001
CHARACTERISTIC_UUID = "00008651-0000-1000-8000-00805f9b34fb"

sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
sock.setblocking(False)
seq_counter = 0

state = {
    "connected": False,
    "device_name": "Dang tim kiem...",
    "motion_text": "Cho ket noi Bluetooth",
    "lx": 0.0, "ly": 0.0, "rx": 0.0, "ry": 0.0,
    "raw_lx": 512, "raw_ly": 512, "raw_rx": 512, "raw_ry": 512,
    "l2": 0, "r2": 0, "dpad": 0,
    "w1": 0.0, "w2": 0.0, "w3": 0.0, "w4": 0.0,
    "vx": 0.0, "vy": 0.0, "w": 0.0,
    "max_speed": 10.0,
    "emergency": False,
    "is_driving": False,
    "state_run": 0x01,
    "stop_burst": 0,
    "last_btn": "None",
    "pkts": 0
}

prev_btn9 = 0
prev_btn10 = 0
prev_lt = False
prev_rt = False


def crc16_modbus(data: bytes) -> int:
    crc = 0xFFFF
    for byte in data:
        crc ^= byte
        for _ in range(8):
            if crc & 1:
                crc = (crc >> 1) ^ 0xA001
            else:
                crc >>= 1
    return crc & 0xFFFF


def drain_udp_rx():
    while True:
        try:
            sock.recvfrom(256)
        except (BlockingIOError, socket.error):
            break


def send_udp_frame(state_run: int, w1: float, w2: float, w3: float, w4: float, vx: float, vy: float, w: float):
    global seq_counter
    drain_udp_rx()
    seq_counter = (seq_counter + 1) & 0xFFFF

    header = struct.pack('<BHB', 0xAA, seq_counter, state_run)
    floats_data = struct.pack(
        '<10f',
        0.0, 0.0, 0.0,
        float(vx), float(vy), float(w),
        float(w1), float(w2), float(w3), float(w4)
    )
    raw_44 = header + floats_data
    crc = crc16_modbus(raw_44)
    packet = raw_44 + struct.pack('<HB', crc, 0x55)

    try:
        sock.sendto(packet, (UDP_IP, UDP_PORT))
    except Exception:
        pass

    state["w1"] = w1
    state["w2"] = w2
    state["w3"] = w3
    state["w4"] = w4
    state["vx"] = vx
    state["vy"] = vy
    state["w"] = w
    state["pkts"] = seq_counter


def compute_and_update_motion():
    """Tính toán vận tốc 4 bánh Mecanum chuẩn xác 100% theo các nút bấm Form1.cs"""
    lx = state["lx"]
    ly = state["ly"]
    rx = state["rx"]
    dpad = state["dpad"]

    # Hỗ trợ phím điều hướng D-Pad (Up=1, Right=3, Down=5, Left=7)
    if lx == 0.0 and ly == 0.0 and dpad != 0:
        if dpad == 0x01:   # Up
            ly = 1.0
        elif dpad == 0x05: # Down
            ly = -1.0
        elif dpad == 0x07: # Left
            lx = -1.0
        elif dpad == 0x03: # Right
            lx = 1.0

    if state["emergency"]:
        state["is_driving"] = False
        state["state_run"] = 0x01
        state["motion_text"] = "!!! DUNG KHAN CAP (EMERGENCY STOP) !!!"
        state["w1"] = state["w2"] = state["w3"] = state["w4"] = 0.0
        state["vx"] = state["vy"] = state["w"] = 0.0
        return

    is_moving = (ly != 0.0 or lx != 0.0 or rx != 0.0)

    if is_moving:
        state["is_driving"] = True
        state["state_run"] = 0x03  # Mode Manual

        cur_max = state["max_speed"]
        # Công thức động học chuẩn Form1.cs & robot_controller.cpp:
        # w1 (M1 - Trái sau)  : ly + lx + rx
        # w2 (M2 - Trái trước): ly - lx + rx
        # w3 (M3 - Phải sau)  : ly - lx - rx
        # w4 (M4 - Phải trước): ly + lx - rx
        raw_w1 = ly + lx + rx
        raw_w2 = ly - lx + rx
        raw_w3 = ly - lx - rx
        raw_w4 = ly + lx - rx

        max_val = max(1.0, abs(raw_w1), abs(raw_w2), abs(raw_w3), abs(raw_w4))
        w1 = (raw_w1 / max_val) * cur_max
        w2 = (raw_w2 / max_val) * cur_max
        w3 = (raw_w3 / max_val) * cur_max
        w4 = (raw_w4 / max_val) * cur_max

        vx = ly * (cur_max * 0.05)
        vy = lx * (cur_max * 0.05)
        w  = rx * (cur_max * 0.20)

        state["w1"] = w1; state["w2"] = w2; state["w3"] = w3; state["w4"] = w4
        state["vx"] = vx; state["vy"] = vy; state["w"] = w

        if rx != 0.0:
            state["motion_text"] = f"XOAY PHAI (+{abs(w1):.1f})" if rx > 0 else f"XOAY TRAI (-{abs(w1):.1f})"
        elif ly > 0.0:
            state["motion_text"] = f"TIEN THANG (+{w1:.1f})"
        elif ly < 0.0:
            state["motion_text"] = f"LUI THANG ({w1:.1f})"
        elif lx < 0.0:
            state["motion_text"] = f"TRUOT TRAI ({abs(w2):.1f})"
        elif lx > 0.0:
            state["motion_text"] = f"TRUOT PHAI ({abs(w1):.1f})"

    elif state["is_driving"]:
        state["is_driving"] = False
        state["state_run"] = 0x01
        state["stop_burst"] = 4
        state["w1"] = state["w2"] = state["w3"] = state["w4"] = 0.0
        state["vx"] = state["vy"] = state["w"] = 0.0
        state["motion_text"] = "DUNG YEN (STOP)"
        send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)


def on_ble_notification(sender, data: bytes):
    global prev_btn9, prev_btn10, prev_lt, prev_rt

    # Chỉ xử lý gói Input Report 0xA1 0xC5 (bỏ qua gói Keep-Alive 0xC9 0xC6)
    if len(data) < 12 or data[0] != 0xA1 or data[1] != 0xC5:
        return

    # 1. Giải mã 4 trục 10-bit MSB-first chuẩn phần cứng GameSir T1d (tâm cứng = 512)
    lx_raw = ((data[2]) << 2) | (data[3] >> 6)
    ly_raw = ((data[3] & 0x3F) << 4) | (data[4] >> 4)
    rx_raw = ((data[4] & 0x0F) << 6) | (data[5] >> 2)
    ry_raw = ((data[5] & 0x03) << 8) | (data[6])

    state["raw_lx"] = lx_raw
    state["raw_ly"] = ly_raw
    state["raw_rx"] = rx_raw
    state["raw_ry"] = ry_raw

    norm_lx = (lx_raw - 512.0) / 512.0
    norm_ly = (512.0 - ly_raw) / 512.0
    norm_rx = (rx_raw - 512.0) / 512.0
    norm_ry = (512.0 - ry_raw) / 512.0

    # =========================================================================
    # KHÓA TRỤC CHÍNH & SNAP LÊN THẲNG ±1.00 (KHÔNG QUA MỨC LỬNG +0.74 GÂY CUA XE)
    # =========================================================================
    threshold = 0.35
    lx = 0.0
    ly = 0.0
    rx = 0.0

    # Cần Phải X: Xoay tại chỗ (lên thẳng +1.00 hoặc -1.00)
    if abs(norm_rx) > threshold:
        rx = 1.0 if norm_rx > 0 else -1.0
    # Cần Trái: Chọn duy nhất trục mạnh hơn (Tiến/Lùi HOẶC Trái/Phải) và lên thẳng ±1.00
    elif abs(norm_ly) > threshold or abs(norm_lx) > threshold:
        if abs(norm_ly) >= abs(norm_lx):
            ly = 1.0 if norm_ly > 0 else -1.0
            lx = 0.0
        else:
            lx = 1.0 if norm_lx > 0 else -1.0
            ly = 0.0

    ry = 0.0
    if abs(norm_ry) > 0.60:
        ry = 1.0 if norm_ry > 0 else -1.0

    state["lx"] = lx
    state["ly"] = ly
    state["rx"] = rx
    state["ry"] = ry

    # 2. CÒ ANALOG L2 / R2 (BYTE 7 & BYTE 8) & PHÍM BẤM (BYTE 9, 10, 11)
    l2_val = data[7]
    r2_val = data[8]
    btn9 = data[9]
    btn10 = data[10]
    dpad = data[11]

    state["l2"] = l2_val
    state["r2"] = r2_val
    state["dpad"] = dpad

    just_btn9 = btn9 & (~prev_btn9)
    just_btn10 = btn10 & (~prev_btn10)
    prev_btn9 = btn9
    prev_btn10 = btn10

    cur_lt = (l2_val > 180)
    cur_rt = (r2_val > 180)
    just_lt = cur_lt and (not prev_lt)
    just_rt = cur_rt and (not prev_rt)
    prev_lt = cur_lt
    prev_rt = cur_rt

    btn_labels = []

    if just_btn10 & (0x04 | 0x08):
        state["max_speed"] = 20.0 if state["max_speed"] == 10.0 else 10.0
        btn_labels.append(f"Turbo ({state['max_speed']:.0f} rad/s)")

    # Nút X (Byte 9 bit 0x08): DỪNG KHẨN CẤP
    if just_btn9 & 0x08:
        state["emergency"] = not state["emergency"]
        if state["emergency"]:
            state["state_run"] = 0x01
            state["is_driving"] = False
            state["stop_burst"] = 5
            send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
            btn_labels.append("X [PHANH KHAN CAP]")
        else:
            btn_labels.append("X [Mo Khoa Phanh]")

    # Nút Y (Byte 9 bit 0x10): CHẠY QUỸ ĐẠO TRÒN (Mode 0x04)
    if just_btn9 & 0x10:
        state["emergency"] = False
        state["is_driving"] = False
        state["state_run"] = 0x04
        state["motion_text"] = ">>> DANG CHAY QUY DAO TRON (MODE 0x04) <<<"
        send_udp_frame(0x04, 0, 0, 0, 0, 0, 0, 0)
        btn_labels.append("Y (Quy Dao Tron 0x04)")

    # Nút A (Byte 9 bit 0x01): QUAY VỀ GỐC TỌA ĐỘ (Mode 0x05)
    if just_btn9 & 0x01:
        state["emergency"] = False
        state["is_driving"] = False
        state["state_run"] = 0x05
        state["motion_text"] = ">>> DANG QUAY VE GOC TOA DO (MODE 0x05) <<<"
        send_udp_frame(0x05, 0, 0, 0, 0, 0, 0, 0)
        btn_labels.append("A (Ve Goc Home 0x05)")

    # Nút B (Byte 9 bit 0x02): DỪNG MỀM & RESET (Mode 0x01)
    if just_btn9 & 0x02:
        state["is_driving"] = False
        state["state_run"] = 0x01
        state["stop_burst"] = 4
        state["lx"] = state["ly"] = state["rx"] = state["ry"] = 0.0
        state["motion_text"] = "DUNG MEM & RESET (MODE 0x01)"
        send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
        btn_labels.append("B (Reset Robot 0x01)")

    # Cò LT / L2: Chụp ảnh (0x07)
    if just_lt:
        send_udp_frame(0x07, 0, 0, 0, 0, 0, 0, 0)
        state["stop_burst"] = 1
        btn_labels.append("LT (Chup Anh 0x07)")

    # Cò RT / R2: Đổi Camera Trước/Sau (0x0A)
    if just_rt:
        send_udp_frame(0x0A, 0, 0, 0, 0, 0, 0, 0)
        state["stop_burst"] = 1
        btn_labels.append("RT (Doi Camera 0x0A)")

    # Nút LB / L1 (Byte 9 bit 0x40): Bắt đầu quay Video (0x08)
    if just_btn9 & 0x40:
        send_udp_frame(0x08, 0, 0, 0, 0, 0, 0, 0)
        state["stop_burst"] = 1
        btn_labels.append("LB (Quay Video 0x08)")

    # Nút RB / R1 (Byte 9 bit 0x80): Dừng quay Video (0x09)
    if just_btn9 & 0x80:
        send_udp_frame(0x09, 0, 0, 0, 0, 0, 0, 0)
        state["stop_burst"] = 1
        btn_labels.append("RB (Dung Video 0x09)")

    if btn_labels:
        state["last_btn"] = " + ".join(btn_labels)

    compute_and_update_motion()


async def control_tx_loop():
    last_logged_motion = ""
    is_daemon = ("--daemon" in sys.argv) or (not sys.stdout.isatty())
    while True:
        try:
            if state["connected"]:
                ry = state["ry"]
                if ry > 0.5:
                    state["max_speed"] = min(30.0, state["max_speed"] + 0.15)
                elif ry < -0.5:
                    state["max_speed"] = max(2.0, state["max_speed"] - 0.15)

                compute_and_update_motion()

                if is_daemon and state["motion_text"] != last_logged_motion:
                    last_logged_motion = state["motion_text"]
                    print(
                        f"[GameSir Daemon] {state['motion_text']} | "
                        f"M1:{state['w1']:+.1f} M2:{state['w2']:+.1f} "
                        f"M3:{state['w3']:+.1f} M4:{state['w4']:+.1f} | "
                        f"Phim: {state['last_btn']}",
                        flush=True,
                    )

                if state["is_driving"]:
                    send_udp_frame(
                        0x03,
                        state["w1"], state["w2"], state["w3"], state["w4"],
                        state["vx"], state["vy"], state["w"]
                    )
                elif state["state_run"] in (0x04, 0x05):
                    send_udp_frame(state["state_run"], 0, 0, 0, 0, 0, 0, 0)
                elif state["stop_burst"] > 0:
                    state["stop_burst"] -= 1
                    send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
                else:
                    drain_udp_rx()
        except Exception:
            pass
        await asyncio.sleep(0.025)


async def hud_loop():
    while True:
        try:
            status_str = "DA KET NOI (ONLINE)" if state["connected"] else "CHUA KET NOI (OFFLINE)"
            bar_len = 12

            def make_bar(val):
                pos = int((val + 1.0) / 2.0 * bar_len)
                pos = max(0, min(bar_len, pos))
                return "[" + "-" * pos + "|" + "-" * (bar_len - pos) + "]"

            mode_str = f"0x{state['state_run']:02X}"
            if state["emergency"]:
                mode_str = "EMERGENCY STOP"
            elif state["state_run"] == 0x04:
                mode_str = "QUY DAO TRON (0x04)"
            elif state["state_run"] == 0x05:
                mode_str = "VE GOC HOME (0x05)"
            elif state["is_driving"]:
                mode_str = "MANUAL DRIVE (0x03)"
            else:
                mode_str = "STANDBY STOP (0x01)"

            lines = [
                "\033[H\033[J" + "=" * 72,
                "   GAMESIR T1d -> ROBOT MECANUM (SNAP THANG +-1.00 CHUAN NUT FORM1)",
                "=" * 72,
                f" BLE: {status_str} | {state['device_name']}",
                f" UDP: {UDP_IP}:{UDP_PORT} (Pkts: {state['pkts']}) | Che do: {mode_str} | Toc do: {state['max_speed']:4.1f} rad/s",
                f" Trang thai: {state['motion_text']}",
                "-" * 72,
                " [CAN GAT ANALOG (Tam=512, Snap +-1.00)]    [VAN TOC 4 BANH (rad/s)]",
                f"  LX ({state['raw_lx']:4d}): {make_bar(state['lx'])} {state['lx']:+5.2f}     M1 (Trai-Sau)  : {state['w1']:+6.2f}",
                f"  LY ({state['raw_ly']:4d}): {make_bar(state['ly'])} {state['ly']:+5.2f}     M2 (Trai-Truoc): {state['w2']:+6.2f}",
                f"  RX ({state['raw_rx']:4d}): {make_bar(state['rx'])} {state['rx']:+5.2f}     M3 (Phai-Sau)  : {state['w3']:+6.2f}",
                f"  RY ({state['raw_ry']:4d}): {make_bar(state['ry'])} {state['ry']:+5.2f}     M4 (Phai-Truoc): {state['w4']:+6.2f}",
                f"  D-Pad: {state['dpad']} | L2: {state['l2']:3d} | R2: {state['r2']:3d} | Phim vua bam: {state['last_btn']}",
                "=" * 72,
                "  * Can Trai / D-Pad: Tien / Lui / Truot Ngang | Can Phai X: Xoay Tai Cho",
                "  * X: DUNG KHAN CAP | Y: QUY DAO TRON (0x04)  | A: VE HOME | B: RESET",
                "=" * 72
            ]
            sys.stdout.write("\n".join(lines) + "\n")
            sys.stdout.flush()
        except Exception:
            pass
        await asyncio.sleep(0.25)


async def main():
    is_daemon = ("--daemon" in sys.argv) or (not sys.stdout.isatty())
    asyncio.create_task(control_tx_loop())
    if not is_daemon:
        asyncio.create_task(hud_loop())
    target_addr = "C6:86:A1:05:51:FC"

    # Chinh thong so BLE kernel khớp voi yeu cau cua GameSir T1d (interval 8..16, timeout 400)
    # giup tranh loi 0x3e (Connection Failed to be Established) do xung dot Wi-Fi 2.4GHz
    subprocess.run(
        [
            "sudo",
            "-n",
            "sh",
            "-c",
            "echo 8 > /sys/kernel/debug/bluetooth/hci0/conn_min_interval; "
            "echo 16 > /sys/kernel/debug/bluetooth/hci0/conn_max_interval; "
            "echo 400 > /sys/kernel/debug/bluetooth/hci0/supervision_timeout",
        ],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )

    def match_gamesir(device, adv):
        d_name = (device.name or (adv.local_name if adv else "") or "").strip().lower()
        return (
            device.address.lower() == target_addr.lower()
            or "51fc" in d_name
            or "gamesir" in d_name
        )

    if is_daemon:
        print("[GameSir Daemon] Dang chay ngam cho ket noi BLE...", flush=True)

    while True:
        target_device = None
        try:
            target_device = await BleakScanner.find_device_by_filter(
                match_gamesir, timeout=3.0
            )
        except Exception as e:
            state["device_name"] = f"Loi quet BLE: {repr(e)}"
            if "InProgress" in repr(e):
                subprocess.run(
                    ["bluetoothctl", "scan", "off"],
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                )
            await asyncio.sleep(1.0)
            continue

        if not target_device:
            state["connected"] = False
            state["device_name"] = "Dang cho tay cam (Hay bat nguon GameSir T1d - 4 den nhap nhay)..."
            await asyncio.sleep(0.5)
            continue

        state["device_name"] = f"Dang ket noi {target_device.name} ({target_device.address})..."
        try:
            # Khong xoa GATT cache de ket noi tuc thi; timeout=20.0 cho lan dau luu cache
            async with BleakClient(target_device, timeout=20.0) as client:
                state["connected"] = True
                state["device_name"] = f"{target_device.name} ({target_device.address})"
                state["is_driving"] = False
                state["lx"] = state["ly"] = state["rx"] = state["ry"] = 0.0
                state["motion_text"] = "DA KET NOI - DUNG YEN (STOP)"
                send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
                await client.start_notify(CHARACTERISTIC_UUID, on_ble_notification)
                if is_daemon:
                    print(f"[GameSir Daemon] DA KET NOI: {target_device.name} ({target_device.address})", flush=True)

                while client.is_connected:
                    await asyncio.sleep(0.2)

                if is_daemon:
                    print("[GameSir Daemon] Tay cam da ngat ket noi. Dang cho ket noi lai...", flush=True)

        except Exception as e:
            state["connected"] = False
            state["is_driving"] = False
            state["lx"] = state["ly"] = state["rx"] = state["ry"] = 0.0
            state["device_name"] = f"Thử lại kết nối ({type(e).__name__})..."
            send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
            await asyncio.sleep(0.5)


if __name__ == "__main__":
    interactive = sys.stdout.isatty() and ("--daemon" not in sys.argv)
    if interactive:
        # Tam dung service ngam khi nguoi dung mo giao dien HUD tren terminal
        subprocess.run(
            ["sudo", "-n", "systemctl", "stop", "gamesir.service"],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        send_udp_frame(0x01, 0, 0, 0, 0, 0, 0, 0)
        print("\nDa dung giao dien HUD & phanh xe an toan.")
    finally:
        if interactive:
            subprocess.run(
                ["sudo", "-n", "systemctl", "start", "gamesir.service"],
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            print("Da bat lai dich vu chay ngam gamesir.service.")
