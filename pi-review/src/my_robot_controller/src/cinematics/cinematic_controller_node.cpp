/**
 * @file cinematic_controller_node.cpp
 * @brief Node điều phối tự hành trung tâm (Autonomous Cinematic Controller) cho robot quay phim.
 *        Quản lý State Machine (IDLE / GIMBAL_ONLY / FOLLOW / ORBIT_360 / TARGET_LOST / SAFETY_STOP),
 *        áp dụng SafetyFilter chung cho mọi mode, xuất lệnh qua /cmd_vel_auto và /gimbal/cmd,
 *        giữ tương thích ngược 100% với Tay cầm GameSir & App Android/Windows.
 */

#include "my_robot_controller/cinematics/cinematic_mode_base.hpp"
#include "my_robot_controller/cinematics/cinematic_types.hpp"
#include "my_robot_controller/cinematics/modes/follow_mode.hpp"
#include "my_robot_controller/cinematics/modes/gimbal_only_mode.hpp"
#include "my_robot_controller/cinematics/modes/orbit_360_mode.hpp"
#include "my_robot_controller/cinematics/safety_filter.hpp"
#include "my_robot_controller/mecanum_kinematics.hpp"

#include <arpa/inet.h>
#include <sys/socket.h>
#include <unistd.h>

#include <algorithm>
#include <atomic>
#include <cctype>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <memory>
#include <string>

#include "geometry_msgs/msg/twist.hpp"
#include "nav_msgs/msg/odometry.hpp"
#include "rclcpp/rclcpp.hpp"
#include "sensor_msgs/msg/laser_scan.hpp"
#include "std_msgs/msg/bool.hpp"
#include "std_msgs/msg/float32_multi_array.hpp"
#include "std_msgs/msg/int8.hpp"
#include "std_msgs/msg/string.hpp"
#include "std_srvs/srv/trigger.hpp"
#include <tf2/LinearMath/Matrix3x3.h>
#include <tf2/LinearMath/Quaternion.h>

using namespace std::chrono_literals;
using namespace my_robot_controller::cinematics;

