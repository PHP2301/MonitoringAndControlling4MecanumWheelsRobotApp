# BÁO CÁO TỔNG HỢP: NHỮNG GÌ ĐÃ LÀM & NHỮNG ĐIỀU BẤT CẬP / CHƯA THỂ LÀM (FILMBOT PoC)

- **Dự án:** Hệ thống Robot Quay phim Tự hành 4 bánh Mecanum + Gimbal DJI RS 3 Mini (Autonomous Cinematic Robot — PoC)
- **Ngày lập báo cáo:** 18/12/2026
- **Phạm vi đối chiếu:** Đặc tả 23 trang *Phân hệ Ứng dụng điều khiển, Truyền thông đa thiết bị & Media (`T2-A01..T2-A05`, `T2-B01..T2-B02`, `APP-T01..APP-T21`, `G-T08/G-T09`, `TEST05`)*

---

## PHẦN 1 — TOÀN BỘ NHỮNG GÌ ĐÃ HOÀN THÀNH & ĐÃ XÁC MINH

### 1.1. Raspberry Pi 4 — ROS 2 Humble C++ (Bản vá staging tại `pi-review/`)
> Lưu ý an toàn: Toàn bộ bản vá được chuẩn bị sạch trong `pi-review/` (không dùng phụ thuộc JSON ngoài), **chưa ghi đè trực tiếp** vào `~/auto_nav_ws` trên Pi để đảm bảo an toàn vận hành.

- **Lease v1 độc quyền & an toàn (`T2-A01` / `AUTH01`):**
  - `pi-review/src/my_robot_communication/include/my_robot_communication/protocol/film_lease.hpp`:
    - Quản lý phiên theo `device` + `session` trên UDP `5001` (Heartbeat `500 ms`, TTL `1500 ms`, `REQUEST`, `RELEASE`, `TRANSFER` đặt chỗ `10 s`, bảng `replies[id]` idempotent chống lặp lệnh).
    - Hỗ trợ đầy đủ lệnh **`MODE`** (`IDLE`, `GIMBAL_ONLY`, `FOLLOW`, `ORBIT_360`) và **`FRAMING`** (`LEFT`, `CENTER`, `RIGHT`).
    - Yêu cầu **bằng chứng dừng vật lý** từ `motor_speeds` (`≤ 0.02 rad/s` liên tục `≥ 500 ms`) và `film/pose_window` trước khi cấp/chuyển quyền.
    - Bổ sung gói **`REJECT`** trả lý do từ chối rõ ràng (giới hạn 1 gói / 250 ms mỗi peer) khi client không giữ quyền gửi `47B` hoặc `0x20`.
    - Bổ sung trường tóm tắt **LiDAR C1M1** (`person_found`, `distance_valid`, `distance_m`, `distance_source`, `lidar_state`, `lidar_simulated`) kèm tự xóa dữ liệu quá hạn (`STALE` > 1.5 s) trong `STATUS`.
    - Tích hợp sẵn **SHA-256 & HMAC-SHA256** chuẩn (header-only, 0 thư viện ngoài) cho tùy chọn xác thực phiên **`NET09`** (bật qua tham số ROS 2 `film_hmac_secret`).
- **UDP Bridge & Mutex (`NET05` / `APP-T10`):**
  - `pi-review/src/my_robot_communication/src/nodes/udp_node.cpp`: Bổ sung khóa riêng `ring_mutex_` cho bộ đệm gửi lại `5B`; nối topic `cinematic/set_mode`, `cinematic/set_framing`, `cinematic/status`, `/perception/target_state`, `film/gamesir_override`; cho phép `STOP` (`0x01`/`0x0E`/`0x00`) đi qua kể cả khi không giữ Lease.
- **Điều phối 4 chế độ & 3 bố cục (`T2-B01`):**
  - `pi-review/src/my_robot_controller/src/cinematics/cinematic_controller_node.cpp`: Gỡ giới hạn chỉ cho `FOLLOW` khi `authority == 2` (nay mở đủ `GIMBAL_ONLY`, `FOLLOW`, `ORBIT_360`) và bổ sung subscriber `cinematic/set_framing`.
