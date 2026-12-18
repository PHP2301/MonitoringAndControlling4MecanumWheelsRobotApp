#include "my_robot_communication/ble/ble_core.hpp"
#include "my_robot_communication/ble/devices/dji_rs3_mini/gimbal_driver.hpp"
#include "std_msgs/msg/u_int64_multi_array.hpp"
#include "my_robot_communication/ble/devices/gamesir_t1d/gamesir_driver.hpp"
#include "my_robot_communication/protocol/udp_protocol.hpp"

#include <arpa/inet.h>
#include <sys/socket.h>
#include <unistd.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <memory>
#include <mutex>
#include <string>
#include <vector>

#include "rclcpp/rclcpp.hpp"
#include "std_msgs/msg/float32_multi_array.hpp"
#include "std_msgs/msg/int8.hpp"
#include "std_msgs/msg/string.hpp"
#include "std_msgs/msg/u_int8_multi_array.hpp"
#include "std_srvs/srv/trigger.hpp"

using namespace std::chrono_literals;
using namespace my_robot_communication;

class BleHubNode : public rclcpp::Node {
public:
    BleHubNode() : Node("ble_hub_node") {
        this->declare_parameter<std::string>("gimbal_suffix", "");
        const std::string gimbal_suffix = this->get_parameter("gimbal_suffix").as_string();

        // 1. Publishers điều khiển xe trực tiếp
        pub_manual_cmd_ = this->create_publisher<std_msgs::msg::Float32MultiArray>("cmd_vel_manual", 10);
        pub_mode_       = this->create_publisher<std_msgs::msg::Int8>("robot_mode", 10);

        // 2. Publishers telemetry Gimbal & trạng thái thiết bị BLE -> udp_node
        pub_gimbal_tele_ = this->create_publisher<std_msgs::msg::Float32MultiArray>(
            protocol::TOPIC_GIMBAL_TELEMETRY, 10);
        pub_ble_status_  = this->create_publisher<std_msgs::msg::UInt8MultiArray>(
            protocol::TOPIC_BLE_DEV_STATUS, 10);

        // 3. Auto Follow clients & status sync
        follow_start_cli_ = this->create_client<std_srvs::srv::Trigger>("follow/start");
        follow_stop_cli_  = this->create_client<std_srvs::srv::Trigger>("follow/stop");

        sub_follow_status_ = this->create_subscription<std_msgs::msg::String>(
            "follow/status", 10, [this](const std_msgs::msg::String::SharedPtr msg) {
                const bool is_idle = (msg->data.rfind("IDLE", 0) == 0);
                std::lock_guard<std::mutex> lk(gamesir_mutex_);
                if (gamesir_.isAutoFollow() != !is_idle) {
                    gamesir_.setAutoFollow(!is_idle);
                }
            });

        // 4. Subscriber nhận lệnh Gimbal từ udp_node (hoặc node ROS 2 khác)
        sub_gimbal_cmd_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            protocol::TOPIC_GIMBAL_CMD, 10,
            std::bind(&BleHubNode::onGimbalCmd, this, std::placeholders::_1));

        // 5. Lắp ráp BleCore + GimbalDriver + GameSirDriver
        ble_core_ = std::make_unique<ble::BleCore>(gimbal_suffix);

        gimbal_ = std::make_unique<ble::dji_rs3_mini::GimbalDriver>(
            [this](const std::vector<uint8_t>& frame) { return ble_core_->writeGimbalRawAsync(frame); },
            [this]() { return ble_core_->isGimbalConnected(); }
        );

        ble_core_->registerGameSirNotifyCallback([this](const uint8_t* data, size_t len) {
            onGameSirRaw(data, len);
        });
        ble_core_->registerGimbalNotifyCallback([this](const uint8_t* data, size_t len) {
            gimbal_->onBleNotify(data, len);
        });
        ble_core_->registerGimbalConnectedCallback([this]() {
            gimbal_->onConnected();
        });
        ble_core_->registerStateChangeCallback([this]() {
            ble_status_dirty_.store(true);
        });

        pose_pub_ = create_publisher<std_msgs::msg::UInt64MultiArray>("film/pose_window", 1);
        gamesir_override_pub_ = create_publisher<std_msgs::msg::Int8>("film/gamesir_override", 1);
        
        film_sub_=create_subscription<std_msgs::msg::Int8>("film/authority",1,
            [this](std_msgs::msg::Int8::SharedPtr msg) {
                const int before=authority();
                film_seen_=FilmClock::now();
                film_auth_=msg->data;
                (void)before;
                if (!film_auth_ && before) gimbal_->stopMove();
            });

