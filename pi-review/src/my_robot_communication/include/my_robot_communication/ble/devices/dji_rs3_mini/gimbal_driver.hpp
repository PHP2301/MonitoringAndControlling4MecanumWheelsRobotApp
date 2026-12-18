#pragma once

#include "my_robot_communication/protocol/udp_protocol.hpp"

#include <atomic>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <mutex>
#include <thread>
#include <vector>

namespace my_robot_communication::ble::dji_rs3_mini {

using GimbalWriteFn = std::function<bool(const std::vector<uint8_t>&)>;
using IsConnectedFn = std::function<bool()>;

class GimbalDriver {
public:
    GimbalDriver(GimbalWriteFn write_fn, IsConnectedFn is_connected_fn);
    ~GimbalDriver();

    void start();
    void stop();

    // Nhận notify thô từ characteristic fff4 của DJI RS 3 Mini
    void onBleNotify(const uint8_t* data, size_t len);

    // Gọi khi phiên BLE DJI RS 3 Mini vừa kết nối thành công
    void onConnected();

    // Điều khiển Gimbal (use_timeout=true cho App/ROS: tự dừng sau 350ms nếu mất sóng)
    void moveSmooth(float pan, float tilt, float roll, float scale = 0.75f, bool use_timeout = true);
    void moveDirection(int pan_dir, int tilt_dir, float scale = 0.75f, bool use_timeout = false);
    void stopMove();
    void recenter();
    void setSleep(bool sleep);
    void toggleMotor();
    void refreshTelemetry();
    bool calibrateZero();
    void clearZero();

    void recordAck(uint8_t cmd, uint16_t seq);

    uint8_t getBatteryPercent() const;
    protocol::GimbalTelemetrySnapshot getTelemetrySnapshot() const;

private:
    void runTxLoop();

    GimbalWriteFn write_fn_;
    IsConnectedFn is_connected_fn_;

    std::atomic<bool> running_{false};
    std::thread tx_thread_;

    // Trạng thái lệnh xoay liên tục + watchdog 350ms
    mutable std::mutex cmd_mutex_;
    float pan_   = 0.0f;
    float tilt_  = 0.0f;
    float roll_  = 0.0f;
    float scale_ = 0.75f;
    bool  use_timeout_ = false;
    std::chrono::steady_clock::time_point last_move_tp_{};
    static constexpr int CMD_TIMEOUT_MS = 350;

    std::atomic<bool> need_stop_burst_{false};
    std::atomic<bool> need_recenter_{false};
    std::atomic<bool> need_refresh_{false};
    std::atomic<int>  pending_sleep_{0}; // 0: none, 1: sleep, 2: wake

    // Trạng thái telemetry & mốc 0 calibrate phần mềm
    mutable std::mutex tele_mutex_;
    bool     motor_awake_ = true;
    uint64_t full_at_=0, steady_since_=0;
    float still_pan_=0, still_tilt_=0, still_roll_=0;
    bool     pose_valid_  = false;
    uint8_t  battery_pct_ = 0xFF;
    float    raw_pan_deg_  = 0.0f;
    float    raw_tilt_deg_ = 0.0f;
    float    raw_roll_deg_ = 0.0f;
    bool     ref_zero_set_ = false;
    float    ref_pan_deg_  = 0.0f;
    float    ref_tilt_deg_ = 0.0f;
    float    ref_roll_deg_ = 0.0f;
    uint8_t  last_ack_cmd_ = 0;
    uint16_t last_ack_seq_ = 0;
    std::chrono::steady_clock::time_point last_pose_tp_{};
};

} // namespace my_robot_communication::ble::dji_rs3_mini
