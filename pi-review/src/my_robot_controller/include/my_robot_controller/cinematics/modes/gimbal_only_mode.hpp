#pragma once

#include "my_robot_controller/cinematics/cinematic_mode_base.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace my_robot_controller::cinematics {

struct GimbalOnlyConfig {
    double target_u_norm   = 0.50; // 0.50 = giữa khung; 0.33 hoặc 0.67 = Rule of Thirds
    double target_v_norm   = 0.45; // 0.45 = hơi cao trên tâm cho khung hình chân dung
    double deadband_u      = 0.05; // Vùng chết trục ngang (tỷ lệ khung hình)
    double deadband_v      = 0.06; // Vùng chết trục dọc
    double kp_pan          = 1.20; // Hệ số P xoay Pan
    double kp_tilt         = 1.10; // Hệ số P ngẩng/cúi Tilt
    double pan_sign        = 1.0;  // +1.0 hoặc -1.0 để khớp chiều gắn gimbal thực tế
    double tilt_sign       = -1.0; // Ảnh v tăng xuống dưới -> err_v > 0 cần cúi xuống (-1.0)
    double max_pan_vel     = 0.70; // Giới hạn lệnh Pan [-1..1]
    double max_tilt_vel    = 0.60; // Giới hạn lệnh Tilt [-1..1]
    double lpf_alpha       = 0.30; // Lọc thông thấp chống rung giật khung hình
};

class GimbalOnlyMode : public ICinematicMode {
public:
    explicit GimbalOnlyMode(const GimbalOnlyConfig& cfg = {}) : cfg_(cfg) {}

    void set_config(const GimbalOnlyConfig& cfg) { cfg_ = cfg; }

    const char* name() const override { return "GIMBAL_ONLY"; }
    CinematicModeId mode_id() const override { return CinematicModeId::GIMBAL_ONLY; }

    void reset() override {
        filt_err_u_ = 0.0;
        filt_err_v_ = 0.0;
    }

    void compute(
        const TargetState& target,
        const VehicleState& /*vehicle*/,
        const GimbalState& /*gimbal*/,
        double /*dt*/,
        CinematicCommand& out_cmd,
        bool& out_completed,
        std::string& out_detail) override
    {
        out_cmd = CinematicCommand{};
        out_cmd.enable_vehicle = false; // Tuyệt đối giữ xe đứng yên
        out_cmd.enable_gimbal  = true;
        out_completed = false;

        if (!target.found || target.frame_w <= 1.0 || target.frame_h <= 1.0 || target.u_px < 0.0) {
            out_detail = "GIMBAL_ONLY: waiting target";
            return;
        }

        const double u_norm = std::clamp(target.u_px / target.frame_w, 0.0, 1.0);
        const double v_norm = (target.v_px >= 0.0)
                              ? std::clamp(target.v_px / target.frame_h, 0.0, 1.0)
                              : cfg_.target_v_norm;

        const double raw_err_u = u_norm - cfg_.target_u_norm;
        const double raw_err_v = v_norm - cfg_.target_v_norm;

        filt_err_u_ += cfg_.lpf_alpha * (raw_err_u - filt_err_u_);
        filt_err_v_ += cfg_.lpf_alpha * (raw_err_v - filt_err_v_);

        double eff_u = 0.0;
        if (std::abs(filt_err_u_) > cfg_.deadband_u) {
            const double sign = (filt_err_u_ > 0.0) ? 1.0 : -1.0;
            eff_u = sign * (std::abs(filt_err_u_) - cfg_.deadband_u);
        }

        double eff_v = 0.0;
        if (std::abs(filt_err_v_) > cfg_.deadband_v) {
            const double sign = (filt_err_v_ > 0.0) ? 1.0 : -1.0;
            eff_v = sign * (std::abs(filt_err_v_) - cfg_.deadband_v);
        }

        out_cmd.gimbal_pan_vel  = std::clamp(cfg_.pan_sign  * cfg_.kp_pan  * eff_u, -cfg_.max_pan_vel,  cfg_.max_pan_vel);
        out_cmd.gimbal_tilt_vel = std::clamp(cfg_.tilt_sign * cfg_.kp_tilt * eff_v, -cfg_.max_tilt_vel, cfg_.max_tilt_vel);

        char buf[128];
        std::snprintf(buf, sizeof(buf),
                      "GIMBAL_ONLY: err_u=%.2f err_v=%.2f | pan=%.2f tilt=%.2f",
                      filt_err_u_, filt_err_v_, out_cmd.gimbal_pan_vel, out_cmd.gimbal_tilt_vel);
        out_detail = buf;
    }

private:
    GimbalOnlyConfig cfg_;
    double filt_err_u_ = 0.0;
    double filt_err_v_ = 0.0;
};

} // namespace my_robot_controller::cinematics