class CinematicControllerNode : public rclcpp::Node {
public:
    CinematicControllerNode() : Node("cinematic_controller_node") {
        film_sub_=create_subscription<std_msgs::msg::Int8>("film/authority",1,
            [this](std_msgs::msg::Int8::SharedPtr msg) {
                film_seen_=FilmClock::now();
                film_auth_=msg->data;
                if (film_auth_!=2 && active_mode_!=CinematicModeId::IDLE) set_mode(CinematicModeId::IDLE,"Lease stop");
            });

        // 1. Tham số chung
        control_rate_hz_         = my_robot_controller::declare_positive_parameter(*this, "control_rate_hz", 40.0, false);
        auto_start_              = this->declare_parameter<bool>("auto_start", false);
        target_lost_timeout_sec_ = my_robot_controller::declare_positive_parameter(*this, "target_lost_timeout_sec", 0.50, false);
        gimbal_speed_pct_        = this->declare_parameter<int>("gimbal_speed_pct", 75);
        enable_lidar_safety_     = this->declare_parameter<bool>("enable_lidar_safety", false);
        lidar_scan_topic_        = this->declare_parameter<std::string>("lidar_scan_topic", "/scan");
        enable_app_sync_bcast_   = this->declare_parameter<bool>("enable_app_sync_bcast", true);

        // 2. Tham số Safety Filter
        SafetyFilterConfig s_cfg;
        s_cfg.safety_stop_distance_m   = this->declare_parameter<double>("safety.stop_distance_m", 0.85);
        s_cfg.safety_resume_distance_m = this->declare_parameter<double>("safety.resume_distance_m", 0.96);
        s_cfg.max_v_linear             = this->declare_parameter<double>("safety.max_v_linear", 0.30);
        s_cfg.max_w_yaw                = this->declare_parameter<double>("safety.max_w_yaw", 1.20);
        s_cfg.max_accel_v              = this->declare_parameter<double>("safety.max_accel_v", 0.55);
        s_cfg.max_decel_v              = this->declare_parameter<double>("safety.max_decel_v", 4.50);
        s_cfg.max_accel_w              = this->declare_parameter<double>("safety.max_accel_w", 1.80);
        s_cfg.max_decel_w              = this->declare_parameter<double>("safety.max_decel_w", 4.50);
        s_cfg.gimbal_slew_rate         = this->declare_parameter<double>("safety.gimbal_slew_rate", 3.00);
        s_cfg.lidar_stop_distance_m    = this->declare_parameter<double>("safety.lidar_stop_distance_m", 0.55);
        s_cfg.lidar_slow_distance_m    = this->declare_parameter<double>("safety.lidar_slow_distance_m", 1.00);
        safety_filter_.set_config(s_cfg);

        // 3. Tham số Mode: GIMBAL_ONLY
        GimbalOnlyConfig g_cfg;
        g_cfg.target_u_norm = this->declare_parameter<double>("gimbal_only.target_u_norm", 0.50);
        g_cfg.target_v_norm = this->declare_parameter<double>("gimbal_only.target_v_norm", 0.45);
        g_cfg.deadband_u    = this->declare_parameter<double>("gimbal_only.deadband_u", 0.05);
        g_cfg.deadband_v    = this->declare_parameter<double>("gimbal_only.deadband_v", 0.06);
        g_cfg.kp_pan        = this->declare_parameter<double>("gimbal_only.kp_pan", 1.20);
        g_cfg.kp_tilt       = this->declare_parameter<double>("gimbal_only.kp_tilt", 1.10);
        g_cfg.pan_sign      = this->declare_parameter<double>("gimbal_only.pan_sign", 1.0);
        g_cfg.tilt_sign     = this->declare_parameter<double>("gimbal_only.tilt_sign", -1.0);
        g_cfg.max_pan_vel   = this->declare_parameter<double>("gimbal_only.max_pan_vel", 0.70);
        g_cfg.max_tilt_vel  = this->declare_parameter<double>("gimbal_only.max_tilt_vel", 0.60);
        g_cfg.lpf_alpha     = this->declare_parameter<double>("gimbal_only.lpf_alpha", 0.30);
        gimbal_only_cfg_    = g_cfg;
        gimbal_only_mode_.set_config(gimbal_only_cfg_);

        // 4. Tham số Mode: FOLLOW
        FollowModeConfig f_cfg;
        f_cfg.target_distance_m    = this->declare_parameter<double>("follow.target_distance_m", 1.00);
        f_cfg.dist_deadband_m      = this->declare_parameter<double>("follow.dist_deadband_m", 0.08);
        f_cfg.kp_dist              = this->declare_parameter<double>("follow.kp_dist", 0.70);
        f_cfg.kp_yaw               = this->declare_parameter<double>("follow.kp_yaw", -0.95);
        f_cfg.yaw_deadband_norm    = this->declare_parameter<double>("follow.yaw_deadband_norm", 0.08);
        f_cfg.phi_deadband_rad     = this->declare_parameter<double>("follow.phi_deadband_rad", 0.075);
        f_cfg.max_v_linear         = this->declare_parameter<double>("follow.max_v_linear", 0.30);
        f_cfg.max_w_yaw            = this->declare_parameter<double>("follow.max_w_yaw", 0.65);
        f_cfg.yellow_max_v         = this->declare_parameter<double>("follow.yellow_max_v", 0.08);
        f_cfg.yellow_max_w         = this->declare_parameter<double>("follow.yellow_max_w", 0.35);
        f_cfg.min_move_v           = this->declare_parameter<double>("follow.min_move_v", 0.09);
        f_cfg.min_move_w           = this->declare_parameter<double>("follow.min_move_w", 0.22);
        f_cfg.enable_gimbal_assist = this->declare_parameter<bool>("follow.enable_gimbal_assist", false);
        follow_cfg_                = f_cfg;
        follow_mode_.set_config(follow_cfg_, gimbal_only_cfg_);

        // 5. Tham số Mode: ORBIT_360
        Orbit360Config o_cfg;
        o_cfg.target_distance_m = this->declare_parameter<double>("orbit.target_distance_m", 1.50);
        o_cfg.orbit_speed_m_s   = this->declare_parameter<double>("orbit.orbit_speed_m_s", 0.20);
        o_cfg.kp_yaw            = this->declare_parameter<double>("orbit.kp_yaw", 1.80);
        o_cfg.kp_dist           = this->declare_parameter<double>("orbit.kp_dist", 1.20);
        o_cfg.kd_dist           = this->declare_parameter<double>("orbit.kd_dist", 0.15);
        o_cfg.max_v_linear      = this->declare_parameter<double>("orbit.max_v_linear", 0.30);
        o_cfg.max_w_yaw         = this->declare_parameter<double>("orbit.max_w_yaw", 1.20);
        o_cfg.orbit_direction   = this->declare_parameter<int>("orbit.orbit_direction", 1);
        o_cfg.continuous_orbit  = this->declare_parameter<bool>("orbit.continuous_orbit", false);
        orbit_mode_.set_config(o_cfg);

        // 6. Publishers
        pub_cmd_vel_auto_     = this->create_publisher<geometry_msgs::msg::Twist>("/cmd_vel_auto", 10);
        pub_gimbal_cmd_       = this->create_publisher<std_msgs::msg::Float32MultiArray>("gimbal/cmd", 10);
        pub_robot_mode_       = this->create_publisher<std_msgs::msg::Int8>("robot_mode", 10);
        pub_follow_status_    = this->create_publisher<std_msgs::msg::String>("follow/status", 10);
        pub_cinematic_status_ = this->create_publisher<std_msgs::msg::String>("cinematic/status", 10);

        // 7. Subscribers
        sub_target_state_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "/perception/target_state", 10,
            std::bind(&CinematicControllerNode::target_state_cb, this, std::placeholders::_1));

