#include "my_robot_controller/mecanum_kinematics.hpp"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <functional>
#include <memory>
#include <string>
#include <vector>

#include "geometry_msgs/msg/twist.hpp"
#include "nav_msgs/msg/odometry.hpp"
#include "rclcpp/rclcpp.hpp"
#include "std_msgs/msg/float32_multi_array.hpp"
#include "std_msgs/msg/int8.hpp"
#include <tf2/LinearMath/Matrix3x3.h>
#include <tf2/LinearMath/Quaternion.h>

using namespace std::chrono_literals;
using my_robot_controller::BodyTwist2D;
using my_robot_controller::MecanumGeometry;
using my_robot_controller::WheelSpeeds;
using my_robot_controller::compute_forward_kinematics;
using my_robot_controller::compute_inverse_kinematics;
using my_robot_controller::declare_positive_parameter;
using my_robot_controller::normalize_angle;

struct Waypoint {
    double x;
    double y;
};

class RobotMainController : public rclcpp::Node {
public:
    RobotMainController() : Node("robot_main_controller") {
        film_sub_=create_subscription<std_msgs::msg::Int8>("film/authority",1,
            [this](std_msgs::msg::Int8::SharedPtr msg) {
                const int before=authority();
                film_seen_=FilmClock::now();
                film_auth_=msg->data;
                (void)before;
                if (!film_auth_) current_state_run_=1;
            });

        // 1. Thông số hình học Mecanum dùng chung với EKF
        geom_.wheel_radius_m = declare_positive_parameter(*this, "wheel_radius_m", 0.0625);
        geom_.wheelbase_m    = declare_positive_parameter(*this, "wheelbase_m", 0.440);
        geom_.track_width_m  = declare_positive_parameter(*this, "track_width_m", 0.270);

        // 2. Tham số điều khiển, giới hạn an toàn & timeout
        control_rate_hz_     = declare_positive_parameter(*this, "control_rate_hz", 50.0);
        wheel_speed_limit_   = declare_positive_parameter(*this, "max_wheel_rad_s", 4.8);
        v_max_               = declare_positive_parameter(*this, "max_linear_m_s", 0.30);
        w_max_               = declare_positive_parameter(*this, "max_yaw_rad_s", 1.5);
        k_p_linear_          = declare_positive_parameter(*this, "k_p_linear", 1.0);
        k_p_angular_         = declare_positive_parameter(*this, "k_p_angular", 1.3);
        dist_threshold_      = declare_positive_parameter(*this, "dist_threshold_m", 0.02);
        angle_threshold_     = declare_positive_parameter(*this, "angle_threshold_rad", 0.05);
        manual_timeout_sec_  = declare_positive_parameter(*this, "manual_timeout_sec", 0.25);
        auto_timeout_sec_    = declare_positive_parameter(*this, "auto_timeout_sec", 0.35);

        // 3. Tham số quỹ đạo mẫu Pure Pursuit (Mode 0x04)
        circle_center_x_     = this->declare_parameter<double>("circle_center_x", 1.0);
        circle_center_y_     = this->declare_parameter<double>("circle_center_y", -1.0);
        circle_radius_m_     = declare_positive_parameter(*this, "circle_radius_m", 1.0);
        lookahead_distance_  = declare_positive_parameter(*this, "lookahead_distance_m", 0.15);

        path_.clear();
        constexpr int num_points = 360;
        path_.reserve(num_points);
        for (int i = 0; i < num_points; ++i) {
            const double angle = i * (2.0 * M_PI / num_points);
            path_.push_back({
                circle_center_x_ + circle_radius_m_ * std::cos(angle),
                circle_center_y_ + circle_radius_m_ * std::sin(angle)
            });
        }

        // 4. Publishers
        pub_cmd_to_uart_ = this->create_publisher<std_msgs::msg::Float32MultiArray>("cmd_vel", 10);
        pub_telemetry_   = this->create_publisher<std_msgs::msg::Float32MultiArray>("telemetry_data", 10);

        // 5. Subscribers
        sub_mode_ = this->create_subscription<std_msgs::msg::Int8>(
            "robot_mode", 10, [this](const std_msgs::msg::Int8::SharedPtr msg) {
                current_state_run_ = static_cast<uint8_t>(msg->data);
                last_mode_time_    = this->now();
                if (current_state_run_ == 0x01) {
                    auto_vx_ = 0.0;
                    auto_vy_ = 0.0;
                    auto_w_  = 0.0;
                }
            });

        sub_manual_cmd_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "cmd_vel_manual", 10, std::bind(&RobotMainController::manual_cb, this, std::placeholders::_1));

