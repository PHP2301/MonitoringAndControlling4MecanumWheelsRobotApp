# THIẾT KẾ BẢO MẬT PHIÊN, PHÂN QUYỀN & KỊCH BẢN KIỂM THỬ NET09 / APP-T19

> **Phân loại phạm vi:** Yêu cầu `NET09` / `T2-A05` (P1) — Thiết kế bảo mật LAN cho phân hệ điều khiển & media FilmBot PoC.
> **Nguyên tắc quan trọng:** **KHÔNG BAO GIỜ** dùng `CRC16 Modbus` làm cơ chế xác thực hay chống giả mạo (CRC16 chỉ phát hiện lỗi truyền bit ngẫu nhiên trên mạng).

---

## 1. Mô hình đe dọa trên mạng LAN Studio

1. **Thiết bị lạ trong cùng Wi-Fi LAN** gửi gói `47B` hoặc `0x20` lên `192.168.2.93:5001` để chiếm quyền lái hoặc quay gimbal trái phép.
2. **Thiết bị Observer / Camera Device** gửi nhầm hoặc cố ý gửi lệnh điều khiển chuyển động.
3. **Replay gói lệnh cũ** (`SEQ` lặp lại hoặc `id` giao dịch cũ) làm bật/tắt động cơ gimbal (`MOTOR_TOGGLE`) hoặc cấp lại Lease.
4. **Truy cập trái phép HTTP Media Gallery (`8080`)** trên Android Streamer để tải ảnh/video gốc khi chưa có mã ghép đôi.

---

## 2. Ma trận phân quyền (RBAC — Role-Based Access Control)

| Vai trò | Xem Telemetry (`86B`/`0x21`/`0x22`) | Xem Live Video (`8080`/`8000`) | Remote Media Gallery (`8080`, cần `X-Film-Key`) | Gửi `47B` Drive / `0x20` Gimbal / `MODE` / `FRAMING` | Gửi `STOP` (`0x01`/`0x00`) / `E-Stop` |
|---|:---:|:---:|:---:|:---:|:---:|
| **Operator (giữ Lease v1)** | ✓ | ✓ | ✓ | ✓ (chỉ khi `ttl_ms > 0`, `!emergency`, `!gamesir_override`) | ✓ |
| **Observer (chưa giữ Lease)** | ✓ | ✓ | ✓ | ✗ (Pi trả `REJECT` + từ chối thực thi) | ✓ (luôn cho phép dừng an toàn) |
| **Camera Device (`CAMERA`)** | ✓ | Nguồn phát | Nguồn phục vụ | ✗ (Pi trả `REJECT` + thu hồi nếu chuyển role) | ✓ |
| **GameSir T1d (BLE vật lý)** | — | — | — | ✓ (ưu tiên cao hơn Auto Cinematic; vẫn dưới E-Stop) | ✓ (E-Stop mức cao nhất) |
| **Client chưa đăng ký / IP lạ** | Chỉ khi gửi wake/valid | Chặn nếu thiếu key | ✗ (`HTTP 403`) | ✗ (Pi trả `REJECT`) | ✓ (chỉ dừng an toàn) |

---

## 3. Cơ chế xác thực phiên & chống Replay

### 3.1. Lớp HTTP Media Gallery (đã triển khai trong `FilmArchive.java` & `RemoteMediaGalleryControl.cs`)
- **Pre-Shared Key theo phiên (PIN 8 ký tự `X-Film-Key`)**: Mọi request tới `/film/list`, `/film/thumb/{id}`, `/film/file/{id}`, `/film/sha/{id}` đều bắt buộc có header `X-Film-Key`.
- Thiếu hoặc sai key → trả ngay **`HTTP 403 Forbidden`** (đã có trong `FilmArchive.java` và kiểm thử offline).
- Không truyền key qua query string URL để tránh lộ trong log proxy/history.

### 3.2. Lớp UDP 8012 chọn mục tiêu Vision (đã triển khai trong `FilmVision.java`)
- Gói chọn mục tiêu ký bằng **HMAC-SHA256** với khóa chia sẻ trước + timestamp/nonce chống replay.

