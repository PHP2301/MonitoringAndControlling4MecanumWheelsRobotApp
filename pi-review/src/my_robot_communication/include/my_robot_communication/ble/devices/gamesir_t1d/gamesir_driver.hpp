#pragma once

#include <cstddef>
#include <cstdint>

namespace my_robot_communication::ble::gamesir_t1d {

struct GameSirPacket {
    float   lx   = 0.0f;
    float   ly   = 0.0f;
    float   rx   = 0.0f; // Gạt cần phải X: xoay xe trái/phải
    float   ry   = 0.0f; // Gạt cần phải Y: tăng/giảm trần tốc độ xe
    uint8_t dpad = 0;    // 0: None, 1: Up, 3: Right, 5: Down, 7: Left

    bool just_btn_a = false;
    bool just_btn_b = false;
    bool just_btn_x = false;
    bool just_btn_y = false;
    bool just_l1    = false; // Bắt đầu quay video (START_RECORD)
    bool just_r1    = false; // Dừng quay video (STOP_RECORD)
    bool just_l2    = false; // Chụp ảnh (TAKE_PHOTO)
    bool just_r2    = false; // Đổi Camera (SWITCH_CAMERA)
    bool just_turbo = false; // Đổi trần tốc độ (7.5 <-> 15 rad/s)
};

struct RobotKinematicsOutput {
    float   w1        = 0.0f; // M1 Left Rear
    float   w2        = 0.0f; // M2 Left Front
    float   w3        = 0.0f; // M3 Right Rear
    float   w4        = 0.0f; // M4 Right Front
    float   vx        = 0.0f;
    float   vy        = 0.0f;
    float   w         = 0.0f;
    uint8_t state_run = 0x01; // 0x01: Stop, 0x03: Manual, 0x05: Home, 0x0D: Auto Follow
    bool    emergency = false;
    float   max_speed = 7.5f;
};

class GameSirDriver {
public:
    GameSirDriver() = default;

    bool decodePacket(const uint8_t* data, size_t len, GameSirPacket& out_pkt);
    RobotKinematicsOutput update(const GameSirPacket& pkt, bool& should_publish);
    RobotKinematicsOutput step(bool gamepad_connected, bool& should_publish, bool apply_ry_speed = true);

    void setEmergency(bool emg);
    bool isEmergency() const { return emergency_; }
    bool isAutoFollow() const { return auto_follow_; }
    void setAutoFollow(bool enabled);

private:
    uint8_t prev_btn9_  = 0;
    uint8_t prev_btn10_ = 0;

    bool    emergency_         = false;
    bool    auto_follow_       = false;
    float   max_speed_         = 7.5f;
    uint8_t current_state_run_ = 0x01;
    int     stop_burst_        = 0;

    float target_vx_ = 0.0f;
    float target_vy_ = 0.0f;
    float target_w_  = 0.0f;
    float target_ry_ = 0.0f;

    float current_vx_ = 0.0f;
    float current_vy_ = 0.0f;
    float current_w_  = 0.0f;

    static constexpr float SLEW_RATE_ACCEL = 0.50f;
};

} // namespace my_robot_communication::ble::gamesir_t1d