        // Kênh riêng cho bộ điều khiển tự hành Cinematic (không ghi đè lên cmd_vel_manual)
        sub_auto_cmd_ = this->create_subscription<geometry_msgs::msg::Twist>(
            "/cmd_vel_auto", 10, std::bind(&RobotMainController::auto_cmd_cb, this, std::placeholders::_1));

        sub_odom_filtered_ = this->create_subscription<nav_msgs::msg::Odometry>(
            "odom/filtered", 10, std::bind(&RobotMainController::odom_callback, this, std::placeholders::_1));

        sub_motor_speeds_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "motor_speeds", 10, [this](const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
                if (msg->data.size() < 4) return;
                current_w1_ = msg->data[0];
                current_w2_ = msg->data[1];
                current_w3_ = msg->data[2];
                current_w4_ = msg->data[3];
            });

        sub_imu_status_ = this->create_subscription<std_msgs::msg::Int8>(
            "imu/status", 10, [this](const std_msgs::msg::Int8::SharedPtr msg) {
                imu_calib_status_ = msg->data;
            });

        // 6. Control loop timer
        dt_sec_ = 1.0 / control_rate_hz_;
        const auto period = std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::duration<double>(dt_sec_));
        timer_ = this->create_wall_timer(period, std::bind(&RobotMainController::control_loop, this));

        const auto init_now = this->now();
        last_manual_time_ = init_now - rclcpp::Duration::from_seconds(10.0);
        last_mode_time_   = init_now - rclcpp::Duration::from_seconds(10.0);
        last_auto_time_   = init_now - rclcpp::Duration::from_seconds(10.0);

        RCLCPP_INFO(this->get_logger(),
                    "--- Mecanum Main Controller Started (%.1fHz, R=%.4fm, L=%.4fm, w_lim=%.2f rad/s) ---",
                    control_rate_hz_, geom_.wheel_radius_m, geom_.half_sum_l(), wheel_speed_limit_);
    }

