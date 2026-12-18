#pragma once

#include "my_robot_controller/cinematics/cinematic_types.hpp"

#include <sensor_msgs/msg/laser_scan.hpp>

#include <algorithm>
#include <cmath>
#include <limits>
#include <string>

namespace my_robot_controller::cinematics {

struct SafetyFilterConfig {
    double safety_stop_distance_m   = 0.85; // <= 0.85m -> ngắt an toàn
    double safety_resume_distance_m = 0.96; // >= 0.96m -> mới chạy lại (hysteresis)
    double max_v_linear             = 0.30; // m/s
    double max_w_yaw                = 1.20; // rad/s
    double max_accel_v              = 0.55; // Tăng tốc êm (m/s^2)
    double max_decel_v              = 4.50; // Phanh nhanh (m/s^2)
    double max_accel_w              = 1.80; // rad/s^2
    double max_decel_w              = 4.50; // rad/s^2
    double gimbal_slew_rate         = 3.00; // units/s cho lệnh gimbal mượt
    double lidar_stop_distance_m    = 0.55; // Hook LiDAR 2D: vật cản phía trước <= 0.55m -> chặn tiến
    double lidar_slow_distance_m    = 1.00; // Hook LiDAR 2D: vật cản <= 1.00m -> giảm tốc tiến
};

struct SafetyResult {
    CinematicCommand cmd;
    CinematicState   effective_state = CinematicState::IDLE;
    std::string      reason;
};

class SafetyFilter {
public:
    explicit SafetyFilter(const SafetyFilterConfig& cfg = {}) : cfg_(cfg) {}

    void set_config(const SafetyFilterConfig& cfg) { cfg_ = cfg; }

    void reset() {
        curr_vx_ = curr_vy_ = curr_wz_ = 0.0;
        curr_pan_ = curr_tilt_ = 0.0;
        safety_latched_ = false;
    }

    // Hook sẵn cho Local Reactive Safety Filter dùng LiDAR 2D (/scan)
    void update_obstacle_scan(const sensor_msgs::msg::LaserScan& scan) {
        if (scan.ranges.empty() || scan.angle_increment <= 0.0f) return;
        double min_front = std::numeric_limits<double>::infinity();
        constexpr double half_fov = 0.52; // +/-30 độ phía trước
        for (size_t i = 0; i < scan.ranges.size(); ++i) {
            const double angle = scan.angle_min + static_cast<double>(i) * scan.angle_increment;
            if (std::abs(angle) > half_fov) continue;
            const float r = scan.ranges[i];
            if (std::isfinite(r) && r >= scan.range_min && r <= scan.range_max) {
                if (r < min_front) min_front = r;
            }
        }
        has_lidar_obstacle_ = std::isfinite(min_front);
        min_front_obstacle_m_ = has_lidar_obstacle_ ? min_front : 99.0;
    }

    void clear_obstacle_scan() {
        has_lidar_obstacle_ = false;
        min_front_obstacle_m_ = 99.0;
    }