- **Tay cầm GameSir T1d ưu tiên vật lý & nút chụp ảnh / quay video (`APP-T06`):**
  - `gamesir_driver.hpp`, `gamesir_driver.cpp`, `ble_hub_node.cpp`, `robot_controller.cpp`:
    - Khôi phục ưu tiên **E-Stop > GameSir Manual (`authority=3`) > Auto Cinematic (`authority=2`)**.
    - Gán nút vai trên GameSir T1d phát đồng bộ UDP `5005` sang Android Camera: **`L2` = Chụp ảnh (`TAKE_PHOTO`)**, **`L1` = Bắt đầu quay (`START_RECORD`)**, **`R1` = Dừng quay (`STOP_RECORD`)**, **`R2` = Đổi Camera (`SWITCH_CAMERA`)**, **`C1/C2` = Turbo (`7.5 ↔ 15 rad/s`)**.
- **Unit test C++ mở rộng:**
  - `pi-review/test_lease.cpp`: Kiểm thử Lease, `MODE`, `FRAMING`, `REJECT`, `GameSir override`, LiDAR stale, `ring_mutex_` đa luồng (`APP-T10`), 5 vector CRC16 (`APP-T09`) và vector HMAC-SHA256 (`NET09`).

### 1.2. Ứng dụng Windows PC C# WinForms (`MonitoringAndControllingRobotsApp`)
- **Lease v1 & Event Logger (`T2-A01`, `TEST04`):** `FilmSessionClient.cs` — vai trò `OBSERVER`/`OPERATOR`/`CAMERA`, công tắc `Lease chặt`, retry 4×500 ms, chặn lái/gimbal khi mất quyền (luôn giữ `STOP`/`E-Stop`), ký HMAC-SHA256 tùy chọn, đo RTT/Jitter/Packet Loss `86B`, xuất Event Log CSV/JSONL.
- **Remote Media Gallery (`T2-A02`):** `RemoteMediaGalleryControl.cs` — tab **Gallery** kết nối HTTP `8080` bằng `X-Film-Key`, xem danh sách/thumbnail, **tải Resume `.part` (`Range 206` + `ETag`/`If-Match` `412`) + xác minh `SHA-256`**, giới hạn băng thông `1 MiB/s` (`TEST05`), **LRU Cache** cục bộ `128/512/2048 MB` cô lập khỏi bản gốc.
- **Dual Video 4 bố cục (MJPEG + RTSP/H.264) & LiDAR (`T2-A03`, `T2-A04`, `T2-B01`):** `DualVideoAndDiagnosticsControl.cs` — tab **Video & Mạng** với `IVideoSourceAdapter` hỗ trợ đồng thời **HTTP MJPEG** (`IndependentMjpegReceiver`) và **RTSP/H.264 thấp trễ** (`RtspLibVlcAdapter` qua `LibVLCSharp` `--network-caching=80 --live-caching=80 --rtsp-tcp`, tự chọn theo URL `rtsp://`), 4 bố cục (`Main Full`, `Web Full`, `Split`, `PiP`), điều khiển 4 Mode + 3 Framing, hiển thị LiDAR tách bạch `person_found` vs `distance_valid` (kèm mô phỏng có nhãn `[MÔ PHỎNG — KHÔNG PHẢI C1M1 THẬT]`).
- **Build & Smoke test:** Build sạch **`0 Error(s)`**, tạo `MonitoringAndControlling4MecanumWheelsRobotApp.exe` và đã mở chạy thử thành công không crash.

### 1.3. Ứng dụng Android Java (`RobotCameraApp`)
- Đã hoàn thiện toàn bộ cụm `FilmSession`, `FilmArchive`/`FilmRange` (HTTP `8080` MediaStore + Range `206` + `ETag` + `SHA-256` + `X-Film-Key`), `FilmLibrary` (Remote Gallery + Resume + LRU), `FilmControllerView`/`FilmCameraPages` (Dual Video 4 bố cục), `FilmVision` (HMAC UDP `8012`), `MainActivityGamepad` (nút chụp/quay/đổi cam + lái + gimbal).
- Mới bổ sung vào `FilmSession.java`: phân tích `REJECT`, hiển thị LiDAR C1M1 & `gamesir_override`, đo UDP RTT/Jitter, xuất Event Log `TEST04` CSV và ký **HMAC-SHA256** đồng nhất với Pi & Windows.
- **Build:** `.\gradlew.bat assembleDebug --no-daemon` → **`BUILD SUCCESSFUL`**, xuất bản ra `app-debug.apk` và `C:\Users\ACER\Desktop\RobotCamera.apk`.