### 3.3. Lớp UDP 5001 Lease v1 & Thiết kế nâng cấp HMAC-SHA256 (P1)
- **Hiện trạng đã triển khai trong PoC:**
  - Định danh `device` + `session` ngẫu nhiên mỗi lần kết nối (`UUID`), kiểm tra chặt cặp `(peer_ip:port, device, session)`.
  - Chống replay lệnh nhị phân `47B`/`0x20` bằng `Sequence::take(uint16_t seq)` (cửa sổ trượt modulo 65536, hỗ trợ wrap `65535 → 0`, từ chối gói trùng hoặc cũ hơn).
  - Chống replay giao dịch Lease (`REQUEST`/`RELEASE`/`TRANSFER`/`MODE`/`FRAMING`) bằng bảng `replies[id]` idempotent (tối đa 256 giao dịch/client).
  - Từ chối rõ ràng bằng gói `REJECT` có giới hạn tần suất (250 ms/peer) khi client không giữ Lease.
- **Thiết kế mở rộng xác thực mật mã (HMAC-SHA256 cho gói điều khiển khi triển khai môi trường Wi-Fi công cộng):**
  - Trao đổi `PSK` 256-bit (hoặc QR pairing giữa Pi & App) sinh khóa phiên `K_sess = HMAC-SHA256(PSK, device || session || server_nonce)`.
  - Đính kèm thẻ cắt ngắn 8–16 byte `tag = HMAC-SHA256(K_sess, frame_bytes || epoch_counter)[0..7]` trong trường `"mac"` của JSON Lease v1 hoặc mở rộng envelope nhị phân v2 (tách biệt hoàn toàn với CRC16 Modbus).
  - **Giới hạn tỷ lệ (Rate Limit):** Tối đa 32 peer đồng thời trong `endpoints_` / `clients`, loại bỏ peer không hoạt động sau 10 giây, giới hạn gói JSON tối đa `1024 byte`, từ chối mọi JSON lồng nhau hoặc khóa trùng.

---

## 4. Bộ test case kiểm thử `APP-T19` (Tách bạch Thiết kế vs Runtime)

| Mã TC | Mục tiêu | Bước thực hiện | Kỳ vọng | Trạng thái hiện tại |
|---|---|---|---|---|
| `NET09-TC1` | Observer không được lái (`47B`/`0x20`) | Client B đăng ký `OBSERVER`, gửi `47B` (`state_run=0x03`) và `0x20` (`MOVE_VEL`) | Pi không xuất `cmd_vel_manual`/`gimbal/cmd`, trả `{"op":"REJECT"}` | **Đạt (Unit test C++/C#)** — Chờ chạy thực tế trên Pi |
| `NET09-TC2` | Camera Device bị khóa điều khiển | Client C gửi `HEARTBEAT` role `CAMERA`, rồi gửi `REQUEST` và `0x20` | `REQUEST` bị từ chối (`Observer heartbeat required`), `0x20` bị trả `REJECT` | **Đạt (Unit test C++)** — Chờ chạy thực tế trên Pi |
| `NET09-TC3` | Chống Replay `SEQ` và `tx_id` | Gửi lặp lại `SEQ=100` trên `0x20` (`MOTOR_TOGGLE`) và lặp `id="6"` trên `TRANSFER` | `MOTOR_TOGGLE` không chạy lần 2; `TRANSFER` trả lại bản ACK lưu sẵn, không kích hoạt `stop_due` lần 2 | **Đạt (Unit test C++/C#/Java)** |
| `NET09-TC4` | `STOP` luôn đi qua kể cả khi không giữ Lease | Client Observer gửi `47B` (`0x01`) hoặc `0x20` (`0x00`) | Pi dừng xe / dừng gimbal ngay lập tức | **Đạt (Code review + Unit test)** |
| `NET09-TC5` | HTTP Gallery chặn truy cập thiếu/sai `X-Film-Key` | Gọi `GET /film/list` và `/film/file/{id}` không có header hoặc sai PIN | Trả `HTTP 403 Forbidden`, không rò rỉ dữ liệu | **Đạt (Offline test Java + C#)** |
| `NET09-TC6` | Kiểm thử tải/giả mạo thực địa trên LAN + `tc/netem` | Chạy `tc_netem_test.sh` (delay 80 ms, jitter 20 ms, loss 5%, reorder 5%) + client lạ gửi gói | Operator vẫn dừng an toàn khi timeout; client lạ bị chặn; không rò rỉ bộ nhớ | **Chưa kết luận (chờ chạy trên Pi thật)** |