        gimbal_->start();
        ble_core_->start();

        // 6. Timers
        control_timer_     = this->create_wall_timer(25ms,   std::bind(&BleHubNode::onControlTimer, this));
        gimbal_tele_timer_ = this->create_wall_timer(250ms,  std::bind(&BleHubNode::publishGimbalTelemetry, this));
        ble_status_timer_  = this->create_wall_timer(1000ms, std::bind(&BleHubNode::publishBleDevicesStatus, this));

        RCLCPP_INFO(this->get_logger(), "==========================================================");
        RCLCPP_INFO(this->get_logger(), "  BLE Hub Node (ROS 2 Native): GameSir T1d + DJI RS 3 Mini");
        RCLCPP_INFO(this->get_logger(), "  - Can Trai (LS)   : Tien / Lui / Di ngang Trai-Phai");
        RCLCPP_INFO(this->get_logger(), "  - Can Phai (RS) X : Xoay xe tai cho Trai / Phai");
        RCLCPP_INFO(this->get_logger(), "  - Can Phai (RS) Y : Tang / Giam tran toc do (2 - 30 rad/s)");
        RCLCPP_INFO(this->get_logger(), "  - D-Pad           : Xoay Gimbal 4 huong (Pan / Tilt)");
        RCLCPP_INFO(this->get_logger(), "  - Nut X/Y/A/B     : E-Stop / Auto Follow / Home / Stop");
        RCLCPP_INFO(this->get_logger(), "  - ROS Topics      : /gimbal/cmd, /gimbal/telemetry, /ble/devices_status");
        RCLCPP_INFO(this->get_logger(), "==========================================================");
    }

    ~BleHubNode() override {
        RCLCPP_INFO(this->get_logger(), "Dang dung BLE Hub Node an toan...");
        if (gimbal_) {
            gimbal_->stopMove();
            gimbal_->stop();
        }
        if (ble_core_) {
            ble_core_->stop();
        }
        ble::gamesir_t1d::RobotKinematicsOutput stop_out;
        stop_out.state_run = 0x01;
        publishDriveOutput(stop_out);
    }

