#pragma once

#include <algorithm>
#include <cmath>
#include <stdexcept>
#include <string>

#include "rcl_interfaces/msg/parameter_descriptor.hpp"
#include "rclcpp/rclcpp.hpp"

namespace my_robot_controller {

struct MecanumGeometry {
    double wheel_radius_m = 0.0625;
    double wheelbase_m    = 0.440;
    double track_width_m  = 0.270;

    double half_sum_l() const {
        return (wheelbase_m + track_width_m) * 0.5;
    }
};

struct WheelSpeeds {
    float w1 = 0.0f; // M1: Trái sau  (RL)
    float w2 = 0.0f; // M2: Trái trước (FL)
    float w3 = 0.0f; // M3: Phải sau  (RR)
    float w4 = 0.0f; // M4: Phải trước (FR)
};

struct BodyTwist2D {
    double vx    = 0.0;
    double vy    = 0.0;
    double omega = 0.0;
};

inline double normalize_angle(double angle) {
    while (angle > M_PI)  angle -= 2.0 * M_PI;
    while (angle < -M_PI) angle += 2.0 * M_PI;
    return angle;
}

inline WheelSpeeds compute_inverse_kinematics(
    double vx, double vy, double omega, const MecanumGeometry& geom)
{
    const double R = geom.wheel_radius_m;
    const double L = geom.half_sum_l();
    WheelSpeeds ws;
    ws.w1 = static_cast<float>((vx + vy - omega * L) / R);
    ws.w2 = static_cast<float>((vx - vy - omega * L) / R);
    ws.w3 = static_cast<float>((vx - vy + omega * L) / R);
    ws.w4 = static_cast<float>((vx + vy + omega * L) / R);
    return ws;
}

inline BodyTwist2D compute_forward_kinematics(
    const WheelSpeeds& ws, const MecanumGeometry& geom)
{
    const double R = geom.wheel_radius_m;
    const double L = geom.half_sum_l();
    BodyTwist2D twist;
    twist.vx    = (R / 4.0) * (ws.w1 + ws.w2 + ws.w3 + ws.w4);
    twist.vy    = (R / 4.0) * (ws.w1 - ws.w2 - ws.w3 + ws.w4);
    twist.omega = (R / (4.0 * L)) * (-ws.w1 - ws.w2 + ws.w3 + ws.w4);
    return twist;
}

inline double declare_positive_parameter(
    rclcpp::Node& node, const std::string& name, double default_value, bool read_only = true)
{
    rcl_interfaces::msg::ParameterDescriptor descriptor;
    descriptor.read_only = read_only;
    const double value = node.declare_parameter<double>(name, default_value, descriptor);
    if (!std::isfinite(value) || value <= 0.0) {
        throw std::invalid_argument(name + " must be finite and positive");
    }
    return value;
}

inline double declare_non_negative_parameter(
    rclcpp::Node& node, const std::string& name, double default_value, bool read_only = true)
{
    rcl_interfaces::msg::ParameterDescriptor descriptor;
    descriptor.read_only = read_only;
    const double value = node.declare_parameter<double>(name, default_value, descriptor);
    if (!std::isfinite(value) || value < 0.0) {
        throw std::invalid_argument(name + " must be finite and non-negative");
    }
    return value;
}

} // namespace my_robot_controller
