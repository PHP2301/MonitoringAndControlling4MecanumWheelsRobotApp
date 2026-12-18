# FILMBOT — bản thử Lease trên Pi

Máy pi4-robotmecanum, ROS 2 Humble. Bản sao thử ở ~/filmbot_lease_p0_03. Không thay đổi ~/auto_nav_ws, không khởi động node. Hai thư mục dùng cho lần thử trước có thể chưa hoàn chỉnh. Không dùng các bản p0_01 hoặc p0_02.

## Cách hoạt động

- udp_node nhận JSON FilmSession từ Android và gói nhị phân cũ trên UDP 5001. Chỉ một endpoint IP và cổng gắn với device/session có quyền chuyển động. HEARTBEAT mỗi 500 ms, Lease tối đa 1.500 ms. Nhận lại id giao dịch đã xử lý sẽ trả ACK đã lưu trong bộ nhớ phiên. STATUS xác nhận chủ quyền. STOP vẫn được phép khi không giữ quyền.
- Nhả, chuyển, hết hạn hoặc BLE báo dừng sẽ thu hồi quyền và yêu cầu dừng. Chuyển quyền dành chỗ tối đa 10 giây cho đúng phiên Observer. Máy nhận phải xin quyền sau khi đủ bằng chứng dừng, không tự chạy. Trường hợp không đủ phản hồi thì từ chối cấp quyền kể cả lần xin đầu tiên.
- Kiểm tra trực tiếp bốn tốc độ trên motor_speeds. Mỗi giá trị phải hữu hạn và có độ lớn không quá 0,02 rad/s. Tối thiểu ba mẫu, khoảng cách tối đa 300 ms và cửa sổ ít nhất 500 ms. Thời gian dựa trên lúc nhận ROS do topic thiếu timestamp nguồn.
- Driver C++ DJI RS3 Mini xuất film/pose_window từ BLE. Yêu cầu đủ pan, tilt, roll, các góc trong khoảng 0,15 độ so với mẫu mốc, khoảng cách mẫu đầy đủ không quá 300 ms, mẫu gần nhất không quá 400 ms. Tính lại cửa sổ tối thiểu 500 ms sau thu hồi. Đây là ngưỡng đề xuất cần hiệu chỉnh trên thiết bị. Góc ổn định không xác minh trạng thái mô-men động cơ.
- Các node tiêu thụ film/authority với hạn 300 ms. Robot có thêm timeout 250 ms cho lệnh thủ công. Gói START cũ qua UDP 8001 không cấp quyền chạy. Trong bản thử chỉ đường FOLLOW được mở cho tự hành khi có quyền. GameSir trực tiếp trên Pi chỉ giữ dừng khẩn, không điều khiển chuyển động. Windows hoặc Android UDP cũ không được lái khi dùng bản thử này.
- Các gói nhị phân cũ không có chữ ký hoặc Session ID. Đối chiếu endpoint và SEQ không thay thế xác thực mật mã. Chưa bảo vệ trước giả mạo trên LAN, tái sử dụng cùng endpoint hoặc lệnh chèn trực tiếp vào ROS. Chưa kiểm chứng toàn bộ đường điều khiển ngoài hai gói này.

## Kiểm tra

test_lease.cpp dùng dữ liệu giả và đồng hồ giả để kiểm tra thư viện thật, không bind socket hoặc phát lệnh. build-test.sh dùng một luồng build. lease.patch so sánh với mã gốc tải từ Pi. Chỉ áp dụng vào bản sao chưa sửa. Không chép đè vào workspace vận hành.

Trước khi kích hoạt cần đối chiếu tần số và đơn vị thực của motor_speeds, độ tươi của bộ giải mã gimbal, ảnh hưởng tới hiệu chuẩn IMU, GameSir và các chế độ cinematic. Cần kiểm thử tích hợp ROS tách biệt, hai tablet, mất liên lạc và dừng cơ khí trên bệ thử. Không bật Lease trên Android trong khi Pi vẫn chạy phiên bản cũ.