private:

    using FilmClock=std::chrono::steady_clock;
    FilmClock::time_point film_seen_{};
    int film_auth_=0;
    int authority() const {
        return FilmClock::now()-film_seen_<std::chrono::milliseconds(300)?film_auth_:0;
    }
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr film_sub_;
    rclcpp::Publisher<std_msgs::msg::UInt64MultiArray>::SharedPtr pose_pub_;
    rclcpp::Publisher<std_msgs::msg::Int8>::SharedPtr gamesir_override_pub_;
    bool gamesir_manual_active_ = false;
    void publishDriveOutput(const ble::gamesir_t1d::RobotKinematicsOutput& out) {
        auto mode_msg = std_msgs::msg::Int8();
        mode_msg.data = static_cast<int8_t>(out.state_run);
        pub_mode_->publish(mode_msg);

        auto cmd_msg = std_msgs::msg::Float32MultiArray();
        cmd_msg.data = {0.0f, 0.0f, 0.0f, out.vx, out.vy, out.w, out.w1, out.w2, out.w3, out.w4};
        pub_manual_cmd_->publish(cmd_msg);
    }

    void notifyAutoFollowAndApp(bool enable_auto) {
        auto req = std::make_shared<std_srvs::srv::Trigger::Request>();
        if (enable_auto) {
            if (follow_start_cli_->service_is_ready()) follow_start_cli_->async_send_request(req);
        } else {
            if (follow_stop_cli_->service_is_ready())  follow_stop_cli_->async_send_request(req);
        }

        int sock = socket(AF_INET, SOCK_DGRAM, 0);
        if (sock >= 0) {
            const std::string json_cmd = enable_auto
                ? "{\"auto_enable\":true,\"cmd\":\"START\"}"
                : "{\"auto_enable\":false,\"cmd\":\"STOP\"}";
            sockaddr_in dst8001{};
            dst8001.sin_family = AF_INET;
            dst8001.sin_port = htons(8001);
            inet_pton(AF_INET, "127.0.0.1", &dst8001.sin_addr);
            for (int i = 0; i < 2; ++i) {
                sendto(sock, json_cmd.c_str(), json_cmd.size(), 0,
                       reinterpret_cast<sockaddr*>(&dst8001), sizeof(dst8001));
            }

            int bcast = 1;
            setsockopt(sock, SOL_SOCKET, SO_BROADCAST, &bcast, sizeof(bcast));
            const std::string sync_msg = enable_auto
                ? "BTN:AUTO_MODE:AUTO:GAMEPAD"
                : "BTN:AUTO_MODE:MANUAL:GAMEPAD";
            const char* targets[] = {"255.255.255.255", "192.168.2.255"};
            for (const char* ip : targets) {
                sockaddr_in dst5005{};
                dst5005.sin_family = AF_INET;
                dst5005.sin_port = htons(5005);
                if (inet_pton(AF_INET, ip, &dst5005.sin_addr) == 1) {
                    sendto(sock, sync_msg.c_str(), sync_msg.size(), 0,
                           reinterpret_cast<sockaddr*>(&dst5005), sizeof(dst5005));
                }
            }
            ::close(sock);
        }

        if (!enable_auto) {
            auto mode_msg = std_msgs::msg::Int8();
            mode_msg.data = 0x01;
            pub_mode_->publish(mode_msg);
        }
    }

    void broadcastButtonSync(const std::string& btn_id, const std::string& action) {
        int sock = socket(AF_INET, SOCK_DGRAM, 0);
        if (sock < 0) return;
        int bcast = 1;
        setsockopt(sock, SOL_SOCKET, SO_BROADCAST, &bcast, sizeof(bcast));
        const std::string payload = "BTN:" + btn_id + ":" + action + ":GAMESIR";
        const char* targets[] = {"255.255.255.255", "192.168.2.255"};
        for (const char* ip : targets) {
            sockaddr_in dst5005{};
            dst5005.sin_family = AF_INET;
            dst5005.sin_port = htons(5005);
            if (inet_pton(AF_INET, ip, &dst5005.sin_addr) == 1) {
                sendto(sock, payload.c_str(), payload.size(), 0,
                       reinterpret_cast<sockaddr*>(&dst5005), sizeof(dst5005));
            }
        }
        ::close(sock);
    }

    void onGameSirRaw(const uint8_t* data, size_t len) {
        ble::gamesir_t1d::GameSirPacket pkt;
        bool publish = false;
        ble::gamesir_t1d::RobotKinematicsOutput out;
        bool emergency = false;
        bool just_stop = false;
        uint8_t dpad = 0;
        {
            std::lock_guard<std::mutex> lk(gamesir_mutex_);
            if (!gamesir_.decodePacket(data, len, pkt)) return;
            const bool prev = gamesir_.isEmergency();
            out = gamesir_.update(pkt, publish);
            emergency = gamesir_.isEmergency();
            if (prev != emergency) ble_status_dirty_.store(true);
            just_stop = pkt.just_btn_b || pkt.just_btn_x;
            dpad = pkt.dpad;
        }
        // Camera capture/record/switch triggers over UDP 5005 (always available, independent of drive)
        if (pkt.just_l2) {
            RCLCPP_INFO(this->get_logger(), "[GAMESIR] L2 -> TAKE_PHOTO (UDP 5005)");
            broadcastButtonSync("TAKE_PHOTO", "CLICK");
        }
        if (pkt.just_l1) {
            RCLCPP_INFO(this->get_logger(), "[GAMESIR] L1 -> START_RECORD (UDP 5005)");
            broadcastButtonSync("START_RECORD", "CLICK");
        }
        if (pkt.just_r1) {
            RCLCPP_INFO(this->get_logger(), "[GAMESIR] R1 -> STOP_RECORD (UDP 5005)");
            broadcastButtonSync("STOP_RECORD", "CLICK");
        }
        if (pkt.just_r2) {
            RCLCPP_INFO(this->get_logger(), "[GAMESIR] R2 -> SWITCH_CAMERA (UDP 5005)");
            broadcastButtonSync("SWITCH_CAMERA", "CLICK");
        }
        if (emergency) {
            gamesir_manual_active_ = false;
            std_msgs::msg::Int8 ov;
            ov.data = 0;
            gamesir_override_pub_->publish(ov);
            gimbal_->stopMove();
            ble::gamesir_t1d::RobotKinematicsOutput stop_out;
            stop_out.state_run = 0x01;
            publishDriveOutput(stop_out);
            return;
        }
        // GameSir physical priority: E-Stop > Manual/GameSir > Auto Cinematic (APP-T06)
        const bool stick_or_home = (out.state_run == 0x03 || out.state_run == 0x05);
        if (stick_or_home) {
            gamesir_manual_active_ = true;
            std_msgs::msg::Int8 ov;
            ov.data = 1;
            gamesir_override_pub_->publish(ov);
            publishDriveOutput(out);
        } else if (just_stop) {
            gamesir_manual_active_ = false;
            std_msgs::msg::Int8 ov;
            ov.data = 0;
            gamesir_override_pub_->publish(ov);
            notifyAutoFollowAndApp(false);
            publishDriveOutput(out);
        }
        // D-Pad controls gimbal directly when GameSir is not in E-Stop
        if (dpad != prev_dpad_) {
            prev_dpad_ = dpad;
            if (dpad == 0) {
                gimbal_->stopMove();
            } else {
                float pan = 0.0f, tilt = 0.0f;
                if (dpad == 1) tilt =  0.7f;
                else if (dpad == 5) tilt = -0.7f;
                else if (dpad == 3) pan =  0.7f;
                else if (dpad == 7) pan = -0.7f;
                gimbal_->moveSmooth(pan, tilt, 0.0f, 0.75f, true);
            }
        }
    }

    void onControlTimer() {
        const bool gs_conn = ble_core_ && ble_core_->isGameSirConnected();
        bool publish = false;
        ble::gamesir_t1d::RobotKinematicsOutput out;
        bool emergency = false;
        {
            std::lock_guard<std::mutex> lk(gamesir_mutex_);
            out = gamesir_.step(gs_conn, publish);
            emergency = gamesir_.isEmergency();
        }
        if (gs_conn && !emergency && (out.state_run == 0x03 || out.state_run == 0x05)) {
            gamesir_manual_active_ = true;
            std_msgs::msg::Int8 ov;
            ov.data = 1;
            gamesir_override_pub_->publish(ov);
            if (publish) publishDriveOutput(out);
        } else if (gamesir_manual_active_) {
            gamesir_manual_active_ = false;
            std_msgs::msg::Int8 ov;
            ov.data = 0;
            gamesir_override_pub_->publish(ov);
            if (publish) publishDriveOutput(out);
        }
        if (!authority() && film_auth_) { film_auth_ = 0; gimbal_->stopMove(); }
        if (ble_status_dirty_.exchange(false)) {
            publishBleDevicesStatus();
        }
    }

    void onGimbalCmd(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() < 6) return;

        const uint8_t  cmd_raw   = static_cast<uint8_t>(std::lround(msg->data[0]));
        const uint16_t seq       = static_cast<uint16_t>(std::lround(msg->data[1]));
        const float    pan       = msg->data[2];
        const float    tilt      = msg->data[3];
        const float    roll      = msg->data[4];
        const uint8_t  speed_pct = static_cast<uint8_t>(std::lround(msg->data[5]));
        const float    scale     = (speed_pct == 0) ? 0.75f
                                                    : std::clamp(static_cast<float>(speed_pct) / 100.0f, 0.1f, 1.0f);

        const auto cmd = static_cast<protocol::GimbalCmd>(cmd_raw);
        if (!authority() && cmd!=protocol::GimbalCmd::STOP && cmd!=protocol::GimbalCmd::TELEMETRY_REFRESH) return;
        const bool is_oneshot = (cmd != protocol::GimbalCmd::MOVE_VEL);

        const bool duplicate_oneshot =
            (cmd!=protocol::GimbalCmd::STOP && is_oneshot && has_last_oneshot_seq_ && seq == last_oneshot_seq_ && cmd_raw == last_oneshot_cmd_);

        if (!duplicate_oneshot) {
            switch (cmd) {
                case protocol::GimbalCmd::STOP:
                    gimbal_->stopMove();
                    break;
                case protocol::GimbalCmd::MOVE_VEL:
                    gimbal_->moveSmooth(pan, tilt, roll, scale, true);
                    break;
                case protocol::GimbalCmd::RECENTER:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Lenh RECENTER (seq=%u)", seq);
                    gimbal_->recenter();
                    break;
                case protocol::GimbalCmd::SLEEP:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Lenh SLEEP (seq=%u)", seq);
                    gimbal_->setSleep(true);
                    break;
                case protocol::GimbalCmd::WAKE:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Lenh WAKE (seq=%u)", seq);
                    gimbal_->setSleep(false);
                    break;
                case protocol::GimbalCmd::MOTOR_TOGGLE:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Lenh MOTOR_TOGGLE (seq=%u)", seq);
                    gimbal_->toggleMotor();
                    break;
                case protocol::GimbalCmd::CALIBRATE_ZERO:
                    if (gimbal_->calibrateZero()) {
                        RCLCPP_INFO(this->get_logger(), "[GIMBAL] Da dat moc 0 phan mem (seq=%u)", seq);
                    } else {
                        RCLCPP_WARN(this->get_logger(), "[GIMBAL] Chua co telemetry goc de dat moc 0!");
                    }
                    break;
                case protocol::GimbalCmd::CALIBRATE_CLEAR:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Da xoa moc 0 phan mem (seq=%u)", seq);
                    gimbal_->clearZero();
                    break;
                case protocol::GimbalCmd::TELEMETRY_REFRESH:
                    RCLCPP_INFO(this->get_logger(), "[GIMBAL] Lam moi telemetry (seq=%u)", seq);
                    gimbal_->refreshTelemetry();
                    break;
                case protocol::GimbalCmd::HW_CALIBRATE:
                    RCLCPP_WARN(this->get_logger(),
                                "[GIMBAL] HW_CALIBRATE (0x09) du phong: chua co ma lenh BLE Auto-Tune cho RS 3 Mini.");
                    break;
                default:
                    RCLCPP_WARN(this->get_logger(), "[GIMBAL] Ma lenh khong hop le: 0x%02X", cmd_raw);
                    return;
            }

            if (is_oneshot) {
                has_last_oneshot_seq_ = true;
                last_oneshot_seq_ = seq;
                last_oneshot_cmd_ = cmd_raw;
            }
        }

        gimbal_->recordAck(cmd_raw, seq);
        if (is_oneshot) publishGimbalTelemetry();
    }

    void publishGimbalTelemetry() {
        const auto snap = gimbal_->getTelemetrySnapshot();
        std_msgs::msg::UInt64MultiArray evidence;
        evidence.data={snap.sample_ms,snap.stable_ms};
        pose_pub_->publish(evidence);
        auto msg = std_msgs::msg::Float32MultiArray();
        msg.data = {
            static_cast<float>(snap.flags),
            static_cast<float>(snap.battery_pct),
            snap.pan_deg,
            snap.tilt_deg,
            snap.roll_deg,
            static_cast<float>(snap.last_cmd),
            static_cast<float>(snap.last_cmd_seq),
        };
        pub_gimbal_tele_->publish(msg);
    }

    void publishBleDevicesStatus() {
        bool emg = false;
        {
            std::lock_guard<std::mutex> lk(gamesir_mutex_);
            emg = gamesir_.isEmergency();
        }

        uint8_t adapter_flags = 0;
        std::vector<protocol::BleDeviceStatus> devices;
        ble_core_->getDevicesStatusSnapshot(emg, gimbal_->getBatteryPercent(), adapter_flags, devices);

        const uint8_t count = static_cast<uint8_t>(
            std::min<size_t>(devices.size(), protocol::MAX_BLE_DEVICES));
        auto msg = std_msgs::msg::UInt8MultiArray();
        msg.data.reserve(2 + count * 6);
        msg.data.push_back(adapter_flags);
        msg.data.push_back(count);
        for (uint8_t i = 0; i < count; ++i) {
            const auto& d = devices[i];
            msg.data.push_back(d.dev_id);
            msg.data.push_back(d.state);
            msg.data.push_back(d.flags);
            msg.data.push_back(static_cast<uint8_t>(d.rssi_dbm));
            msg.data.push_back(d.battery_pct);
            msg.data.push_back(d.err_code);
        }
        pub_ble_status_->publish(msg);
    }

    std::unique_ptr<ble::BleCore>                   ble_core_;
    std::unique_ptr<ble::dji_rs3_mini::GimbalDriver> gimbal_;
    ble::gamesir_t1d::GameSirDriver                  gamesir_;
    std::mutex gamesir_mutex_;

    uint8_t prev_dpad_ = 0;
    bool prev_gs_connected_ = false;
    std::atomic<bool> ble_status_dirty_{false};

    bool     has_last_oneshot_seq_ = false;
    uint16_t last_oneshot_seq_     = 0;
    uint8_t  last_oneshot_cmd_     = 0;

    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr pub_manual_cmd_;
    rclcpp::Publisher<std_msgs::msg::Int8>::SharedPtr              pub_mode_;
    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr pub_gimbal_tele_;
    rclcpp::Publisher<std_msgs::msg::UInt8MultiArray>::SharedPtr   pub_ble_status_;

    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr sub_gimbal_cmd_;
    rclcpp::Subscription<std_msgs::msg::String>::SharedPtr            sub_follow_status_;

    rclcpp::Client<std_srvs::srv::Trigger>::SharedPtr follow_start_cli_;
    rclcpp::Client<std_srvs::srv::Trigger>::SharedPtr follow_stop_cli_;

    rclcpp::TimerBase::SharedPtr control_timer_;
    rclcpp::TimerBase::SharedPtr gimbal_tele_timer_;
    rclcpp::TimerBase::SharedPtr ble_status_timer_;
};

int main(int argc, char** argv) {
    rclcpp::init(argc, argv);
    rclcpp::spin(std::make_shared<BleHubNode>());
    rclcpp::shutdown();
    return 0;
}
