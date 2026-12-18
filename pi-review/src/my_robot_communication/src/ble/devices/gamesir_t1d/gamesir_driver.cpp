#include "my_robot_communication/ble/devices/gamesir_t1d/gamesir_driver.hpp"

#include <algorithm>
#include <cmath>

namespace my_robot_communication::ble::gamesir_t1d {

bool GameSirDriver::decodePacket(const uint8_t* data, size_t len, GameSirPacket& out_pkt) {
    if (!data || len < 12 || data[0] != 0xA1 || data[1] != 0xC5) return false;

    const uint16_t lx_raw = (static_cast<uint16_t>(data[2]) << 2) | (data[3] >> 6);
    const uint16_t ly_raw = ((static_cast<uint16_t>(data[3] & 0x3F)) << 4) | (data[4] >> 4);
    const uint16_t rx_raw = ((static_cast<uint16_t>(data[4] & 0x0F)) << 6) | (data[5] >> 2);
    const uint16_t ry_raw = ((static_cast<uint16_t>(data[5] & 0x03)) << 8) | data[6];

    const float norm_lx = (static_cast<float>(lx_raw) - 512.0f) / 512.0f;
    const float norm_ly = (512.0f - static_cast<float>(ly_raw)) / 512.0f;
    const float norm_rx = (512.0f - static_cast<float>(rx_raw)) / 512.0f;
    const float norm_ry = (512.0f - static_cast<float>(ry_raw)) / 512.0f;

    constexpr float deadzone = 0.18f;
    auto shapeStick = [](float v) -> float {
        const float av = std::abs(v);
        if (av <= deadzone) return 0.0f;
        const float t = std::clamp((av - deadzone) / (1.0f - deadzone), 0.0f, 1.0f);
        const float shaped = 0.22f + 0.78f * (t * t);
        return (v > 0.0f) ? shaped : -shaped;
    };

    float lx = 0.0f, ly = 0.0f, rx = 0.0f;
    if (std::abs(norm_rx) > deadzone) {
        rx = shapeStick(norm_rx);
    } else if (std::abs(norm_ly) > deadzone || std::abs(norm_lx) > deadzone) {
        if (std::abs(norm_ly) >= std::abs(norm_lx)) ly = shapeStick(norm_ly);
        else                                        lx = shapeStick(norm_lx);
    }

    out_pkt.lx = lx;
    out_pkt.ly = ly;
    out_pkt.rx = rx;
    out_pkt.ry = (std::abs(norm_ry) > 0.60f) ? (norm_ry > 0.0f ? 1.0f : -1.0f) : 0.0f;

    const uint8_t btn9  = data[9];
    const uint8_t btn10 = data[10];
    out_pkt.dpad = data[11];

    const uint8_t just_btn9  = btn9  & static_cast<uint8_t>(~prev_btn9_);
    const uint8_t just_btn10 = btn10 & static_cast<uint8_t>(~prev_btn10_);
    prev_btn9_  = btn9;
    prev_btn10_ = btn10;

    out_pkt.just_btn_a = (just_btn9 & 0x01) != 0;
    out_pkt.just_btn_b = (just_btn9 & 0x02) != 0;
    out_pkt.just_btn_x = (just_btn9 & 0x08) != 0;
    out_pkt.just_btn_y = (just_btn9 & 0x10) != 0;
    out_pkt.just_l1    = (just_btn10 & 0x04) != 0; // L1 -> START_RECORD
    out_pkt.just_r1    = (just_btn10 & 0x08) != 0; // R1 -> STOP_RECORD
    out_pkt.just_l2    = (just_btn10 & 0x10) != 0; // L2 -> TAKE_PHOTO
    out_pkt.just_r2    = (just_btn10 & 0x20) != 0; // R2 -> SWITCH_CAMERA
    out_pkt.just_turbo = (just_btn10 & (0x01 | 0x02)) != 0; // C1/C2 -> Turbo 7.5 <-> 15 rad/s
    return true;
}

RobotKinematicsOutput GameSirDriver::update(const GameSirPacket& pkt, bool& should_publish) {
    const bool was_driving = (target_vx_ != 0.0f || target_vy_ != 0.0f || target_w_ != 0.0f);

    if (pkt.just_turbo) {
        max_speed_ = (max_speed_ < 12.0f) ? 15.0f : 7.5f;
    }

    if (pkt.just_btn_x) {
        emergency_ = !emergency_;
        if (emergency_) {
            auto_follow_ = false;
            current_state_run_ = 0x01;
            stop_burst_ = 16;
        }
    }

    if (pkt.just_btn_a) {
        emergency_ = false;
        auto_follow_ = false;
        current_state_run_ = 0x05;
    }

    if (pkt.just_btn_y) {
        emergency_ = false;
        auto_follow_ = !auto_follow_;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        if (auto_follow_) {
            current_state_run_ = 0x0D;
            stop_burst_ = 0;
        } else {
            current_state_run_ = 0x01;
            stop_burst_ = 5;
        }
    }

    if (pkt.just_btn_b) {
        emergency_ = false;
        auto_follow_ = false;
        current_state_run_ = 0x01;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        stop_burst_ = 4;
    }

    target_vx_ = pkt.lx;
    target_vy_ = pkt.ly;
    target_w_  = pkt.rx;
    target_ry_ = pkt.ry;

    const bool is_driving = (target_vx_ != 0.0f || target_vy_ != 0.0f || target_w_ != 0.0f);
    if (is_driving && auto_follow_) auto_follow_ = false;
    if (was_driving && !is_driving) {
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        current_state_run_ = 0x01;
        stop_burst_ = 7;
    }

    return step(true, should_publish, false);
}

RobotKinematicsOutput GameSirDriver::step(bool gamepad_connected, bool& should_publish, bool apply_ry_speed) {
    RobotKinematicsOutput out;
    should_publish = false;

    if (!gamepad_connected) {
        const bool was_active = (target_vx_ != 0.0f || target_vy_ != 0.0f || target_w_ != 0.0f ||
                                 current_vx_ != 0.0f || current_vy_ != 0.0f || current_w_ != 0.0f ||
                                 current_state_run_ == 0x03);
        target_vx_ = target_vy_ = target_w_ = target_ry_ = 0.0f;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        if (was_active && stop_burst_ < 4) stop_burst_ = 4;
        current_state_run_ = 0x01;
        out.state_run = 0x01;
        out.emergency = emergency_;
        out.max_speed = max_speed_;
        if (stop_burst_ > 0) { --stop_burst_; should_publish = true; }
        return out;
    }

    if (apply_ry_speed) {
        if (target_ry_ > 0.5f)       max_speed_ = std::min(30.0f, max_speed_ + 0.15f);
        else if (target_ry_ < -0.5f) max_speed_ = std::max(2.0f,  max_speed_ - 0.15f);
    }

    out.emergency = emergency_;
    out.max_speed = max_speed_;

    if (emergency_) {
        current_state_run_ = 0x01;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        out.state_run = 0x01;
        if (stop_burst_ > 0) { --stop_burst_; should_publish = true; }
        return out;
    }

    const bool is_driving = (target_vx_ != 0.0f || target_vy_ != 0.0f || target_w_ != 0.0f);
    if (is_driving) {
        current_state_run_ = 0x03;
        auto ramp = [](float current, float target, float max_step) {
            if (target == 0.0f) return 0.0f;
            const float diff = target - current;
            if (std::abs(diff) <= max_step) return target;
            return current + (diff > 0.0f ? max_step : -max_step);
        };
        current_vx_ = ramp(current_vx_, target_vx_, SLEW_RATE_ACCEL);
        current_vy_ = ramp(current_vy_, target_vy_, SLEW_RATE_ACCEL);
        current_w_  = ramp(current_w_,  target_w_,  SLEW_RATE_ACCEL);

        const float raw_w1 = current_vy_ + current_vx_ + current_w_;
        const float raw_w2 = current_vy_ - current_vx_ + current_w_;
        const float raw_w3 = current_vy_ - current_vx_ - current_w_;
        const float raw_w4 = current_vy_ + current_vx_ - current_w_;
        const float max_val = std::max({1.0f, std::abs(raw_w1), std::abs(raw_w2), std::abs(raw_w3), std::abs(raw_w4)});

        out.w1 = (raw_w1 / max_val) * max_speed_;
        out.w2 = (raw_w2 / max_val) * max_speed_;
        out.w3 = (raw_w3 / max_val) * max_speed_;
        out.w4 = (raw_w4 / max_val) * max_speed_;
        out.vx = current_vy_ * (max_speed_ * 0.05f);
        out.vy = current_vx_ * (max_speed_ * 0.05f);
        out.w  = current_w_  * (max_speed_ * 0.20f);
        out.state_run = 0x03;
        should_publish = true;
        return out;
    }

    if (auto_follow_) {
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        current_state_run_ = 0x0D;
        out.state_run = 0x0D;
        should_publish = false;
        return out;
    }

    if (current_state_run_ == 0x04 || current_state_run_ == 0x05) {
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        out.state_run = current_state_run_;
        should_publish = true;
        return out;
    }

    current_vx_ = current_vy_ = current_w_ = 0.0f;
    current_state_run_ = 0x01;
    out.state_run = 0x01;
    if (stop_burst_ > 0) { --stop_burst_; should_publish = true; }
    return out;
}

void GameSirDriver::setAutoFollow(bool enabled) {
    auto_follow_ = enabled;
    if (enabled) {
        emergency_ = false;
        target_vx_ = target_vy_ = target_w_ = 0.0f;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        current_state_run_ = 0x0D;
        stop_burst_ = 0;
    } else {
        current_state_run_ = 0x01;
        stop_burst_ = 5;
    }
}

void GameSirDriver::setEmergency(bool emg) {
    emergency_ = emg;
    if (emergency_) {
        auto_follow_ = false;
        target_vx_ = target_vy_ = target_w_ = 0.0f;
        current_vx_ = current_vy_ = current_w_ = 0.0f;
        current_state_run_ = 0x01;
        stop_burst_ = 5;
    }
}

} // namespace my_robot_communication::ble::gamesir_t1d