### 1.4. Kiểm thử tự động đã chạy & ĐẠT 100%
Chạy qua `docs/filmbot/tools/run_3platform_tests.ps1`:
- **CRC16 Modbus đồng nhất (`APP-T09`):** Khớp tuyệt đối trên **C#**, **Java (`javac`)** và **Python**:
  - `"123456789"` = **`0x4B37`**
  - `0x20` (`21B`) = **`0x58c3`**, `0x21` (`24B`) = **`0x194e`**, `0x22` (`21B`, RSSI âm `-65`/`-52`) = **`0x1071`**, `47B` = **`0x4d51`**
- **HMAC-SHA256 `NET09` đồng nhất:** Khớp tuyệt đối trên **C#**, **Java** và **Python**: **`22bd047105c9ac20`**
- **Windows Unit Tests:** `CS_LEASE_SESSION_OK`, `CS_GALLERY_RESUME_LRU_OK`, `ALL_WINDOWS_TESTS_PASSED`.
- **ePTZ P2 Prototype (ngoài phạm vi PoC):** `EPTZ_P2_PROTOTYPE_SELF_TEST_OK`.

### 1.5. Bộ tài liệu & công cụ đo thực địa (`docs/filmbot/`)
- `docs/filmbot/app_udp_protocol_spec_v2.md` (đặc tả đầy đủ UDP `5001`, 20-float, Lease v1, ROS 2 mapping)
- `docs/filmbot/NET09_Security_Design_and_Tests.md` (ma trận RBAC, thiết kế bảo mật, test case `APP-T19`)
- `docs/filmbot/VideoSourceAdapter_and_LiveView_Design.md` (`VideoSourceAdapter`, đo Glass-to-Glass, checklist Clean HDMI Out)
- `docs/filmbot/Nghiem-thu-FILMBOT-2026-12-18.md` (bảng trạng thái 21 bài `APP-T01..T21`)
- `docs/filmbot/tools/`: `run_3platform_tests.ps1`, `FilmBotWinTests.cs`, `FilmBotJavaCrcTest.java`, `tc_netem_test.sh`, `wifi_band_load_test.py`, `ePTZ_prototype.py`.

---

## PHẦN 2 — NHỮNG ĐIỀU BẤT CẬP & CÁC HẠNG MỤC KHÔNG THỂ LÀM / CHƯA THỂ CHỐT

Các mục dưới đây **cố tình ghi nhận trung thực là Chưa kết luận / Bất cập**, tuyệt đối không điền số giả hay đánh dấu Đạt khi chưa có bằng chứng thực tế:

