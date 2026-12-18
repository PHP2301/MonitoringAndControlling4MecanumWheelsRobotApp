# BÁO CÁO BÀN GIAO & NGHIỆM THU PHÂN HỆ ỨNG DỤNG ĐIỀU KHIỂN, TRUYỀN THÔNG & MEDIA (FILMBOT PoC)

- **Ngày cập nhật:** 18/12/2026
- **Quy ước trạng thái trung thực:**
  - **Đạt (Mã nguồn / Build / Ngoại tuyến):** Đã hoàn thiện mã nguồn, biên dịch thành công và vượt qua kiểm thử tự động trên máy phát triển.
  - **Chưa kết luận (Chờ phần cứng thật / C1M1 / RF 30 phút):** Yêu cầu chạy trực tiếp trên Raspberry Pi `192.168.2.93`, xe Mecanum, DJI RS 3 Mini, GameSir T1d, LiDAR RPLIDAR C1M1 hoặc mạng Wi-Fi thực địa. **Không thay số đo bằng số mục tiêu.**

---

## 1. Kết quả Build & Sản phẩm bàn giao

| Nền tảng | Sản phẩm | Lệnh build | Kết quả |
|---|---|---|---|
| **Windows C# WinForms (`.NET 4.7.2`)** | `MonitoringAndControllingRobotsApp\bin\Debug\MonitoringAndControlling4MecanumWheelsRobotApp.exe` | `dotnet build ... /p:GenerateResourceMSBuildRuntime=CurrentRuntime /p:GenerateResourceMSBuildArchitecture=CurrentArchitecture` | **Đạt (0 Error, smoke-launch OK)** |
| **Android Java (`RobotCameraApp`)** | `RobotCameraApp\app\build\outputs\apk\debug\app-debug.apk` & `C:\Users\ACER\Desktop\RobotCamera.apk` | `.\gradlew.bat assembleDebug --no-daemon` | **Đạt (BUILD SUCCESSFUL)** (`adb devices` trống khi kiểm tra nên chưa cài qua USB) |
| **Raspberry Pi ROS 2 C++ (`pi-review/`)** | `film_lease.hpp`, `udp_node.cpp`, `cinematic_controller_node.cpp`, `ble_hub_node.cpp`, `robot_controller.cpp`, `test_lease.cpp` | Chờ copy sang Pi & chạy `colcon build` + `g++ test_lease.cpp` | **Sẵn sàng triển khai lên Pi** (chưa đụng `~/auto_nav_ws` trên Pi) |

---

## 2. Kết quả kiểm thử tự động 3 nền tảng (`docs/filmbot/tools/run_3platform_tests.ps1`)

| Kiểm thử | Kết quả thực tế |
|---|---|
| **CRC16 Modbus đồng nhất (`APP-T09`)** | **Đạt**: `"123456789" = 0x4B37`, `0x20 = 0x58C3`, `0x21 = 0x194E`, `0x22 = 0x1071`, `47B = 0x4D51` — khớp tuyệt đối giữa **C#**, **Java (`javac`)**, **Python** (và trùng vector trong `pi-review/test_lease.cpp`). |
| **Windows `FilmSessionClient` Lease v1 (`APP-T01..06`, `AUTH01`)** | **Đạt**: Observer bị chặn lái; Owner có TTL được phép lái; `GameSirOverride` và `SAFETY_STOP` chặn App; `REJECT` được phân tích & ghi Event Log `TEST04`. |
| **Windows `RemoteMediaClient` & `MediaLruCache` (`APP-T11..14`)** | **Đạt**: Thiếu `X-Film-Key` → `403`; `.part` Resume `Range 206` + `ETag` + xác minh `SHA-256`; LRU cache tự xóa tệp cũ nhất khi vượt quota mà không đụng bản gốc. |
| **ePTZ P2 Prototype (`T2-A05` P2, ngoài PoC)** | **Đạt** (`EPTZ_P2_PROTOTYPE_SELF_TEST_OK`). |

---

## 3. Bảng nghiệm thu theo hạng mục đặc tả PDF (`T2-A01..T2-B02`, `APP-T01..T21`)

