# THIẾT KẾ `VideoSourceAdapter`, LIVE VIEW THẤP TRỄ (< 300 ms LAN) & CLEAN HDMI OUT

Tài liệu đáp ứng hạng mục **`T2-A03` (Dual Video P1)** và **`T2-A04` (Live View & Camera thật Clean HDMI Out)** trong đặc tả PoC.

---

## 1. Giao diện trừu tượng `VideoSourceAdapter` (Android & Windows)

Mục tiêu: Tách hoàn toàn tầng hiển thị (4 bố cục: `Main Full`, `Webcam Full`, `Split View`, `PiP`) khỏi giao thức truyền tải video để có thể chuyển từ **HTTP MJPEG** sang **RTSP/H.264** hoặc **WebRTC** mà không sửa UI.

### Hợp đồng giao diện thống nhất
```csharp
public interface IVideoSourceAdapter : IDisposable
{
    string SourceId { get; }          // "main_cam" | "webcam_cv" | "hdmi_capture"
    string TransportProtocol { get; } // "MJPEG" | "RTSP_H264" | "WEBRTC" | "UVC_HDMI"
    VideoSourceState State { get; }   // Disconnected | Connecting | Streaming | Reconnecting | Error
    VideoMetricsSnapshot GetMetrics();// Fps, BitrateKbps, FramesDropped, EstimatedBufferMs

    void Start(string endpointUri, VideoAdapterOptions options);
    void Stop();
    event Action<Bitmap> OnFrameReady;
    event Action<VideoSourceState, string> OnStateChanged;
}
```
- **Ánh xạ triển khai hiện có:**
  - Windows: `IndependentMjpegReceiver` trong `DualVideoAndDiagnosticsControl.cs` (MJPEG baseline, chạy luồng độc lập cho từng nguồn) + `LibVLCSharp` sẵn sàng trong `.csproj` cho backend `RtspH264Adapter` (`--network-caching=80`, `--live-caching=80`).
  - Android: `RemoteMjpegView.java` + `FilmCameraPages.java` (đã hỗ trợ 4 bố cục Dual Video độc lập, mở rộng dễ dàng với `ExoPlayer`/`MediaCodec` RTSP hoặc `WebRTC`).

---

## 2. Phương pháp đo độ trễ Capture-to-Display thực tế (Mục 5.6 PDF)

> **Quy tắc báo cáo trung thực:** Không dùng số mục tiêu `< 300 ms` thay cho số đo thực tế; mọi bảng báo cáo phải ghi rõ đồng hồ tham chiếu, độ phân giải, FPS, băng tần Wi-Fi và cấu hình bộ đệm.

### Cách đo không phụ thuộc lệch đồng hồ (Stopwatch Optical Test)
1. Mở đồng hồ bấm giờ mili-giây độ chính xác cao trên màn hình thứ nhất (hoặc điện thoại chuẩn).
2. Hướng camera phát (`Camera chính` / `Webcam CV` / `Sony A6400 Clean HDMI`) quay thẳng đồng hồ đó, đồng thời đặt màn hình hiển thị (Tablet Android hoặc PC WinForms) ngay cạnh đồng hồ.
3. Dùng máy ảnh thứ 3 chụp đồng thời cả đồng hồ gốc ($T_{\text{orig}}$) và đồng hồ hiển thị trên App ($T_{\text{disp}}$) lặp lại tối thiểu **10 lần** cho mỗi giao thức.
4. Tính độ trễ Glass-to-Glass:
   $$\Delta t = T_{\text{orig}} - T_{\text{disp}}$$
   Ghi nhận **Trung vị (p50)**, **p95**, **Max**, **FPS**, **Bitrate (kbps)** và **CPU/Nhiệt độ Pi**.

### Bảng so sánh chuẩn bị đo thực địa (3 giao thức)

| Tiêu chí | HTTP MJPEG (Baseline hiện có) | RTSP / H.264 (LibVLC / MediaCodec, 5 GHz) | WebRTC (VP8/H.264, LAN) |
|---|---|---|---|
| Độ phân giải / FPS thử nghiệm | 720p @ 25–30 FPS | 1080p @ 30 FPS | 720p/1080p @ 30 FPS |
| Băng thông LAN ước tính | Cao (8–18 Mbps) | Thấp (2–4 Mbps) | Thấp (1.5–3 Mbps) |
| Độ trễ Glass-to-Glass (p50 / p95) | *Chưa đo thực địa* | *Chưa đo thực địa* | *Chưa đo thực địa* |
| Tác động lên UDP 5001 (RTT/Loss) | *Đo bằng `wifi_band_load_test.py`* | *Đo bằng `wifi_band_load_test.py`* | *Đo bằng `wifi_band_load_test.py`* |
| Khuyến nghị PoC | Đã sẵn sàng dùng ngay cho PoC | Ưu tiên khi nâng lên 1080p / máy ảnh thật | Phù hợp khi cần đa client xem đồng thời |

---

## 3. Checklist chuẩn bị tích hợp máy ảnh thật (Clean HDMI Out → Wireless / Capture)

1. **Thiết lập trên máy ảnh (Sony/Canon/Fujifilm):**
   - Bật **Clean HDMI Out** (`HDMI Info. Display = OFF`).
   - Đặt độ phân giải xuất `1080p 30fps` (tránh `4K` hoặc `1080i` gây quá tải bộ thu capture).
   - Tắt `Auto Power Off` / `HDMI Control (CEC)` để tránh tự ngắt khi đang quay.
2. **Đường truyền tín hiệu tách biệt với UDP 5001:**
   - **Phương án A (Khuyến nghị):** Wireless HDMI 5 GHz (Hollyland/Accsoon) đưa về bộ thu gắn USB Capture Card (UVC) vào PC/Tablet → tránh chiếm băng thông Wi-Fi của Pi 4.
   - **Phương án B (Qua mạng IP 5 GHz):** HDMI-to-RTSP/H.264 Encoder phần cứng phát trên băng tần Wi-Fi 5 GHz riêng (tách khỏi kênh 2.4 GHz / BLE của Pi 4).
3. **Kiểm tra an toàn cơ khí & nguồn:**
   - Dây Micro/Mini HDMI phải là dây siêu mềm (ultra-thin flexible cable) được cố định không kéo lệch trục Pan/Tilt của DJI RS 3 Mini.
   - Cân bằng lại 3 trục gimbal sau khi gắn cáp HDMI và chạy kiểm tra lại góc telemetry `0x21`.