        sub_remote_auto_ = this->create_subscription<std_msgs::msg::Bool>(
            "/perception/remote_auto_enable", 10,
            std::bind(&CinematicControllerNode::remote_auto_cb, this, std::placeholders::_1));

        sub_odom_ = this->create_subscription<nav_msgs::msg::Odometry>(
            "odom/filtered", 10,
            std::bind(&CinematicControllerNode::odom_cb, this, std::placeholders::_1));

        sub_gimbal_tele_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "gimbal/telemetry", 10,
            std::bind(&CinematicControllerNode::gimbal_tele_cb, this, std::placeholders::_1));

        sub_set_mode_ = this->create_subscription<std_msgs::msg::String>(
            "cinematic/set_mode", 10,
            std::bind(&CinematicControllerNode::set_mode_topic_cb, this, std::placeholders::_1));

        sub_set_framing_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "cinematic/set_framing", 10,
            [this](const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
                if (msg->data.size() < 2) return;
                if (!std::isfinite(msg->data[0]) || !std::isfinite(msg->data[1])) return;
                gimbal_only_cfg_.target_u_norm = std::clamp(static_cast<double>(msg->data[0]), 0.20, 0.80);
                gimbal_only_cfg_.target_v_norm = std::clamp(static_cast<double>(msg->data[1]), 0.25, 0.75);
                gimbal_only_mode_.set_config(gimbal_only_cfg_);
                follow_mode_.set_config(follow_cfg_, gimbal_only_cfg_);
                RCLCPP_INFO(this->get_logger(), "Framing -> u=%.3f, v=%.3f",
                            gimbal_only_cfg_.target_u_norm, gimbal_only_cfg_.target_v_norm);
            });

        sub_robot_mode_ = this->create_subscription<std_msgs::msg::Int8>(
            "robot_mode", 10,
            std::bind(&CinematicControllerNode::robot_mode_cb, this, std::placeholders::_1));

        if (enable_lidar_safety_) {
            sub_lidar_ = this->create_subscription<sensor_msgs::msg::LaserScan>(
                lidar_scan_topic_, rclcpp::SensorDataQoS(),
                [this](const sensor_msgs::msg::LaserScan::SharedPtr msg) {
                    safety_filter_.update_obstacle_scan(*msg);
                    last_lidar_time_ = this->now();
                });
        }

        // 8. Services (100% tương thích ngược GameSir & App + tiện ích chuyển mode)
        srv_follow_start_ = this->create_service<std_srvs::srv::Trigger>(
            "follow/start",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                set_mode(CinematicModeId::FOLLOW, "Service follow/start");
                res->success = true;
                res->message = "Cinematic mode -> FOLLOW";
            });

        srv_follow_stop_ = this->create_service<std_srvs::srv::Trigger>(
            "follow/stop",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                set_mode(CinematicModeId::IDLE, "Service follow/stop");
                res->success = true;
                res->message = "Cinematic mode -> IDLE (stopped)";
            });

        srv_orbit_start_ = this->create_service<std_srvs::srv::Trigger>(
            "orbit/start",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                set_mode(CinematicModeId::ORBIT_360, "Service orbit/start");
                res->success = true;
                res->message = "Cinematic mode -> ORBIT_360";
            });

        srv_orbit_stop_ = this->create_service<std_srvs::srv::Trigger>(
            "orbit/stop",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                set_mode(CinematicModeId::IDLE, "Service orbit/stop");
                res->success = true;
                res->message = "Cinematic mode -> IDLE (stopped)";
            });

        srv_orbit_toggle_ = this->create_service<std_srvs::srv::Trigger>(
            "orbit/toggle_direction",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                const int dir = orbit_mode_.toggle_direction();
                res->success = true;
                res->message = (dir > 0) ? "Orbit direction -> CW" : "Orbit direction -> CCW";
                RCLCPP_INFO(this->get_logger(), "%s", res->message.c_str());
            });

        srv_gimbal_only_start_ = this->create_service<std_srvs::srv::Trigger>(
            "gimbal_track/start",
            [this](const std::shared_ptr<std_srvs::srv::Trigger::Request>,
                   std::shared_ptr<std_srvs::srv::Trigger::Response> res) {
                set_mode(CinematicModeId::GIMBAL_ONLY, "Service gimbal_track/start");
                res->success = true;
                res->message = "Cinematic mode -> GIMBAL_ONLY";
            });

        // 9. Control timer (30-50Hz)
        dt_sec_ = 1.0 / control_rate_hz_;
        const auto period = std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::duration<double>(dt_sec_));
        timer_ = this->create_wall_timer(period, std::bind(&CinematicControllerNode::control_loop, this));

        last_target_time_ = this->now() - rclcpp::Duration::from_seconds(10.0);
        last_lidar_time_  = this->now() - rclcpp::Duration::from_seconds(10.0);

        RCLCPP_INFO(this->get_logger(), "==========================================================");
        RCLCPP_INFO(this->get_logger(), "  Autonomous Cinematic Controller Ready (%.1f Hz)", control_rate_hz_);
        RCLCPP_INFO(this->get_logger(), "  Modes    : IDLE | GIMBAL_ONLY | FOLLOW | ORBIT_360");
        RCLCPP_INFO(this->get_logger(), "  Services : follow/start|stop, orbit/start|stop|toggle_direction, gimbal_track/start");
        RCLCPP_INFO(this->get_logger(), "  Topics   : /cmd_vel_auto, gimbal/cmd, cinematic/set_mode, follow/status");
        RCLCPP_INFO(this->get_logger(), "==========================================================");
    }

