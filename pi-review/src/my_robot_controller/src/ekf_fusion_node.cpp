#include "my_robot_controller/mecanum_kinematics.hpp"

#include <cmath>
#include <functional>
#include <memory>
#include <string>

#include <Eigen/Dense>
#include <nav_msgs/msg/odometry.hpp>
#include <rclcpp/rclcpp.hpp>
#include <sensor_msgs/msg/imu.hpp>
#include <std_msgs/msg/float32_multi_array.hpp>
#include <tf2/LinearMath/Matrix3x3.h>
#include <tf2/LinearMath/Quaternion.h>
#include <tf2_geometry_msgs/tf2_geometry_msgs.hpp>

using my_robot_controller::BodyTwist2D;
using my_robot_controller::MecanumGeometry;
using my_robot_controller::WheelSpeeds;
using my_robot_controller::compute_forward_kinematics;
using my_robot_controller::declare_positive_parameter;
using my_robot_controller::normalize_angle;

class EKFFusionNode : public rclcpp::Node {
public:
    EKFFusionNode() : Node("ekf_fusion_node") {
        // 1. Thông số hình học Mecanum dùng chung với robot_main_controller
        geom_.wheel_radius_m = declare_positive_parameter(*this, "wheel_radius_m", 0.0625);
        geom_.wheelbase_m    = declare_positive_parameter(*this, "wheelbase_m", 0.440);
        geom_.track_width_m  = declare_positive_parameter(*this, "track_width_m", 0.270);

        // 2. Tham số bộ lọc EKF & Frame ID
        const double initial_cov_p  = declare_positive_parameter(*this, "initial_cov_p", 0.1);
        const double process_noise_q = declare_positive_parameter(*this, "process_noise_q", 0.05);
        r_imu_      = declare_positive_parameter(*this, "imu_yaw_noise_r", 0.015);
        max_dt_sec_ = declare_positive_parameter(*this, "max_dt_sec", 0.5);
        odom_frame_id_ = this->declare_parameter<std::string>("odom_frame_id", "odom");
        base_frame_id_ = this->declare_parameter<std::string>("base_frame_id", "base_link");

        X_ = Eigen::Vector3d::Zero();
        P_ = Eigen::Matrix3d::Identity() * initial_cov_p;
        Q_ = Eigen::Matrix3d::Identity() * process_noise_q;

        // 3. Subscribers & Publisher
        sub_speeds_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "motor_speeds", 10, std::bind(&EKFFusionNode::speed_callback, this, std::placeholders::_1));

        sub_imu_ = this->create_subscription<sensor_msgs::msg::Imu>(
            "/imu/data", 10, std::bind(&EKFFusionNode::imu_callback, this, std::placeholders::_1));

        pub_odom_ = this->create_publisher<nav_msgs::msg::Odometry>("odom/filtered", 10);

        last_time_ = this->now();
        RCLCPP_INFO(this->get_logger(),
                    "Mecanum EKF Node ready (R=%.4fm, L=%.4fm, frames=%s->%s).",
                    geom_.wheel_radius_m, geom_.half_sum_l(),
                    odom_frame_id_.c_str(), base_frame_id_.c_str());
    }

