#pragma once

#include "my_robot_controller/cinematics/cinematic_mode_base.hpp"
#include "my_robot_controller/mecanum_kinematics.hpp"

#include <algorithm>
#include <cmath>
#include <cstdio>

namespace my_robot_controller::cinematics {

struct Orbit360Config {
    double target_distance_m  = 1.50;
    double orbit_speed_m_s    = 0.20;
    double kp_yaw             = 1.80;
    double kp_dist            = 1.20;
    double kd_dist            = 0.15;
    double max_v_linear       = 0.30;
    double max_w_yaw          = 1.20;
    int    orbit_direction    = 1;     // +1: CW, -1: CCW
    bool   continuous_orbit   = false;
};

class Orbit360Mode : public ICinematicMode {
public:
    explicit Orbit360Mode(const Orbit360Config& cfg = {}) : cfg_(cfg) {}

    void set_config(const Orbit360Config& cfg) { cfg_ = cfg; }

    int toggle_direction() {
        cfg_.orbit_direction = -cfg_.orbit_direction;
        return cfg_.orbit_direction;
    }

    const char* name() const override { return "ORBIT_360"; }
    CinematicModeId mode_id() const override { return CinematicModeId::ORBIT_360; }

    void reset() override {
        phase_ = Phase::ACQUIRING;
        has_prev_yaw_ = false;
        accumulated_yaw_rad_ = 0.0;
        prev_dist_error_ = 0.0;
    }

    void compute(
        const TargetState& target,
        const VehicleState& vehicle,
        const GimbalState& /*gimbal*/,
        double dt,
        CinematicCommand& out_cmd,
        bool& out_completed,
        std::string& out_detail) override
    {
        out_cmd = CinematicCommand{};
        out_cmd.enable_vehicle = true;
        out_cmd.enable_gimbal  = false;
        out_completed = false;

        const bool has_cx = (target.u_px >= 0.0 && target.frame_w > 1.0);
        if (!target.distance_valid) {
            out_cmd.vx = 0.0;
            out_cmd.vy = 0.0;
            out_cmd.wz = 0.0;
            out_detail = "ORBIT_HOLD: waiting valid distance";
            return;
        }
        double norm_err_x = has_cx
                            ? ((target.u_px - (target.frame_w * 0.5)) / (target.frame_w * 0.5))
                            : 0.0;
        double dist_error = target.distance_m - cfg_.target_distance_m;

        if (phase_ == Phase::ACQUIRING) {
            if (std::abs(norm_err_x) < 0.03) norm_err_x = 0.0;
            if (std::abs(dist_error) < 0.05) dist_error = 0.0;

            out_cmd.vx = std::clamp(cfg_.kp_dist * dist_error, -cfg_.max_v_linear, cfg_.max_v_linear);
            out_cmd.vy = 0.0;
            out_cmd.wz = std::clamp(-cfg_.kp_yaw * norm_err_x, -cfg_.max_w_yaw, cfg_.max_w_yaw);

            if (std::abs(norm_err_x) < 0.12 && std::abs(dist_error) < 0.15) {
                phase_ = Phase::ORBITING;
                accumulated_yaw_rad_ = 0.0;
                has_prev_yaw_ = vehicle.odom_received;
                prev_yaw_ = vehicle.yaw_rad;
                prev_dist_error_ = 0.0;
            }

            char buf[128];
            std::snprintf(buf, sizeof(buf), "ORBIT_ACQUIRING: d=%.2fm err_x=%.2f",
                          target.distance_m, norm_err_x);
            out_detail = buf;
            return;
        }

        // Phase::ORBITING
        const double vy_cmd     = cfg_.orbit_direction * cfg_.orbit_speed_m_s;
        const double radius_eff = std::max(0.5, target.distance_m);
        const double w_ff       = -vy_cmd / radius_eff;

        if (std::abs(norm_err_x) < 0.03) norm_err_x = 0.0;
        const double w_fb  = has_cx ? (-cfg_.kp_yaw * norm_err_x) : 0.0;
        const double w_cmd = std::clamp(w_ff + w_fb, -cfg_.max_w_yaw, cfg_.max_w_yaw);

        if (std::abs(dist_error) < 0.05) dist_error = 0.0;
        const double safe_dt = std::max(1e-3, dt);
        const double dist_deriv = (dist_error - prev_dist_error_) / safe_dt;
        prev_dist_error_ = dist_error;
        const double vx_cmd = std::clamp(cfg_.kp_dist * dist_error + cfg_.kd_dist * dist_deriv,
                                         -cfg_.max_v_linear, cfg_.max_v_linear);

        out_cmd.vx = vx_cmd;
        out_cmd.vy = std::clamp(vy_cmd, -cfg_.max_v_linear, cfg_.max_v_linear);
        out_cmd.wz = w_cmd;

        if (vehicle.odom_received) {
            if (!has_prev_yaw_) {
                prev_yaw_ = vehicle.yaw_rad;
                has_prev_yaw_ = true;
            } else {
                const double dyaw = normalize_angle(vehicle.yaw_rad - prev_yaw_);
                accumulated_yaw_rad_ += std::abs(dyaw);
                prev_yaw_ = vehicle.yaw_rad;
            }
        } else {
            accumulated_yaw_rad_ += std::abs(w_cmd) * safe_dt;
        }

        constexpr double target_rot = 2.0 * M_PI;
        const double pct = std::min(100.0, (accumulated_yaw_rad_ / target_rot) * 100.0);

        char buf[128];
        std::snprintf(buf, sizeof(buf), "ORBIT_360: %.1f%% (%.2f/%.2f rad) | d=%.2fm",
                      pct, accumulated_yaw_rad_, target_rot, target.distance_m);
        out_detail = buf;

        if (!cfg_.continuous_orbit && accumulated_yaw_rad_ >= target_rot) {
            out_cmd = CinematicCommand{};
            out_completed = true;
            out_detail = "ORBIT_360: COMPLETED 360 deg";
        }
    }

private:
    enum class Phase { ACQUIRING, ORBITING };

    Orbit360Config cfg_;
    Phase  phase_ = Phase::ACQUIRING;
    bool   has_prev_yaw_ = false;
    double prev_yaw_ = 0.0;
    double accumulated_yaw_rad_ = 0.0;
    double prev_dist_error_ = 0.0;
};

} // namespace my_robot_controller::cinematics