private:
    using FilmClock=std::chrono::steady_clock;
    FilmClock::time_point film_seen_{};
    int film_auth_=0;
    int authority() const {
        return FilmClock::now()-film_seen_<std::chrono::milliseconds(300)?film_auth_:0;
    }
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr film_sub_;

    void set_mode(CinematicModeId next_mode, const char* source) {
        if (next_mode != CinematicModeId::IDLE && authority() != 2) return;
        const bool was_active = (active_mode_ != CinematicModeId::IDLE);
        active_mode_ = next_mode;
        gimbal_only_mode_.reset();
        follow_mode_.reset();
        orbit_mode_.reset();
        safety_filter_.reset();

        const bool is_active = (active_mode_ != CinematicModeId::IDLE);
        if (!is_active && was_active) {
            publish_vehicle_stop();
            if (was_gimbal_active_) {
                publish_gimbal_stop();
                was_gimbal_active_ = false;
            }
            was_vehicle_active_ = false;
        } else if (active_mode_ == CinematicModeId::FOLLOW || active_mode_ == CinematicModeId::ORBIT_360) {
            // Chủ động mở khóa trạng thái cho phép chạy tự hành (0x0D) trên robot_controller
            auto mode_msg = std_msgs::msg::Int8();
            mode_msg.data = 0x0D;
            pub_robot_mode_->publish(mode_msg);
        }

        if (enable_app_sync_bcast_) {
            broadcast_mode_to_app(is_active);
        }

        RCLCPP_INFO(this->get_logger(), "[%s] Mode -> %s", source, to_string(active_mode_));
    }

    void set_mode_topic_cb(const std_msgs::msg::String::SharedPtr msg) {
        std::string s = msg->data;
        std::transform(s.begin(), s.end(), s.begin(),
                       [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
        if (s == "IDLE" || s == "STOP")              set_mode(CinematicModeId::IDLE, "cinematic/set_mode");
        else if (s == "GIMBAL_ONLY" || s == "GIMBAL") set_mode(CinematicModeId::GIMBAL_ONLY, "cinematic/set_mode");
        else if (s == "FOLLOW")                       set_mode(CinematicModeId::FOLLOW, "cinematic/set_mode");
        else if (s == "ORBIT_360" || s == "ORBIT")    set_mode(CinematicModeId::ORBIT_360, "cinematic/set_mode");
        else {
            RCLCPP_WARN(this->get_logger(), "cinematic/set_mode không hợp lệ: '%s'", msg->data.c_str());
        }
    }

    void robot_mode_cb(const std_msgs::msg::Int8::SharedPtr msg) {
        if (active_mode_ != CinematicModeId::IDLE && static_cast<uint8_t>(msg->data) == 0x01) {
            set_mode(CinematicModeId::IDLE, "robot_mode 0x01 STOP");
        }
    }

    void remote_auto_cb(const std_msgs::msg::Bool::SharedPtr msg) {
        // UDP 8001 has no lease identity. Only accept STOP here.
        if (!msg->data) set_mode(CinematicModeId::IDLE, "UDP8001 STOP");
    }

    void target_state_cb(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() < 14) return;
        target_.found       = (msg->data[0] > 0.5f);
        target_.distance_m  = msg->data[1];
        target_.u_px        = msg->data[2];
        target_.v_px        = msg->data[3];
        target_.frame_w     = msg->data[4];
        target_.frame_h     = msg->data[5];
        target_.has_phi     = (msg->data[6] > 0.5f);
        target_.phi_rad     = msg->data[7];
        target_.confidence  = msg->data[8];
        target_.track_id    = static_cast<int>(std::lround(msg->data[9]));
        target_.speed_scale = msg->data[10];
        target_.hard_stop   = (msg->data[11] > 0.5f);
        target_.box_w          = msg->data[12];
        target_.box_h          = msg->data[13];
        target_.distance_valid = (msg->data.size() >= 15)
                                 ? (msg->data[14] > 0.5f)
                                 : (target_.found && target_.distance_m > 0.05);
        last_target_time_      = this->now();
    }

    void odom_cb(const nav_msgs::msg::Odometry::SharedPtr msg) {
        vehicle_.odom_received = true;
        vehicle_.x  = msg->pose.pose.position.x;
        vehicle_.y  = msg->pose.pose.position.y;
        vehicle_.vx = msg->twist.twist.linear.x;
        vehicle_.vy = msg->twist.twist.linear.y;
        vehicle_.wz = msg->twist.twist.angular.z;

        tf2::Quaternion q(
            msg->pose.pose.orientation.x, msg->pose.pose.orientation.y,
            msg->pose.pose.orientation.z, msg->pose.pose.orientation.w);
        tf2::Matrix3x3 m(q);
        double r = 0.0, p = 0.0, yaw = 0.0;
        m.getRPY(r, p, yaw);
        vehicle_.yaw_rad = yaw;
    }

    void gimbal_tele_cb(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() < 5) return;
        const uint8_t flags      = static_cast<uint8_t>(std::lround(msg->data[0]));
        gimbal_.motor_awake      = (flags & (1u << 0)) != 0;
        gimbal_.telemetry_valid  = (flags & (1u << 3)) != 0;
        gimbal_.battery_pct      = static_cast<uint8_t>(std::lround(msg->data[1]));
        gimbal_.pan_deg          = msg->data[2];
        gimbal_.tilt_deg         = msg->data[3];
        gimbal_.roll_deg         = msg->data[4];
    }

    void publish_vehicle_twist(double vx, double vy, double wz) {
        auto twist = geometry_msgs::msg::Twist();
        twist.linear.x  = vx;
        twist.linear.y  = vy;
        twist.angular.z = wz;
        pub_cmd_vel_auto_->publish(twist);
    }

    void publish_vehicle_stop() {
        publish_vehicle_twist(0.0, 0.0, 0.0);
    }

    // Đúng định dạng 6-float của ble_hub_node: [cmd_id, seq, pan, tilt, roll, speed_pct]
    void publish_gimbal_vel(double pan, double tilt) {
        auto msg = std_msgs::msg::Float32MultiArray();
        msg.data = {
            1.0f, // GimbalCmd::MOVE_VEL
            static_cast<float>(++gimbal_cmd_seq_),
            static_cast<float>(std::clamp(pan,  -1.0, 1.0)),
            static_cast<float>(std::clamp(tilt, -1.0, 1.0)),
            0.0f,
            static_cast<float>(std::clamp(gimbal_speed_pct_, 10, 100)),
        };
        pub_gimbal_cmd_->publish(msg);
    }

    void publish_gimbal_stop() {
        auto msg = std_msgs::msg::Float32MultiArray();
        msg.data = {
            0.0f, // GimbalCmd::STOP
            static_cast<float>(++gimbal_cmd_seq_),
            0.0f, 0.0f, 0.0f, 0.0f,
        };
        pub_gimbal_cmd_->publish(msg);
    }

    void publish_status(const std::string& text) {
        auto msg = std_msgs::msg::String();
        msg.data = text;
        if (pub_follow_status_->get_subscription_count() > 0) {
            pub_follow_status_->publish(msg);
        }
        if (pub_cinematic_status_->get_subscription_count() > 0) {
            pub_cinematic_status_->publish(msg);
        }
    }

    void broadcast_mode_to_app(bool is_auto) {
        int sock = socket(AF_INET, SOCK_DGRAM, 0);
        if (sock < 0) return;
        int bcast = 1;
        setsockopt(sock, SOL_SOCKET, SO_BROADCAST, &bcast, sizeof(bcast));
        const std::string payload = is_auto ? "BTN:AUTO_MODE:AUTO:PI" : "BTN:AUTO_MODE:MANUAL:PI";
        const char* targets[] = {"255.255.255.255", "192.168.2.255"};
        for (const char* ip : targets) {
            sockaddr_in dst{};
            dst.sin_family = AF_INET;
            dst.sin_port = htons(5005);
            if (inet_pton(AF_INET, ip, &dst.sin_addr) == 1) {
                sendto(sock, payload.c_str(), payload.size(), 0,
                       reinterpret_cast<sockaddr*>(&dst), sizeof(dst));
            }
        }
        ::close(sock);
    }

    ICinematicMode* current_mode_impl() {
        switch (active_mode_) {
            case CinematicModeId::GIMBAL_ONLY: return &gimbal_only_mode_;
            case CinematicModeId::FOLLOW:      return &follow_mode_;
            case CinematicModeId::ORBIT_360:   return &orbit_mode_;
            default:                           return nullptr;
        }
    }

    void control_loop() {
        if (authority()!=2 && active_mode_!=CinematicModeId::IDLE) set_mode(CinematicModeId::IDLE,"Lease timeout");
        const auto now = this->now();
        target_.fresh = ((now - last_target_time_).seconds() <= target_lost_timeout_sec_);

        if (enable_lidar_safety_ && (now - last_lidar_time_).seconds() > 0.5) {
            safety_filter_.clear_obstacle_scan();
        }

        // Đồng bộ trạng thái AUTO/MANUAL định kỳ 1.5s sang App Android
        if (enable_app_sync_bcast_) {
            const auto steady_now = std::chrono::steady_clock::now();
            if (std::chrono::duration<double>(steady_now - last_bcast_tp_).count() >= 1.5) {
                last_bcast_tp_ = steady_now;
                broadcast_mode_to_app(active_mode_ != CinematicModeId::IDLE);
            }
        }

        if (auto_start_ && active_mode_ == CinematicModeId::IDLE && target_.fresh && target_.found) {
            set_mode(CinematicModeId::FOLLOW, "Auto-Start");
        }

        if (active_mode_ == CinematicModeId::IDLE) {
            if (was_vehicle_active_) {
                publish_vehicle_stop();
                was_vehicle_active_ = false;
            }
            if (was_gimbal_active_) {
                publish_gimbal_stop();
                was_gimbal_active_ = false;
            }
            publish_status("IDLE: STOPPED (MANUAL/PAUSED)");
            return;
        }

        CinematicCommand raw_cmd;
        bool completed = false;
        std::string mode_detail;

        ICinematicMode* mode = current_mode_impl();
        if (mode) {
            mode->compute(target_, vehicle_, gimbal_, dt_sec_, raw_cmd, completed, mode_detail);
        }

        if (completed) {
            RCLCPP_INFO(this->get_logger(), "%s -> Trở về IDLE.", mode_detail.c_str());
            set_mode(CinematicModeId::IDLE, "Mode completed");
            publish_status("IDLE: COMPLETED");
            return;
        }

        // Lọc an toàn chung cho MỌI chế độ
        const SafetyResult safe = safety_filter_.apply(active_mode_, target_, raw_cmd, dt_sec_);

        // 1. Xuất lệnh xe qua /cmd_vel_auto (chỉ khi mode điều khiển xe)
        if (safe.cmd.enable_vehicle) {
            publish_vehicle_twist(safe.cmd.vx, safe.cmd.vy, safe.cmd.wz);
            was_vehicle_active_ = true;
        } else if (was_vehicle_active_) {
            publish_vehicle_stop();
            was_vehicle_active_ = false;
        }

        // 2. Xuất lệnh Gimbal qua gimbal/cmd (~20Hz khi đang điều khiển gimbal)
        if (safe.cmd.enable_gimbal) {
            const bool gimbal_moving = (std::abs(safe.cmd.gimbal_pan_vel)  > 1e-3 ||
                                        std::abs(safe.cmd.gimbal_tilt_vel) > 1e-3);
            if (gimbal_moving) {
                if ((++gimbal_tx_div_ % 2) == 0) {
                    publish_gimbal_vel(safe.cmd.gimbal_pan_vel, safe.cmd.gimbal_tilt_vel);
                }
                was_gimbal_active_ = true;
            } else if (was_gimbal_active_) {
                publish_gimbal_stop();
                was_gimbal_active_ = false;
            }
        } else if (was_gimbal_active_) {
            publish_gimbal_stop();
            was_gimbal_active_ = false;
        }

        const std::string status_str = safe.reason.empty()
                                       ? mode_detail
                                       : (std::string(to_string(safe.effective_state)) + ": " + safe.reason);
        publish_status(status_str);
        RCLCPP_INFO_THROTTLE(this->get_logger(), *this->get_clock(), 1000, "%s", status_str.c_str());
    }

    double control_rate_hz_         = 40.0;
    double dt_sec_                  = 0.025;
    bool   auto_start_              = false;
    double target_lost_timeout_sec_ = 0.50;
    int    gimbal_speed_pct_        = 75;
    bool   enable_lidar_safety_     = false;
    std::string lidar_scan_topic_   = "/scan";
    bool   enable_app_sync_bcast_   = true;

    CinematicModeId active_mode_ = CinematicModeId::IDLE;
    GimbalOnlyConfig gimbal_only_cfg_;
    FollowModeConfig follow_cfg_;
    GimbalOnlyMode  gimbal_only_mode_;
    FollowMode      follow_mode_;
    Orbit360Mode    orbit_mode_;
    SafetyFilter    safety_filter_;

    TargetState  target_;
    VehicleState vehicle_;
    GimbalState  gimbal_;

    bool     was_vehicle_active_ = false;
    bool     was_gimbal_active_  = false;
    uint16_t gimbal_cmd_seq_     = 0;
    uint32_t gimbal_tx_div_      = 0;

    rclcpp::Time last_target_time_;
    rclcpp::Time last_lidar_time_;
    std::chrono::steady_clock::time_point last_bcast_tp_{};

    rclcpp::Publisher<geometry_msgs::msg::Twist>::SharedPtr        pub_cmd_vel_auto_;
    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr pub_gimbal_cmd_;
    rclcpp::Publisher<std_msgs::msg::Int8>::SharedPtr              pub_robot_mode_;
    rclcpp::Publisher<std_msgs::msg::String>::SharedPtr            pub_follow_status_;
    rclcpp::Publisher<std_msgs::msg::String>::SharedPtr            pub_cinematic_status_;

    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_target_state_;
    rclcpp::Subscription<std_msgs::msg::Bool>::SharedPtr              sub_remote_auto_;
    rclcpp::Subscription<nav_msgs::msg::Odometry>::SharedPtr          sub_odom_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_gimbal_tele_;
    rclcpp::Subscription<std_msgs::msg::String>::SharedPtr            sub_set_mode_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_set_framing_;
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr              sub_robot_mode_;
    rclcpp::Subscription<sensor_msgs::msg::LaserScan>::SharedPtr      sub_lidar_;

    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_follow_start_;
    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_follow_stop_;
    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_orbit_start_;
    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_orbit_stop_;
    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_orbit_toggle_;
    rclcpp::Service<std_srvs::srv::Trigger>::SharedPtr srv_gimbal_only_start_;

    rclcpp::TimerBase::SharedPtr timer_;
};

int main(int argc, char** argv) {
    rclcpp::init(argc, argv);
    rclcpp::spin(std::make_shared<CinematicControllerNode>());
    rclcpp::shutdown();
    return 0;
}
