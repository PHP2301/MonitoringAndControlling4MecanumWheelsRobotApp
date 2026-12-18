# ĐẶC TẢ GIAO THỨC UDP 5001, LEASE v1 & MEDIA HTTP 8080 (FILMBOT PoC v2)

Tài liệu đồng bộ giữa 3 nền tảng: **Raspberry Pi 4 (ROS 2 Humble C++)**, **Android (`RobotCameraApp`)**, và **Windows PC (`MonitoringAndControllingRobotsApp`)**.

## 1. Tổng quan cổng mạng

| Cổng | Giao thức | Chiều | Mục đích | Ghi chú |
|---|---|---|---|---|
| `5001` | UDP | Hai chiều | Frame xe `47B`/`86B`/`5B`, Gimbal `0x20`/`0x21`, BLE `0x22`, Lease v1 JSON (`{...}`) | Dùng chung 1 socket; phân loại theo byte đầu (`0xAA` vs `{`) + độ dài + CRC16 Modbus |
| `5005` | UDP Broadcast | Hai chiều | Đồng bộ nút bấm / trạng thái `AUTO`/`MANUAL` giữa Pi, Tablet, PC | Chỉ hiển thị UI, không cấp quyền lái |
| `8000` | HTTP TCP | Pi → App | Webcam CV MJPEG Stream (`pi4_webcam_stream`, 30 FPS) | Độc lập với Camera chính |
| `8001` | UDP | App/Pi → Vision | Điều khiển phụ Auto Follow (chỉ nhận STOP khi không có Lease) | Tương thích ngược |
| `8012` | UDP | App → Pi Vision | Chọn người / xác thực mục tiêu (HMAC-SHA256 trong `FilmVision.java`) | Chống giả mạo gói chọn mục tiêu |
| `8080` | HTTP TCP | Android Streamer → Client | Live View MJPEG (`/video`) + Remote Media Gallery (`/film/list`, `/film/thumb/{id}`, `/film/file/{id}`, `/film/sha/{id}`) | Bảo vệ bằng header `X-Film-Key` |

---

## 2. Khung nhị phân trên UDP 5001

- **STX**: `0xAA`, **ETX**: `0x55`, **Byte order**: Little-Endian (`uint16`, `float32` IEEE 754).
- **CRC16 Modbus**: Init `0xFFFF`, Poly `0xA001` (bit-reflected). Vector chuẩn: ASCII `"123456789"` → **`0x4B37`**.

### 2.1. Frame điều khiển xe `47B` (App → Pi)
- `[0]` `0xAA` | `[1..2]` `SEQ` (`uint16`) | `[3]` `state_run` (`0x01`=STOP, `0x02`/`0x03`=Manual, `0x04`=Circle, `0x05`=Home, `0x06`=Target, `0x0D`=Auto Follow, `0x0E`=Stop Auto) | `[4..43]` 10 × `float32` (`set_x, set_y, set_theta, set_vx, set_vy, set_w, set_w1..w4`) | `[44..45]` `CRC16(0..43)` | `[46]` `0x55`.
- **An toàn**: `0x01` và `0x0E` luôn được Pi thực thi ngay cả khi client không giữ Lease.

### 2.2. Frame telemetry xe `86B` (Pi → App, 50 Hz)
- `[0]` `0xAA` | `[1..2]` `SEQ` (`uint16`) | `[3..82]` **20 × `float32`** | `[83..84]` `CRC16(0..82)` | `[85]` `0x55`.
- **Phân loại bắt buộc**: Kiểm tra `len == 86 && b[0] == 0xAA && b[85] == 0x55 && CRC16(83)` vì `b[1]` thuộc `SEQ` (có thể trùng `0x21`/`0x22`).
- **Bảng 20 số float chính xác** (khớp `robot_controller.cpp` dòng 429–440):

| Index | Tên trường | Đơn vị | Index | Tên trường | Đơn vị |
|---:|---|---|---:|---|---|
| `0` | `target_goal_x` (`Xd`) | m | `10` | `final_twist.omega` (`Wd`) | rad/s |
| `1` | `current_x` (`X`) | m | `11` | `current_w` (`W`) | rad/s |
| `2` | `target_goal_y` (`Yd`) | m | `12` | `ws.w1` (`W1d`, RL) | rad/s |
| `3` | `current_y` (`Y`) | m | `13` | `current_w1` (`W1`, RL) | rad/s |
| `4` | `target_goal_theta` (`Thetad`) | rad | `14` | `ws.w2` (`W2d`, FL) | rad/s |
| `5` | `current_yaw` (`Theta`) | rad | `15` | `current_w2` (`W2`, FL) | rad/s |
| `6` | `final_twist.vx` (`Vxd`) | m/s | `16` | `ws.w3` (`W3d`, RR) | rad/s |
| `7` | `current_vx` (`Vx`) | m/s | `17` | `current_w3` (`W3`, RR) | rad/s |
| `8` | `final_twist.vy` (`Vyd`) | m/s | `18` | `ws.w4` (`W4d`, FR) | rad/s |
| `9` | `current_vy` (`Vy`) | m/s | `19` | `current_w4` (`W4`, FR) | rad/s |