private:
    void speed_callback(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() < 4) return;

        const auto now = this->now();
        double dt = (now - last_time_).seconds();
        last_time_ = now;
        if (!std::isfinite(dt) || dt <= 0.0) return;
        if (dt > max_dt_sec_) {
            RCLCPP_WARN_THROTTLE(this->get_logger(), *this->get_clock(), 2000,
                                 "EKF dt=%.3fs > max_dt_sec=%.3fs -> kẹp an toàn.", dt, max_dt_sec_);
            dt = max_dt_sec_;
        }

        WheelSpeeds ws{msg->data[0], msg->data[1], msg->data[2], msg->data[3]};
        if (!std::isfinite(ws.w1) || !std::isfinite(ws.w2) ||
            !std::isfinite(ws.w3) || !std::isfinite(ws.w4)) {
            return;
        }

        const BodyTwist2D twist = compute_forward_kinematics(ws, geom_);
        current_vx_    = twist.vx;
        current_vy_    = twist.vy;
        current_omega_ = twist.omega;

        const double theta     = X_(2);
        const double vx_global = twist.vx * std::cos(theta) - twist.vy * std::sin(theta);
        const double vy_global = twist.vx * std::sin(theta) + twist.vy * std::cos(theta);

        X_(0) += vx_global * dt;
        X_(1) += vy_global * dt;
        X_(2) = normalize_angle(X_(2) + twist.omega * dt);

        Eigen::Matrix3d F = Eigen::Matrix3d::Identity();
        F(0, 2) = (-twist.vx * std::sin(theta) - twist.vy * std::cos(theta)) * dt;
        F(1, 2) = ( twist.vx * std::cos(theta) - twist.vy * std::sin(theta)) * dt;

        P_ = F * P_ * F.transpose() + Q_;

        publish_odometry(now);
    }

    void imu_callback(const sensor_msgs::msg::Imu::SharedPtr msg) {
        tf2::Quaternion q(
            msg->orientation.x, msg->orientation.y,
            msg->orientation.z, msg->orientation.w);
        tf2::Matrix3x3 m(q);
        double roll = 0.0, pitch = 0.0, yaw_raw = 0.0;
        m.getRPY(roll, pitch, yaw_raw);
        if (!std::isfinite(yaw_raw)) return;

        if (!imu_initialized_) {
            imu_initialized_ = true;
            X_(2) = yaw_raw;
            RCLCPP_INFO(this->get_logger(), "EKF đã đồng bộ góc Yaw với IMU!");
        }

        const double y = normalize_angle(yaw_raw - X_(2));
        const Eigen::Vector3d H(0.0, 0.0, 1.0);
        const double S = H.dot(P_ * H) + r_imu_;
        if (S <= 1e-9) return;

        const Eigen::Vector3d K = (P_ * H) / S;
        X_ = X_ + K * y;
        X_(2) = normalize_angle(X_(2));
        P_ = (Eigen::Matrix3d::Identity() - K * H.transpose()) * P_;
    }

    void publish_odometry(const rclcpp::Time& stamp) {
        nav_msgs::msg::Odometry odom;
        odom.header.stamp    = stamp;
        odom.header.frame_id = odom_frame_id_;
        odom.child_frame_id  = base_frame_id_;

        odom.pose.pose.position.x = X_(0);
        odom.pose.pose.position.y = X_(1);

        tf2::Quaternion q;
        q.setRPY(0.0, 0.0, X_(2));
        odom.pose.pose.orientation = tf2::toMsg(q);

        odom.twist.twist.linear.x  = current_vx_;
        odom.twist.twist.linear.y  = current_vy_;
        odom.twist.twist.angular.z = current_omega_;

        pub_odom_->publish(odom);
    }

    MecanumGeometry geom_;
    double r_imu_ = 0.015;
    double max_dt_sec_ = 0.5;
    std::string odom_frame_id_ = "odom";
    std::string base_frame_id_ = "base_link";
    bool imu_initialized_ = false;

    Eigen::Vector3d X_;
    Eigen::Matrix3d P_, Q_;
    rclcpp::Time last_time_;

    double current_vx_ = 0.0, current_vy_ = 0.0, current_omega_ = 0.0;

    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_speeds_;
    rclcpp::Subscription<sensor_msgs::msg::Imu>::SharedPtr            sub_imu_;
    rclcpp::Publisher<nav_msgs::msg::Odometry>::SharedPtr             pub_odom_;
};

int main(int argc, char** argv) {
    rclcpp::init(argc, argv);
    rclcpp::spin(std::make_shared<EKFFusionNode>());
    rclcpp::shutdown();
    return 0;
}
