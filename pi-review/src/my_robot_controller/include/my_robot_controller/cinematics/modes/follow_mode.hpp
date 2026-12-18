#pragma once

#include "my_robot_controller/cinematics/cinematic_mode_base.hpp"
#include "my_robot_controller/cinematics/modes/gimbal_only_mode.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace my_robot_controller::cinematics {

struct FollowModeConfig {
    double target_distance_m   = 1.00;
    double dist_deadband_m     = 0.08;
    double kp_dist             = 0.70;
    double kp_yaw              = -0.95; // Phần cứng: w > 0 quay phải, w < 0 quay trái
    double yaw_deadband_norm   = 0.08;
    double phi_deadband_rad    = 0.075;
    double max_v_linear        = 0.30;
    double max_w_yaw           = 0.65;
    double yellow_max_v        = 0.08;
    double yellow_max_w        = 0.35;
    double min_move_v          = 0.09;
    double min_move_w          = 0.22;
    bool   enable_gimbal_assist = false;
};

class FollowMode : public ICinematicMode {
public:
    explicit FollowMode(const FollowModeConfig& cfg = {}, const GimbalOnlyConfig& gimbal_cfg = {})
        : cfg_(cfg), gimbal_assist_(gimbal_cfg) {}

    void set_config(const FollowModeConfig& cfg, const GimbalOnlyConfig& gimbal_cfg) {
        cfg_ = cfg;
        gimbal_assist_.set_config(gimbal_cfg);
    }

    const char* name() const override { return "FOLLOW"; }
    CinematicModeId mode_id() const override { return CinematicModeId::FOLLOW; }

    void reset() override {
        filtered_phi_ = 0.0;
        gimbal_assist_.reset();
    }

    void compute(
        const TargetState& target,
        const VehicleState& vehicle,
        const GimbalState& gimbal,
        double dt,
        CinematicCommand& out_cmd,
        bool& out_completed,
        std::string& out_detail) override
    {
        out_cmd = CinematicCommand{};
        out_cmd.enable_vehicle = true;
        out_cmd.enable_gimbal  = cfg_.enable_gimbal_assist;
        out_completed = false;

        double w_target = 0.0;
        double align_err_norm = 0.0;

        if (target.has_phi) {
            filtered_phi_ += 0.25 * (target.phi_rad - filtered_phi_);
            const double phi_abs = std::abs(filtered_phi_);
            double phi_err = 0.0;
            if (phi_abs > cfg_.phi_deadband_rad) {
                const double sign = (filtered_phi_ > 0.0) ? 1.0 : -1.0;
                phi_err = sign * (phi_abs - cfg_.phi_deadband_rad);
            }
            w_target = std::clamp(cfg_.kp_yaw * phi_err, -cfg_.max_w_yaw, cfg_.max_w_yaw);
            align_err_norm = std::min(1.0, std::abs(phi_err) / 0.55);
        } else if (target.u_px >= 0.0 && target.frame_w > 1.0) {
            const double norm_err_x = (target.u_px - (target.frame_w * 0.5)) / (target.frame_w * 0.5);
            filtered_phi_ += 0.25 * ((-norm_err_x * 0.5) - filtered_phi_);
            const double err_abs = std::abs(norm_err_x);
            double x_err = 0.0;
            if (err_abs > cfg_.yaw_deadband_norm) {
                const double sign = (norm_err_x > 0.0) ? 1.0 : -1.0;
                x_err = sign * (err_abs - cfg_.yaw_deadband_norm);
            }
            w_target = std::clamp(-cfg_.kp_yaw * x_err, -cfg_.max_w_yaw, cfg_.max_w_yaw);
            align_err_norm = std::abs(x_err);
        }

        double vx_target = 0.0;
        const bool is_yellow_zone = (target.speed_scale < 0.90);

        if (target.distance_valid) {
            const double hold_upper = cfg_.target_distance_m + cfg_.dist_deadband_m;
            const double eff_err    = std::max(0.0, target.distance_m - hold_upper);
            vx_target = std::clamp(cfg_.kp_dist * eff_err, 0.0, cfg_.max_v_linear);

            const double align_scale = std::clamp(1.0 - 0.65 * align_err_norm, 0.30, 1.0);
            vx_target *= align_scale;

            if (is_yellow_zone) {
                vx_target = std::min(vx_target * target.speed_scale, cfg_.yellow_max_v);
                w_target  = std::clamp(w_target * 0.65, -cfg_.yellow_max_w, cfg_.yellow_max_w);
                if (vx_target > 0.01 && vx_target < 0.05) vx_target = 0.05;
            } else {
                if (vx_target > 0.01 && vx_target < cfg_.min_move_v) vx_target = cfg_.min_move_v;
            }
        } else if (is_yellow_zone) {
            w_target = std::clamp(w_target * 0.65, -cfg_.yellow_max_w, cfg_.yellow_max_w);
        }

        const bool robot_rolling = (vx_target > 0.05 || std::abs(vehicle.vx) > 0.05);
        if (!robot_rolling && std::abs(w_target) > 0.03 && std::abs(w_target) < cfg_.min_move_w) {
            w_target = (w_target > 0.0) ? cfg_.min_move_w : -cfg_.min_move_w;
        }

        out_cmd.vx = vx_target;
        out_cmd.vy = 0.0;
        out_cmd.wz = w_target;

        if (cfg_.enable_gimbal_assist) {
            CinematicCommand g_cmd;
            bool g_done = false;
            std::string g_detail;
            gimbal_assist_.compute(target, vehicle, gimbal, dt, g_cmd, g_done, g_detail);
            out_cmd.gimbal_pan_vel  = g_cmd.gimbal_pan_vel;
            out_cmd.gimbal_tilt_vel = g_cmd.gimbal_tilt_vel;
        }

        const char* mode_tag = !target.distance_valid
                               ? "FOLLOW_HOLD(NO_DIST)"
                               : (is_yellow_zone ? "FOLLOW_SLOW(YELLOW)" : "FOLLOW");
        char buf[128];
        std::snprintf(buf, sizeof(buf),
                      "%s: d=%.2fm | vx=%.2fm/s | w=%.2frad/s | phi=%.2frad",
                      mode_tag,
                      target.distance_m, out_cmd.vx, out_cmd.wz, target.phi_rad);
        out_detail = buf;
    }

private:
    FollowModeConfig cfg_;
    GimbalOnlyMode   gimbal_assist_;
    double filtered_phi_ = 0.0;
};

} // namespace my_robot_controller::cinematics