    SafetyResult apply(
        CinematicModeId requested_mode,
        const TargetState& target,
        const CinematicCommand& raw_cmd,
        double dt)
    {
        SafetyResult res;
        const double safe_dt = std::max(1e-3, dt);

        if (requested_mode == CinematicModeId::IDLE) {
            reset();
            res.effective_state = CinematicState::IDLE;
            res.reason = "IDLE";
            return res;
        }

        // 1. Stale Target Watchdog -> hãm mềm về 0, chuyển TARGET_LOST
        if (!target.fresh || !target.found) {
            res.cmd.enable_vehicle = raw_cmd.enable_vehicle;
            res.cmd.enable_gimbal  = raw_cmd.enable_gimbal;
            curr_vx_   = slew_asymmetric(curr_vx_,   0.0, cfg_.max_accel_v * safe_dt, cfg_.max_decel_v * safe_dt);
            curr_vy_   = slew_asymmetric(curr_vy_,   0.0, cfg_.max_accel_v * safe_dt, cfg_.max_decel_v * safe_dt);
            curr_wz_   = slew_asymmetric(curr_wz_,   0.0, cfg_.max_accel_w * safe_dt, cfg_.max_decel_w * safe_dt);
            curr_pan_  = 0.0;
            curr_tilt_ = 0.0;
            res.cmd.vx = curr_vx_;
            res.cmd.vy = curr_vy_;
            res.cmd.wz = curr_wz_;
            res.effective_state = CinematicState::TARGET_LOST;
            res.reason = "TARGET_LOST: soft stop";
            return res;
        }

        // 2. Hard-stop RED zone từ bộ Perception (chỉ dừng xe nếu mode dùng xe)
        if (raw_cmd.enable_vehicle && target.hard_stop) {
            curr_vx_ = curr_vy_ = curr_wz_ = 0.0;
            curr_pan_ = curr_tilt_ = 0.0;
            res.cmd.enable_vehicle = true;
            res.cmd.enable_gimbal  = raw_cmd.enable_gimbal;
            res.effective_state = CinematicState::SAFETY_STOP;
            res.reason = "SAFETY_STOP: RED zone hard_stop";
            return res;
        }

        // 3. Ngưỡng khoảng cách gần có Hysteresis (chống giật) cho các mode có di chuyển xe
        if (!raw_cmd.enable_vehicle) {
            safety_latched_ = false;
        } else if (target.distance_valid && target.distance_m > 0.0) {
            if (!safety_latched_ && target.distance_m <= cfg_.safety_stop_distance_m) {
                safety_latched_ = true;
            } else if (safety_latched_ && target.distance_m >= cfg_.safety_resume_distance_m) {
                safety_latched_ = false;
            }

            if (safety_latched_) {
                curr_vx_ = curr_vy_ = curr_wz_ = 0.0;
                res.cmd.enable_vehicle = true;
                res.cmd.enable_gimbal  = raw_cmd.enable_gimbal;
                res.cmd.gimbal_pan_vel  = raw_cmd.enable_gimbal ? raw_cmd.gimbal_pan_vel  : 0.0;
                res.cmd.gimbal_tilt_vel = raw_cmd.enable_gimbal ? raw_cmd.gimbal_tilt_vel : 0.0;
                res.effective_state = CinematicState::SAFETY_STOP;
                res.reason = "SAFETY_STOP: close range hysteresis";
                return res;
            }
        } else if (safety_latched_) {
            // Đang chốt dừng gần mà mất khoảng cách (ví dụ chủ thể đứng quá sát bị cắt chân) -> giữ chốt an toàn
            curr_vx_ = curr_vy_ = curr_wz_ = 0.0;
            res.cmd.enable_vehicle = true;
            res.cmd.enable_gimbal  = raw_cmd.enable_gimbal;
            res.cmd.gimbal_pan_vel  = raw_cmd.enable_gimbal ? raw_cmd.gimbal_pan_vel  : 0.0;
            res.cmd.gimbal_tilt_vel = raw_cmd.enable_gimbal ? raw_cmd.gimbal_tilt_vel : 0.0;
            res.effective_state = CinematicState::SAFETY_STOP;
            res.reason = "SAFETY_STOP: close range latched (no distance)";
            return res;
        }

        // 4. Lọc vận tốc xe (kèm hook LiDAR 2D reactive safety) + Asymmetric Slew-Rate Limiter
        double des_vx = raw_cmd.enable_vehicle ? std::clamp(raw_cmd.vx, -cfg_.max_v_linear, cfg_.max_v_linear) : 0.0;
        double des_vy = raw_cmd.enable_vehicle ? std::clamp(raw_cmd.vy, -cfg_.max_v_linear, cfg_.max_v_linear) : 0.0;
        double des_wz = raw_cmd.enable_vehicle ? std::clamp(raw_cmd.wz, -cfg_.max_w_yaw,    cfg_.max_w_yaw)    : 0.0;

        if (raw_cmd.enable_vehicle && has_lidar_obstacle_ && des_vx > 0.0) {
            if (min_front_obstacle_m_ <= cfg_.lidar_stop_distance_m) {
                des_vx = 0.0;
            } else if (min_front_obstacle_m_ < cfg_.lidar_slow_distance_m) {
                const double scale = (min_front_obstacle_m_ - cfg_.lidar_stop_distance_m) /
                                     std::max(0.05, cfg_.lidar_slow_distance_m - cfg_.lidar_stop_distance_m);
                des_vx *= std::clamp(scale, 0.0, 1.0);
            }
        }

        // Nếu lệnh tiến bằng 0 trong vùng giữ khoảng cách -> phanh nhanh dứt khoát
        curr_vx_ = slew_asymmetric(curr_vx_, des_vx, cfg_.max_accel_v * safe_dt, cfg_.max_decel_v * safe_dt);
        curr_vy_ = slew_asymmetric(curr_vy_, des_vy, cfg_.max_accel_v * safe_dt, cfg_.max_decel_v * safe_dt);
        curr_wz_ = slew_asymmetric(curr_wz_, des_wz, cfg_.max_accel_w * safe_dt, cfg_.max_decel_w * safe_dt);

        if (des_vx == 0.0 && std::abs(curr_vx_) < 0.02) curr_vx_ = 0.0;
        if (des_vy == 0.0 && std::abs(curr_vy_) < 0.02) curr_vy_ = 0.0;
        if (des_wz == 0.0 && std::abs(curr_wz_) < 0.03) curr_wz_ = 0.0;

        // 5. Lọc mượt lệnh Gimbal
        const double des_pan  = raw_cmd.enable_gimbal ? std::clamp(raw_cmd.gimbal_pan_vel,  -1.0, 1.0) : 0.0;
        const double des_tilt = raw_cmd.enable_gimbal ? std::clamp(raw_cmd.gimbal_tilt_vel, -1.0, 1.0) : 0.0;
        const double g_step   = cfg_.gimbal_slew_rate * safe_dt;
        curr_pan_  = slew_toward(curr_pan_,  des_pan,  g_step);
        curr_tilt_ = slew_toward(curr_tilt_, des_tilt, g_step);

        res.cmd.enable_vehicle  = raw_cmd.enable_vehicle;
        res.cmd.enable_gimbal   = raw_cmd.enable_gimbal;
        res.cmd.vx              = curr_vx_;
        res.cmd.vy              = curr_vy_;
        res.cmd.wz              = curr_wz_;
        res.cmd.gimbal_pan_vel  = curr_pan_;
        res.cmd.gimbal_tilt_vel = curr_tilt_;

        switch (requested_mode) {
            case CinematicModeId::GIMBAL_ONLY: res.effective_state = CinematicState::GIMBAL_ONLY; break;
            case CinematicModeId::FOLLOW:      res.effective_state = CinematicState::FOLLOW;      break;
            case CinematicModeId::ORBIT_360:   res.effective_state = CinematicState::ORBIT_360;   break;
            default:                           res.effective_state = CinematicState::IDLE;        break;
        }
        return res;
    }

private:
    static double slew_toward(double current, double target, double max_step) {
        const double diff = target - current;
        if (std::abs(diff) <= max_step) return target;
        return current + ((diff > 0.0) ? max_step : -max_step);
    }

    static double slew_asymmetric(double current, double target, double accel_step, double decel_step) {
        const bool accelerating = (std::abs(target) > std::abs(current)) && ((target * current) >= 0.0);
        return slew_toward(current, target, accelerating ? accel_step : decel_step);
    }

    SafetyFilterConfig cfg_;
    double curr_vx_   = 0.0;
    double curr_vy_   = 0.0;
    double curr_wz_   = 0.0;
    double curr_pan_  = 0.0;
    double curr_tilt_ = 0.0;
    bool   safety_latched_       = false;
    bool   has_lidar_obstacle_   = false;
    double min_front_obstacle_m_ = 99.0;
};

} // namespace my_robot_controller::cinematics