| STT | Hạng mục / Bất cập | Nguyên nhân kỹ thuật thực tế | Cách xử lý / Hướng khắc phục đề xuất |
|---:|---|---|---|
| **1** | **Lỗi treo Bluetooth `hci0` trên Raspberry Pi 4 (`Connection timed out (110)` → `Powered: no`)** | Pi 4 dùng `dtoverlay=miniuart-bt` chạy Bluetooth qua `/dev/ttyS0` (nhường `/dev/ttyAMA0` cho `uart_node`) nhưng thiếu khóa xung `core_freq`. Khi tải CPU thay đổi, baudrate mini-UART bị trôi làm treo cứng chip BT Broadcom → cả GameSir T1d và DJI RS 3 Mini cùng rớt kết nối. Ngoài ra `ble_core.cpp` cũ đọc cache BlueZ và nuốt lỗi `Connect` nên log vẫn lặp giả như đang kết nối. | Đã hướng dẫn thêm `core_freq=500` & `core_freq_min=500` vào `/boot/firmware/config.txt` và `sudo reboot`. Về lâu dài nên dùng **USB Bluetooth 5.0 dongle** hoặc chuyển `uart_node` sang `dtoverlay=uart3` để trả `/dev/ttyAMA0` cho Bluetooth. |
| **2** | **Chưa triển khai và chạy thử `pi-review/` trực tiếp lên Raspberry Pi `192.168.2.93`** | Máy Windows phát triển hiện không ping tới được `192.168.2.93` (khác mạng/không mở SSH key tự động) và chưa cài trình biên dịch `g++` cục bộ trên Windows để biên dịch `test_lease.cpp`. | Copy thư mục `pi-review/` sang Pi, chạy `g++ -std=c++17 -O2 -pthread -I pi-review/src/my_robot_communication/include pi-review/test_lease.cpp -o /tmp/test_lease && /tmp/test_lease`, sau đó build trên bản sao workspace ROS 2 (giữ an toàn `~/auto_nav_ws`). |
| **3** | **Chưa cài đặt APK mới lên Tablet Android** | Lệnh `adb devices` không thấy thiết bị nào kết nối cáp USB tại thời điểm build. | Cắm cáp USB bật USB Debugging trên Tablet rồi chạy `adb install -r "C:\Users\ACER\Desktop\RobotCamera.apk"`. |
| **4** | **Chưa nghiệm thu được `APP-T20` (RPLIDAR C1M1 thật)** | Chưa có phần cứng cảm biến RPLIDAR C1M1 gắn trên robot. | Phần mềm & UI đã sẵn sàng nhận `/perception/target_state` (`[0]` vs `[14]`) và có chế độ `[MÔ PHỎNG]` để kiểm tra giao diện; khi có C1M1 thật chỉ cần bật `enable_lidar_safety:=true` và chạy lại biên bản `APP-T20`. |
| **5** | **Chưa có số đo thực địa 30 phút Wi-Fi 2.4 GHz vs 5 GHz (`G-T08`, `G-T09`) & gây lỗi mạng `tc/netem` (`APP-T19`)** | Bắt buộc phải đo trực tiếp trên mạng Wi-Fi thật với Pi + BLE đang chạy trong đủ 30 phút mỗi băng tần; không thể giả lập trên 1 máy Windows. | Đã viết sẵn `wifi_band_load_test.py` (tự xuất CSV p50/p95/max RTT, Jitter, Loss) và `tc_netem_test.sh` (tự động khôi phục qdisc bằng `trap`). |
| **6** | **Chưa đo độ trễ Glass-to-Glass `< 300 ms` (`APP-T18`) & chưa tích hợp máy ảnh Clean HDMI thật / WebRTC** | (a) Không có máy ảnh thật (Sony/Canon Clean HDMI + bộ capture/RTSP encoder); (b) **WebRTC** yêu cầu dựng thêm Signaling Server (TURN/STUN/SDP) và thư viện native nặng trên cả Android lẫn `.NET Framework 4.7.2` (không có sẵn gói chuẩn nhẹ như `LibVLCSharp`), vượt phạm vi PoC ưu tiên LAN; (c) Android mới có MJPEG, Windows đã hỗ trợ cả **MJPEG + RTSP/H.264 (`LibVLCSharp`)**. | Dùng **MJPEG** làm baseline PoC và **RTSP/H.264 (`LibVLCSharp`)** trên Wi-Fi 5 GHz khi gắn encoder HDMI; đo độ trễ thực bằng phương pháp chụp đồng hồ bấm giờ trong `VideoSourceAdapter_and_LiveView_Design.md`. |
| **7** | **Chưa có số đo dừng cơ khí vật lý thực địa (`APP-T04`, `APP-T05`, `APP-T06`, `APP-T21 / TEST05`)** | Theo quy định an toàn trong đặc tả, ACK hay setpoint = 0 không được coi là bằng chứng dừng vật lý — cần quay video/đo thực tế trên xe Mecanum và DJI RS 3 Mini (xác nhận dừng trong `≤ 350 ms` khi nhả nút, mất Wi-Fi, hoặc mất focus). | Thực hiện trực tiếp trên sân thử với xe + DJI RS 3 Mini ở chế độ M2 (PTF), kèm xuất CSV Event Log `TEST04` từ cả Android và Windows. |
| **8** | **Xác thực HMAC-SHA256 `NET09` mới áp dụng cho kênh JSON Lease v1 (chưa đổi cấu trúc gói nhị phân `47B`/`0x20`)** | Thêm trường HMAC vào gói nhị phân `47B`/`0x20` sẽ phá vỡ chiều dài cố định `47B`/`21B` và làm mất tương thích ngược với firmware/app cũ đang chạy trên Pi. | Giữ tương thích ngược 100% cho `47B`/`0x20`, xác thực phiên bằng HMAC-SHA256 trên kênh Lease v1 (bật bằng `film_hmac_secret`) kết hợp khóa `peer + session + SEQ` và `X-Film-Key` cho HTTP `8080`. |
| **9** | **Một số file nhị phân/tạm chưa dọn trong thư mục làm việc** | Thư mục gốc còn chứa nhiều bản APK cũ (`FILMBOT-*.apk`), file `.tar.gz`/`.tgz` và `WebPlayerHtml.class` phát sinh từ các đợt thử trước. | Chỉ stage và commit các file mã nguồn & tài liệu sạch lên GitHub, tránh đẩy file nén/APK rác làm phình lịch sử git. |
