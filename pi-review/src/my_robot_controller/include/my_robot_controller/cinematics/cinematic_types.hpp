#pragma once

#include <cstdint>
#include <string>

namespace my_robot_controller::cinematics {

enum class CinematicModeId {
    IDLE = 0,
    GIMBAL_ONLY,
    FOLLOW,
    ORBIT_360,
};

enum class CinematicState {
    IDLE = 0,
    GIMBAL_ONLY,
    FOLLOW,
    ORBIT_360,
    TARGET_LOST,
    SAFETY_STOP,
};

inline const char* to_string(CinematicState st) {
    switch (st) {
        case CinematicState::IDLE:        return "IDLE";
        case CinematicState::GIMBAL_ONLY: return "GIMBAL_ONLY";
        case CinematicState::FOLLOW:      return "FOLLOW";
        case CinematicState::ORBIT_360:   return "ORBIT_360";
        case CinematicState::TARGET_LOST: return "TARGET_LOST";
        case CinematicState::SAFETY_STOP: return "SAFETY_STOP";
    }
    return "IDLE";
}

inline const char* to_string(CinematicModeId mode) {
    switch (mode) {
        case CinematicModeId::IDLE:        return "IDLE";
        case CinematicModeId::GIMBAL_ONLY: return "GIMBAL_ONLY";
        case CinematicModeId::FOLLOW:      return "FOLLOW";
        case CinematicModeId::ORBIT_360:   return "ORBIT_360";
    }
    return "IDLE";
}

struct TargetState {
    bool   found          = false;
    bool   fresh          = false;
    bool   distance_valid = false;
    double distance_m     = 0.0;
    double u_px        = -1.0;
    double v_px        = -1.0;
    double frame_w     = 640.0;
    double frame_h     = 480.0;
    bool   has_phi     = false;
    double phi_rad     = 0.0;
    double confidence  = 0.0;
    int    track_id    = -1;
    double speed_scale = 1.0;
    bool   hard_stop   = false;
    double box_w       = 0.0;
    double box_h       = 0.0;
};

struct VehicleState {
    bool   odom_received = false;
    double x             = 0.0;
    double y             = 0.0;
    double yaw_rad       = 0.0;
    double vx            = 0.0;
    double vy            = 0.0;
    double wz            = 0.0;
};

struct GimbalState {
    bool    telemetry_valid = false;
    bool    motor_awake     = true;
    uint8_t battery_pct     = 255;
    double  pan_deg         = 0.0;
    double  tilt_deg        = 0.0;
    double  roll_deg        = 0.0;
};

struct CinematicCommand {
    double vx              = 0.0; // m/s
    double vy              = 0.0; // m/s
    double wz              = 0.0; // rad/s
    double gimbal_pan_vel  = 0.0; // [-1.0 .. +1.0]
    double gimbal_tilt_vel = 0.0; // [-1.0 .. +1.0]
    bool   enable_vehicle  = false;
    bool   enable_gimbal   = false;
};

} // namespace my_robot_controller::cinematics