| Mã hạng mục / Test | Nội dung | Pi C++ (`pi-review/`) | Android (`RobotCameraApp`) | Windows (`WinForms`) | Trạng thái tổng |
|---|---|---|---|---|---|
| `T2-A01` / `APP-T01..05` | Multi-Device Roles, Lease v1 (TTL 1.5s, 500ms HB, REQUEST/RELEASE/TRANSFER, `REJECT`, 20-float) | Đạt (mã nguồn) | Đạt (đã build APK) | Đạt (đã build EXE + test) | **Đạt (Ngoại tuyến)** — Chờ test 3 máy trên Pi |
| `APP-T06` | Ưu tiên an toàn `E-Stop > GameSir > Auto Cinematic` | Đạt (`ble_hub_node` + `udp_node` + `robot_controller`) | Đạt (`FilmSession`) | Đạt (`FilmSessionClient` test) | **Đạt (Mã nguồn)** — Chờ test tay cầm thật |
| `T2-A02` / `APP-T11..14` | Remote Media Gallery (`list`/`thumb`/`file` Range 206 + `ETag` + `SHA-256` + LRU Cache) | — | Đạt (`FilmArchive`/`FilmLibrary`) | Đạt (`RemoteMediaGalleryControl` + test) | **Đạt (Ngoại tuyến)** — Chờ test 2 máy Wi-Fi thật |
| `T2-A03` / `APP-T15` | Dual Video độc lập 4 bố cục (`Main Full`, `Web Full`, `Split`, `PiP`) | — | Đạt (`FilmCameraPages`) | Đạt (`DualVideoAndDiagnosticsControl`) | **Đạt (Mã nguồn/Build)** — Chờ test 2 luồng sống |
| `T2-A04` / `TEST01,02,04` | Chẩn đoán mạng (RTT/Jitter/Loss/FPS/Bitrate), Event Log `TEST04`, thiết kế Live View & Clean HDMI | Đạt (`STATUS` seq/RTT) | Đạt (`FilmSession` RTT/Log CSV) | Đạt (`DualVideoAndDiagnosticsControl` + Export CSV/JSONL) | **Đạt (Ngoại tuyến)** — Độ trễ Glass-to-Glass chờ đo thực địa |
| `T2-A05` / `NET09` / `APP-T19` | Bảo mật phiên, ma trận phân quyền, `X-Film-Key`, HMAC 8012, `tc/netem` script, ePTZ P2 | Đạt (`REJECT` + rate limit) | Đạt (`X-Film-Key`, `FilmVision` HMAC) | Đạt (`X-Film-Key`, `NET09_Security_Design_and_Tests.md`) | **Đạt (Thiết kế/Ngoại tuyến)** — Chờ chạy `tc_netem_test.sh` trên Pi |
| `NET05` / `APP-T09..10` | Đồng bộ CRC16 3 nền tảng + khóa `ring_mutex_` cho bộ đệm `5B` | Đạt (`udp_node.cpp` + `test_lease.cpp`) | Đạt (Java vector khớp) | Đạt (C# vector khớp) | **Đạt (Ngoại tuyến)** — Chờ chạy `test_lease` trên Pi |
| `T2-B01` / `APP-T20` | 4 Mode Cinematic (`IDLE`, `GIMBAL_ONLY`, `FOLLOW`, `ORBIT_360`), 3 Framing (`L/C/R`), LiDAR `[0]` vs `[14]`, `LIDAR_SLOW` vs `SAFETY_STOP` | Đạt (`cinematic_controller_node` + `udp_node`) | Đạt (`FilmSession`) | Đạt (`DualVideoAndDiagnosticsControl` + mô phỏng `[MÔ PHỎNG]`) | **Chưa kết luận (`APP-T20` chờ RPLIDAR C1M1 thật)** |
| `T2-B02` / `APP-T21` / `TEST05` / `G-T08..09` | Kiểm thử tải song song, Wi-Fi 2.4 GHz vs 5 GHz 30 phút, đo dừng vật lý thực địa | Sẵn sàng (`wifi_band_load_test.py`) | Sẵn sàng | Sẵn sàng (throttle `1 MiB/s`) | **Chưa kết luận (Chờ chạy 30 phút thiết bị thật)** |

---

## 4. Lệnh chạy nghiệm thu trực tiếp trên Raspberry Pi (`192.168.2.93`)

```bash
# 1) Copy thư mục pi-review/ sang Pi rồi kiểm thử unit test C++ (Lease + Mode + Framing + CRC + Mutex)
g++ -std=c++17 -O2 -pthread -I pi-review/src/my_robot_communication/include pi-review/test_lease.cpp -o /tmp/test_lease && /tmp/test_lease

# 2) Build & áp dụng vào bản sao workspace trên Pi trước khi thay ~/auto_nav_ws
# (Giữ nguyên quy trình thử nghiệm an toàn như ~/filmbot_lease_p0_03)

# 3) Chạy đo tải 30 phút 5 GHz (G-T09 / TEST05) từ PC:
python docs/filmbot/tools/wifi_band_load_test.py --pi 192.168.2.93 --duration 1800 --band 5GHz --stream http://192.168.2.93:8000/stream --out gt09_5ghz.csv

# 4) Gây lỗi mạng an toàn (TEST03 / APP-T19) trên Pi (tự động khôi phục khi kết thúc):
sudo bash docs/filmbot/tools/tc_netem_test.sh wlan0 60 20 5 5 60
```