### 2.3. Frame yêu cầu gửi lại `5B` (App → Pi)
- `[0xAA, 0xFF, SEQ_LO, SEQ_HI, 0x55]`. `udp_node.cpp` đọc `ring_buffer_[req_seq % 256]` dưới khóa `ring_mutex_` (`NET05`).

### 2.4. Frame Gimbal `0x20` (`21B`), Gimbal Telemetry `0x21` (`24B`), BLE Status `0x22` (`9 + 6*N`, `0 <= N <= 12`)
- `0x20` (App → Pi): `[0]0xAA [1]0x20 [2..3]SEQ [4]CMD(0..9) [5..8]PAN [9..12]TILT [13..16]ROLL [17]SPEED_PCT(0|10..100) [18..19]CRC16(18) [20]0x55`.
- `0x21` (Pi → App): `[0]0xAA [1]0x21 [2..3]SEQ [4]FLAGS [5]BAT [6..17]PAN/TILT/ROLL [18]LAST_CMD [19..20]LAST_SEQ [21..22]CRC16(21) [23]0x55`.
- `0x22` (Pi → App): `[0]0xAA [1]0x22 [2..3]SEQ [4]ADAPTER_FLAGS(bit0=hci0_up, bit1=scanning, bit2=E_STOP) [5]N [6..6+6N-1]Records(dev_id, state, flags, int8 rssi_dbm, bat, err) [CRC16(6+6N)] [0x55]`.

---

## 3. Kênh Lease v1, Chế độ tự hành & LiDAR JSON trên UDP 5001

JSON phẳng UTF-8 (bắt đầu bằng `{`, tối đa `1024B`, không lồng object, token chỉ gồm `[0-9a-zA-Z_-]` ≤ 80 ký tự):

### Client → Pi
```json
{"film":1,"device":"<id>","session":"<sid>","role":"OBSERVER|OPERATOR|CAMERA","op":"HEARTBEAT|REQUEST|RELEASE|TRANSFER|MODE|FRAMING","id":"<tx_id>","value":"<val>"}
```
- `HEARTBEAT`: chu kỳ `500 ms`; gia hạn Lease TTL `1500 ms` cho đúng `owner`.
- `REQUEST`: chỉ cấp khi không bận, không E-Stop, BLE tươi (`<= 2.2s`), và Pi đã có **bằng chứng dừng vật lý** (`vehicle_stopped == true` từ `motor_speeds` ≤ 0.02 rad/s trong ≥ 500 ms + `gimbal_stopped == true` từ `film/pose_window`).
- `RELEASE` / `TRANSFER`: thu hồi quyền ngay, kích hoạt `stop_due` dừng xe + gimbal, chuyển sang `OBSERVER`.
- `MODE`: `IDLE` | `GIMBAL_ONLY` | `FOLLOW` | `ORBIT_360` → ánh xạ sang ROS 2 topic `cinematic/set_mode`.
- `FRAMING`: `LEFT` (`u=0.333`) | `CENTER` (`u=0.500`) | `RIGHT` (`u=0.667`) → ánh xạ sang ROS 2 topic `cinematic/set_framing`.

### Pi → Client
- **`ACK`**: `{"film":1,"op":"ACK","session":"<sid>","id":"<tx_id>","accepted":true|false,"reason":"..."}` (idempotent theo `id`).
- **`REJECT`**: `{"film":1,"op":"REJECT","session":"<sid>","reason":"..."}` (giới hạn 1 gói / 250 ms mỗi peer khi client không đủ quyền gửi `47B`/`0x20`).
- **`STATUS`**:
```json
{"film":1,"op":"STATUS","session":"<sid>","seq":15,"owner":"<dev>","owner_session":"<osid>","ttl_ms":1500,"vehicle_stopped":true,"gimbal_stopped":true,"mode":"IDLE","requested_mode":"IDLE","framing":"CENTER","requested_framing":"CENTER","gamesir_override":false,"person_found":false,"distance_valid":false,"distance_m":0.00,"distance_source":"NONE","lidar_state":"OFF","lidar_simulated":false,"reason":""}
```

---

## 4. Mapping ROS 2 nội bộ trên Raspberry Pi (`pi-review/`)

| Thành phần | Topic / Service ROS 2 | Vai trò |
|---|---|---|
| `udp_node` → `robot_controller` | `cmd_vel_manual`, `robot_mode`, `film/authority` (`0`=Stop, `1`=App Manual, `2`=App Auto, `3`=GameSir Manual) | Phân quyền tuyệt đối: **E-Stop > GameSir/Manual > Auto Cinematic** |
| `udp_node` ↔ `cinematic_controller_node` | `cinematic/set_mode`, `cinematic/set_framing`, `cinematic/status` | Chuyển 4 mode + 3 bố cục + phản hồi trạng thái thật (`TARGET_LOST`, `SAFETY_STOP`) |
| `udp_node` ← `target_perception_node` | `/perception/target_state` (15 float: `[0] person_found`, `[14] distance_valid`, `[1] distance_m`, `[10] speed_scale`, `[11] hard_stop`) | Tách bạch phát hiện người và khoảng cách LiDAR hợp lệ |
| `ble_hub_node` → `udp_node` | `film/gamesir_override`, `film/pose_window`, `ble/devices_status`, `gimbal/telemetry` | Ưu tiên tay cầm vật lý & cung cấp bằng chứng dừng gimbal |