private:
    using FilmClock=std::chrono::steady_clock;
    FilmClock::time_point film_seen_{};
    int film_auth_=0;
    int authority() const {
        return FilmClock::now()-film_seen_<std::chrono::milliseconds(300)?film_auth_:0;
    }
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr film_sub_;

    void manual_cb(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() >= 10) {
            set_x_     = msg->data[0];
            set_y_     = msg->data[1];
            set_theta_ = msg->data[2];
            set_vx_    = msg->data[3];
            set_vy_    = msg->data[4];
            set_w_     = msg->data[5];
            set_w1_    = msg->data[6];
            set_w2_    = msg->data[7];
            set_w3_    = msg->data[8];
            set_w4_    = msg->data[9];
            last_manual_time_ = this->now();
        }
    }

    void auto_cmd_cb(const geometry_msgs::msg::Twist::SharedPtr msg) {
        if (!std::isfinite(msg->linear.x) || !std::isfinite(msg->linear.y) ||
            !std::isfinite(msg->angular.z)) {
            auto_vx_ = 0.0;
            auto_vy_ = 0.0;
            auto_w_  = 0.0;
            return;
        }
        auto_vx_ = msg->linear.x;
        auto_vy_ = msg->linear.y;
        auto_w_  = msg->angular.z;
        last_auto_time_ = this->now();
    }

    void odom_callback(const nav_msgs::msg::Odometry::SharedPtr msg) {
        current_x_ = msg->pose.pose.position.x;
        current_y_ = msg->pose.pose.position.y;

        tf2::Quaternion q(
            msg->pose.pose.orientation.x, msg->pose.pose.orientation.y,
            msg->pose.pose.orientation.z, msg->pose.pose.orientation.w);
        tf2::Matrix3x3 m(q);
        double r = 0.0, p = 0.0, yaw = 0.0;
        m.getRPY(r, p, yaw);
        current_yaw_ = yaw;

        current_vx_ = msg->twist.twist.linear.x;
        current_vy_ = msg->twist.twist.linear.y;
        current_w_  = msg->twist.twist.angular.z;
    }

    WheelSpeeds compute_pure_pursuit() {
        if (path_.empty()) return {};

        double min_dist = 1e9;
        size_t closest_idx = 0;
        for (size_t i = 0; i < path_.size(); ++i) {
            const double dx = current_x_ - path_[i].x;
            const double dy = current_y_ - path_[i].y;
            const double d  = std::sqrt(dx * dx + dy * dy);
            if (d < min_dist) {
                min_dist = d;
                closest_idx = i;
            }
        }

        size_t target_idx = closest_idx;
        for (size_t i = closest_idx; i < closest_idx + path_.size(); ++i) {
            const size_t idx = i % path_.size();
            const double dx  = path_[idx].x - current_x_;
            const double dy  = path_[idx].y - current_y_;
            if (std::sqrt(dx * dx + dy * dy) >= lookahead_distance_) {
                target_idx = idx;
                break;
            }
        }

        target_goal_x_ = path_[target_idx].x;
        target_goal_y_ = path_[target_idx].y;

        const double ex_global = target_goal_x_ - current_x_;
        const double ey_global = target_goal_y_ - current_y_;

        const double ex_local =  ex_global * std::cos(current_yaw_) + ey_global * std::sin(current_yaw_);
        const double ey_local = -ex_global * std::sin(current_yaw_) + ey_global * std::cos(current_yaw_);

        double vx_local_d = k_p_linear_ * ex_local;
        double vy_local_d = k_p_linear_ * ey_local;

        const double v_mag = std::sqrt(vx_local_d * vx_local_d + vy_local_d * vy_local_d);
        if (v_mag > v_max_) {
            vx_local_d = (vx_local_d / v_mag) * v_max_;
            vy_local_d = (vy_local_d / v_mag) * v_max_;
        }

        const double desired_heading = std::atan2(circle_center_y_ - current_y_, circle_center_x_ - current_x_);
        target_goal_theta_ = desired_heading;

        const double e_theta = normalize_angle(desired_heading - current_yaw_);
        const double w_d     = std::clamp(k_p_angular_ * e_theta, -w_max_, w_max_);

        return compute_inverse_kinematics(vx_local_d, vy_local_d, w_d, geom_);
    }

    WheelSpeeds compute_point_to_point(double goal_x, double goal_y, double goal_theta) {
        target_goal_x_     = goal_x;
        target_goal_y_     = goal_y;
        target_goal_theta_ = goal_theta;

        const double ex_global = goal_x - current_x_;
        const double ey_global = goal_y - current_y_;
        const double distance  = std::sqrt(ex_global * ex_global + ey_global * ey_global);
        const double e_theta   = normalize_angle(goal_theta - current_yaw_);

        double vx_local_d = 0.0, vy_local_d = 0.0, w_d = 0.0;
        if (distance > dist_threshold_ || std::abs(e_theta) > angle_threshold_) {
            const double ex_local =  ex_global * std::cos(current_yaw_) + ey_global * std::sin(current_yaw_);
            const double ey_local = -ex_global * std::sin(current_yaw_) + ey_global * std::cos(current_yaw_);

            vx_local_d = k_p_linear_ * ex_local;
            vy_local_d = k_p_linear_ * ey_local;

            const double v_mag   = std::sqrt(vx_local_d * vx_local_d + vy_local_d * vy_local_d);
            const double limit_v = (set_vx_ > 0.0f) ? std::min(static_cast<double>(set_vx_), v_max_) : v_max_;
            if (v_mag > limit_v) {
                vx_local_d = (vx_local_d / v_mag) * limit_v;
                vy_local_d = (vy_local_d / v_mag) * limit_v;
            }

            w_d = k_p_angular_ * e_theta;
            if (std::abs(e_theta) > angle_threshold_ && std::abs(w_d) < 0.3) {
                w_d = (w_d > 0.0) ? 0.3 : -0.3;
            }
            w_d = std::clamp(w_d, -w_max_, w_max_);
        }

        return compute_inverse_kinematics(vx_local_d, vy_local_d, w_d, geom_);
    }

    void control_loop() {
        WheelSpeeds ws{};
        float target_id = 1.0f;
        const auto now  = this->now();

        const bool manual_fresh = ((now - last_manual_time_).seconds() <= manual_timeout_sec_);
        const bool mode_fresh   = ((now - last_mode_time_).seconds()   <= manual_timeout_sec_);
        const bool auto_fresh   = ((now - last_auto_time_).seconds()   <= auto_timeout_sec_);

        // Hết hạn tín hiệu manual/mode -> đưa state về STOP an toàn (0x01)
        if (!manual_fresh && !mode_fresh && current_state_run_ != 0x0D) {
            current_state_run_ = 0x01;
        }

        if (imu_calib_status_ == 0) {
            target_id = 1.0f;
        } else if (imu_calib_status_ == 1) {
            // Calib la bàn: Quay tròn tại chỗ
            target_id = 2.0f;
            if (!is_calib_started_) {
                is_calib_started_ = true;
                calib_accumulated_yaw_ = 0.0;
            }
            calib_accumulated_yaw_ += current_w_ * dt_sec_;
            const double error = (4.0 * M_PI) - calib_accumulated_yaw_;
            double w_cmd = std::clamp(error * 1.5, -1.0, 1.0);
            if (std::abs(error) < 0.02) {
                w_cmd = 0.0;
            } else {
                if (w_cmd > 0.0 && w_cmd < 0.3)  w_cmd =  0.3;
                if (w_cmd < 0.0 && w_cmd > -0.3) w_cmd = -0.3;
            }
            ws = compute_inverse_kinematics(0.0, 0.0, w_cmd, geom_);
        } else if (imu_calib_status_ == 3) {
            if (!is_calib_done_latch_) {
                is_calib_done_latch_ = true;
                calib_finish_time_ = now;
            }

            if ((now - calib_finish_time_).seconds() < 2.0) {
                target_id = 1.0f;
            } else {
                // =================================================================
                // COMMAND ARBITRATION (ƯU TIÊN AN TOÀN TUYỆT ĐỐI):
                //   1. Chốt cứng E-Stop / Stop (0x01) -> LUÔN DỪNG & CHẶN auto_fresh
                //      cho tới khi nhận trạng thái cho phép chạy mới (0x0D hoặc Manual)
                //   2. Lệnh Manual (0x02/0x03) hoặc Auto-Waypoint (0x04/0x05/0x06)
                //   3. Lệnh Auto Cinematic (/cmd_vel_auto) chỉ khi current_state_run_ == 0x0D
                //      và còn tươi (< auto_timeout_sec_)
                //   4. Mặc định: STOP an toàn (ID = 1)
                // =================================================================
                const bool stop_latched  = (current_state_run_ == 0x01);
                const bool auto_allowed  = (current_state_run_ == 0x0D);
                const bool manual_active = (manual_fresh &&
                    (current_state_run_ == 0x02 || current_state_run_ == 0x03 ||
                     current_state_run_ == 0x04 || current_state_run_ == 0x05 ||
                     current_state_run_ == 0x06));

                if (stop_latched) {
                    ws = {};
                    target_goal_x_ = current_x_;
                    target_goal_y_ = current_y_;
                    target_goal_theta_ = current_yaw_;
                    target_id = 1.0f;
                } else if (manual_active) {
                    target_id = 2.0f;
                    switch (current_state_run_) {
                        case 0x02:
                        case 0x03:
                            ws.w1 = set_w1_; ws.w2 = set_w2_;
                            ws.w3 = set_w3_; ws.w4 = set_w4_;
                            target_goal_x_ = current_x_;
                            target_goal_y_ = current_y_;
                            target_goal_theta_ = current_yaw_;
                            break;
                        case 0x04:
                            ws = compute_pure_pursuit();
                            break;
                        case 0x05:
                            ws = compute_point_to_point(0.0, 0.0, 0.0);
                            if (ws.w1 == 0.0f && ws.w2 == 0.0f && ws.w3 == 0.0f && ws.w4 == 0.0f) {
                                target_id = 1.0f;
                            }
                            break;
                        case 0x06:
                            ws = compute_point_to_point(set_x_, set_y_, set_theta_);
                            if (ws.w1 == 0.0f && ws.w2 == 0.0f && ws.w3 == 0.0f && ws.w4 == 0.0f) {
                                target_id = 1.0f;
                            }
                            break;
                        default:
                            target_id = 1.0f;
                            break;
                    }
                } else if (auto_fresh && auto_allowed) {
                    double vx = auto_vx_;
                    double vy = auto_vy_;
                    const double v_mag = std::sqrt(vx * vx + vy * vy);
                    if (v_mag > v_max_) {
                        vx = (vx / v_mag) * v_max_;
                        vy = (vy / v_mag) * v_max_;
                    }
                    const double wz = std::clamp(auto_w_, -w_max_, w_max_);

                    if (std::abs(vx) < 1e-4 && std::abs(vy) < 1e-4 && std::abs(wz) < 1e-4) {
                        ws = {};
                        target_id = 1.0f;
                    } else {
                        ws = compute_inverse_kinematics(vx, vy, wz, geom_);
                        target_id = 2.0f;
                    }
                    target_goal_x_ = current_x_;
                    target_goal_y_ = current_y_;
                    target_goal_theta_ = current_yaw_;
                } else {
                    ws = {};
                    target_id = 1.0f;
                }
            }
        }

        // Giới hạn an toàn tốc độ 4 bánh chung cho mọi nguồn lệnh
        // authority(): 0=none, 1=App Manual Lease, 2=App Auto Cinematic, 3=GameSir Manual Override
        const int auth = authority();
        const bool manual_ok = (auth == 1 || auth == 3);
        if (!auth || (current_state_run_ == 0x0D && auth != 2) ||
            (current_state_run_ != 0x0D && !manual_ok) || current_state_run_ == 1) {
            ws = {};
            target_id = 1.f;
            current_state_run_ = 1;
        }
        if (!std::isfinite(ws.w1) || !std::isfinite(ws.w2) ||
            !std::isfinite(ws.w3) || !std::isfinite(ws.w4)) {
            ws = {};
            target_id = 1.0f;
        }
        const double peak = std::max({
            std::abs(static_cast<double>(ws.w1)), std::abs(static_cast<double>(ws.w2)),
            std::abs(static_cast<double>(ws.w3)), std::abs(static_cast<double>(ws.w4))
        });
        if (peak > wheel_speed_limit_) {
            const double scale = wheel_speed_limit_ / peak;
            ws.w1 = static_cast<float>(ws.w1 * scale);
            ws.w2 = static_cast<float>(ws.w2 * scale);
            ws.w3 = static_cast<float>(ws.w3 * scale);
            ws.w4 = static_cast<float>(ws.w4 * scale);
        }

        const BodyTwist2D final_twist = compute_forward_kinematics(ws, geom_);

        auto cmd_msg = std_msgs::msg::Float32MultiArray();
        cmd_msg.data = {target_id, ws.w1, ws.w2, ws.w3, ws.w4};
        pub_cmd_to_uart_->publish(cmd_msg);

        auto graph_msg = std_msgs::msg::Float32MultiArray();
        graph_msg.data = {
            static_cast<float>(target_goal_x_),     static_cast<float>(current_x_),
            static_cast<float>(target_goal_y_),     static_cast<float>(current_y_),
            static_cast<float>(target_goal_theta_), static_cast<float>(current_yaw_),
            static_cast<float>(final_twist.vx),     static_cast<float>(current_vx_),
            static_cast<float>(final_twist.vy),     static_cast<float>(current_vy_),
            static_cast<float>(final_twist.omega),  static_cast<float>(current_w_),
            ws.w1,                                  static_cast<float>(current_w1_),
            ws.w2,                                  static_cast<float>(current_w2_),
            ws.w3,                                  static_cast<float>(current_w3_),
            ws.w4,                                  static_cast<float>(current_w4_)
        };
        pub_telemetry_->publish(graph_msg);
    }

    MecanumGeometry geom_;
    double control_rate_hz_    = 50.0;
    double dt_sec_             = 0.02;
    double wheel_speed_limit_  = 4.8;
    double v_max_              = 0.30;
    double w_max_              = 1.5;
    double k_p_linear_         = 1.0;
    double k_p_angular_        = 1.3;
    double dist_threshold_     = 0.02;
    double angle_threshold_    = 0.05;
    double manual_timeout_sec_ = 0.25;
    double auto_timeout_sec_   = 0.35;

    double circle_center_x_    = 1.0;
    double circle_center_y_    = -1.0;
    double circle_radius_m_    = 1.0;
    double lookahead_distance_ = 0.15;

    double current_x_ = 0.0, current_y_ = 0.0, current_yaw_ = 0.0;
    double current_vx_ = 0.0, current_vy_ = 0.0, current_w_ = 0.0;
    double current_w1_ = 0.0, current_w2_ = 0.0, current_w3_ = 0.0, current_w4_ = 0.0;
    double target_goal_x_ = 0.0, target_goal_y_ = 0.0, target_goal_theta_ = 0.0;

    int  imu_calib_status_    = 0;
    bool is_calib_done_latch_ = false;
    bool is_calib_started_    = false;
    double calib_accumulated_yaw_ = 0.0;

    uint8_t current_state_run_ = 0x01;
    float set_x_ = 0.0f, set_y_ = 0.0f, set_theta_ = 0.0f;
    float set_vx_ = 0.0f, set_vy_ = 0.0f, set_w_ = 0.0f;
    float set_w1_ = 0.0f, set_w2_ = 0.0f, set_w3_ = 0.0f, set_w4_ = 0.0f;

    double auto_vx_ = 0.0, auto_vy_ = 0.0, auto_w_ = 0.0;

    std::vector<Waypoint> path_;
    rclcpp::Time calib_finish_time_;
    rclcpp::Time last_manual_time_;
    rclcpp::Time last_mode_time_;
    rclcpp::Time last_auto_time_;

    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr    pub_cmd_to_uart_;
    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr    pub_telemetry_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_manual_cmd_;
    rclcpp::Subscription<geometry_msgs::msg::Twist>::SharedPtr        sub_auto_cmd_;
    rclcpp::Subscription<nav_msgs::msg::Odometry>::SharedPtr          sub_odom_filtered_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_motor_speeds_;
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr              sub_mode_;
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr              sub_imu_status_;
    rclcpp::TimerBase::SharedPtr                                      timer_;
};

int main(int argc, char** argv) {
    rclcpp::init(argc, argv);
    rclcpp::spin(std::make_shared<RobotMainController>());
    rclcpp::shutdown();
    return 0;
}
