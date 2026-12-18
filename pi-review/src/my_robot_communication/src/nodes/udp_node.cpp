#include "rclcpp/rclcpp.hpp"
#include "std_msgs/msg/float32_multi_array.hpp"
#include "std_msgs/msg/int8.hpp"
#include "std_msgs/msg/string.hpp"
#include "std_msgs/msg/u_int64_multi_array.hpp"
#include "std_msgs/msg/u_int8_multi_array.hpp"
#include <std_srvs/srv/trigger.hpp>

#include "my_robot_communication/protocol/film_lease.hpp"
#include "my_robot_communication/protocol/udp_protocol.hpp"

#include <arpa/inet.h>
#include <sys/socket.h>
#include <unistd.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstring>
#include <mutex>
#include <thread>
#include <vector>

using namespace std::chrono_literals;
using namespace my_robot_communication::protocol;

#define STX 0xAA
#define ETX 0x55
#define UDP_PORT 5001

// KÍCH THƯỚC GỬI LÊN APP (XE MECANUM): 20 SỐ FLOAT
// 1(STX) + 2(SEQ) + 80(20*4 byte) + 2(CRC) + 1(ETX) = 86 bytes
#pragma pack(push, 1)
struct RobotFrameTX {
    uint8_t  stx = STX;
    uint16_t seq = 0;
    float    data[20] = {0.0f};
    uint16_t crc = 0;
    uint8_t  etx = ETX;
};

// FRAME TELEMETRY RIÊNG CỦA GIMBAL (0x21): 24 BYTES
// [0]STX [1]0x21 [2..3]SEQ [4]FLAGS [5]BAT [6..17]PAN/TILT/ROLL [18]LAST_CMD [19..20]LAST_SEQ [21..22]CRC16 [23]ETX
struct GimbalTelemetryFrameTX {
    uint8_t  stx          = STX;
    uint8_t  frame_type   = FRAME_TYPE_GIMBAL_TELE;
    uint16_t seq          = 0;
    uint8_t  flags        = 0;
    uint8_t  battery_pct  = 0xFF;
    float    pan_deg      = 0.0f;
    float    tilt_deg     = 0.0f;
    float    roll_deg     = 0.0f;
    uint8_t  last_cmd     = 0;
    uint16_t last_cmd_seq = 0;
    uint16_t crc          = 0;
    uint8_t  etx          = ETX;
};
#pragma pack(pop)

static_assert(sizeof(RobotFrameTX) == 86, "RobotFrameTX must be 86 bytes");
static_assert(sizeof(GimbalTelemetryFrameTX) == GIMBAL_TELE_FRAME_LEN, "GimbalTelemetryFrameTX must be 24 bytes");

class UDPBridgeNode : public rclcpp::Node {
public:
    UDPBridgeNode()
        : Node("udp_bridge_node"),
          sock_fd_(-1),
          seq_count_(0),
          gimbal_seq_count_(0),
          ble_seq_count_(0)
    {
        manual_cmd_pub_        = this->create_publisher<std_msgs::msg::Float32MultiArray>("cmd_vel_manual", 10);
        lease_.hmac_secret     = this->declare_parameter<std::string>("film_hmac_secret", "");
        mode_pub_              = this->create_publisher<std_msgs::msg::Int8>("robot_mode", 10);
        gimbal_cmd_pub_        = this->create_publisher<std_msgs::msg::Float32MultiArray>(TOPIC_GIMBAL_CMD, 10);
        cinematic_mode_pub_    = this->create_publisher<std_msgs::msg::String>("cinematic/set_mode", 10);
        cinematic_framing_pub_ = this->create_publisher<std_msgs::msg::Float32MultiArray>("cinematic/set_framing", 10);

        telemetry_sub_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "telemetry_data", 10,
            std::bind(&UDPBridgeNode::telemetry_callback, this, std::placeholders::_1));

        gimbal_tele_sub_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            TOPIC_GIMBAL_TELEMETRY, 10,
            std::bind(&UDPBridgeNode::gimbal_telemetry_callback, this, std::placeholders::_1));

        ble_status_sub_ = this->create_subscription<std_msgs::msg::UInt8MultiArray>(
            TOPIC_BLE_DEV_STATUS, 10,
            std::bind(&UDPBridgeNode::ble_status_callback, this, std::placeholders::_1));

        cinematic_status_sub_ = this->create_subscription<std_msgs::msg::String>(
            "cinematic/status", 10,
            [this](const std_msgs::msg::String::SharedPtr msg) {
                std::lock_guard<std::mutex> lock(client_mutex_);
                const std::string& s = msg->data;
                if (s.rfind("SAFETY_STOP", 0) == 0) {
                    lease_.actual_mode = "SAFETY_STOP";
                    lease_.lidar.lidar_state = "SAFETY_STOP";
                } else if (s.rfind("TARGET_LOST", 0) == 0) {
                    lease_.actual_mode = "TARGET_LOST";
                } else if (s.rfind("ORBIT_360", 0) == 0) {
                    lease_.actual_mode = "ORBIT_360";
                } else if (s.rfind("GIMBAL_ONLY", 0) == 0) {
                    lease_.actual_mode = "GIMBAL_ONLY";
                } else if (s.rfind("FOLLOW", 0) == 0) {
                    lease_.actual_mode = "FOLLOW";
                } else if (s.rfind("IDLE", 0) == 0) {
                    lease_.actual_mode = "IDLE";
                }
                if (s.find("LIDAR_SLOW") != std::string::npos || s.find("YELLOW") != std::string::npos) {
                    lease_.lidar.lidar_state = "LIDAR_SLOW";
                }
            });

        target_state_sub_ = this->create_subscription<std_msgs::msg::Float32MultiArray>(
            "/perception/target_state", 10,
            [this](const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
                if (msg->data.size() < 14) return;
                std::lock_guard<std::mutex> lock(client_mutex_);
                const bool found = msg->data[0] > 0.5f;
                const bool dist_valid = (msg->data.size() >= 15)
                    ? (msg->data[14] > 0.5f)
                    : (found && msg->data[1] > 0.05f);
                const bool hard_stop = msg->data[11] > 0.5f;
                const float speed_scale = msg->data[10];
                lease_.lidar.person_found = found;
                lease_.lidar.distance_valid = dist_valid;
                lease_.lidar.distance_m = dist_valid ? msg->data[1] : 0.0f;
                lease_.lidar.distance_source = dist_valid ? "LIDAR" : (found ? "VISION" : "NONE");
                lease_.lidar.simulated = false;
                lease_.lidar.lidar_state = hard_stop
                    ? "SAFETY_STOP"
                    : (speed_scale < 0.90f ? "LIDAR_SLOW" : (dist_valid ? "OK" : "OFF"));
                lease_.lidar.updated_at = film::now();
            });

        gamesir_override_sub_ = this->create_subscription<std_msgs::msg::Int8>(
            "film/gamesir_override", 10,
            [this](const std_msgs::msg::Int8::SharedPtr msg) {
                std::lock_guard<std::mutex> lock(client_mutex_);
                const auto t = film::now();
                lease_.gamesir_override(t, msg->data == 1);
                enforce(t);
            });

        follow_start_cli_ = this->create_client<std_srvs::srv::Trigger>("follow/start");
        follow_stop_cli_  = this->create_client<std_srvs::srv::Trigger>("follow/stop");

        {
            std::lock_guard<std::mutex> rlock(ring_mutex_);
            ring_buffer_.resize(256);
        }

        authority_ = create_publisher<std_msgs::msg::Int8>("film/authority", 1);
        motor_ = create_subscription<std_msgs::msg::Float32MultiArray>("motor_speeds", 1,
            [this](std_msgs::msg::Float32MultiArray::SharedPtr msg) {
                std::lock_guard<std::mutex> lock(client_mutex_);
                lease_.motor(film::now(), msg->data);
            });
        pose_ = create_subscription<std_msgs::msg::UInt64MultiArray>("film/pose_window", 1,
            [this](std_msgs::msg::UInt64MultiArray::SharedPtr msg) {
                std::lock_guard<std::mutex> lock(client_mutex_);
                lease_.pose_ok = false;
                if (msg->data.size() != 2) return;
                lease_.pose_at = msg->data[0];
                lease_.pose_since = msg->data[1];
                lease_.pose_ok = lease_.pose_at > 0 && lease_.pose_at <= film::now();
            });
        watchdog_ = create_wall_timer(50ms, [this] {
            std::lock_guard<std::mutex> lock(client_mutex_);
            enforce(film::now());
        });
        start_udp_server();
        udp_thread_ = std::thread(&UDPBridgeNode::receive_and_process_udp, this);

        RCLCPP_INFO(this->get_logger(),
                    "Mecanum UDP Bridge Node Started on Port %d (Robot 47B/86B + Gimbal 0x20/0x21 + BLE 0x22 + Lease v1)",
                    UDP_PORT);
    }

    ~UDPBridgeNode() override {
        RCLCPP_INFO(this->get_logger(), "Shutting down UDP Node...");
        exit_ = true;
        if (sock_fd_ >= 0) {
            shutdown(sock_fd_, SHUT_RDWR);
            close(sock_fd_);
        }
        if (udp_thread_.joinable()) udp_thread_.join();
    }

private:
    uint16_t calculate_crc16(const uint8_t* data, uint16_t length) {
        uint16_t crc = 0xFFFF;
        for (uint16_t i = 0; i < length; ++i) {
            crc ^= data[i];
            for (uint8_t j = 0; j < 8; ++j) {
                if (crc & 1) {
                    crc >>= 1;
                    crc ^= 0xA001;
                } else {
                    crc >>= 1;
                }
            }
        }
        return crc;
    }

    struct Endpoint { sockaddr_in addr{}; film::Time seen = 0; };
    std::map<std::string, Endpoint> endpoints_;
    film::Lease lease_;
    std::atomic<bool> exit_{false};
    rclcpp::Publisher<std_msgs::msg::Int8>::SharedPtr authority_;
    rclcpp::Publisher<std_msgs::msg::String>::SharedPtr cinematic_mode_pub_;
    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr cinematic_framing_pub_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr motor_;
    rclcpp::Subscription<std_msgs::msg::UInt64MultiArray>::SharedPtr pose_;
    rclcpp::Subscription<std_msgs::msg::String>::SharedPtr cinematic_status_sub_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr target_state_sub_;
    rclcpp::Subscription<std_msgs::msg::Int8>::SharedPtr gamesir_override_sub_;
    rclcpp::TimerBase::SharedPtr watchdog_;
    uint16_t stop_seq_ = 0;

    void send_all(const void* bytes, size_t len) {
        for (const auto& kv : endpoints_) {
            const auto& addr = kv.second.addr;
            sendto(sock_fd_, bytes, len, MSG_DONTWAIT, reinterpret_cast<const sockaddr*>(&addr), sizeof(addr));
        }
    }

    void stop_drive() {
        lease_.manual_until = 0;
        lease_.follow = false;
        last_state_run_ = 1;
        std_msgs::msg::Int8 mode;
        mode.data = 1;
        mode_pub_->publish(mode);
        std_msgs::msg::Float32MultiArray cmd;
        cmd.data.assign(10, 0.f);
        manual_cmd_pub_->publish(cmd);
    }

    void publish_framing_preset(const std::string& preset) {
        std_msgs::msg::Float32MultiArray msg;
        float u = 0.50f;
        if (preset == "LEFT") u = 0.333f;
        else if (preset == "RIGHT") u = 0.667f;
        msg.data = {u, 0.45f};
        cinematic_framing_pub_->publish(msg);
        lease_.actual_framing = preset;
    }

    void enforce(film::Time t) {
        lease_.tick(t);
        for (auto it = endpoints_.begin(); it != endpoints_.end();) {
            if (t - it->second.seen > 10000) it = endpoints_.erase(it);
            else ++it;
        }
        if (lease_.stop_due) {
            stop_drive();
            std_msgs::msg::Float32MultiArray msg;
            msg.data = {0.f, static_cast<float>(++stop_seq_), 0.f, 0.f, 0.f, 0.f};
            gimbal_cmd_pub_->publish(msg);
            lease_.stop_due = false;
        } else if (lease_.manual_until && t >= lease_.manual_until) {
            stop_drive();
        }

        // Authority: 0 = stop/none, 1 = App manual lease, 2 = App cinematic auto, 3 = GameSir manual override
        std_msgs::msg::Int8 auth;
        if (lease_.emergency) {
            auth.data = 0;
        } else if (lease_.gamesir_active(t)) {
            auth.data = 3;
        } else if (lease_.owner.empty()) {
            auth.data = 0;
        } else {
            auth.data = lease_.follow ? 2 : 1;
        }
        authority_->publish(auth);

        if (lease_.mode_changed) {
            std_msgs::msg::String m;
            m.data = lease_.requested_mode;
            cinematic_mode_pub_->publish(m);
            lease_.mode_changed = false;
        }
        if (lease_.framing_changed) {
            publish_framing_preset(lease_.requested_framing);
            lease_.framing_changed = false;
        }
    }

    void start_udp_server() {
        sock_fd_ = socket(AF_INET, SOCK_DGRAM, 0);
        int opt = 1;
        setsockopt(sock_fd_, SOL_SOCKET, SO_REUSEADDR, &opt, sizeof(opt));

        sockaddr_in addr{};
        addr.sin_family = AF_INET;
        addr.sin_addr.s_addr = INADDR_ANY;
        addr.sin_port = htons(UDP_PORT);

        if (bind(sock_fd_, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) < 0) {
            RCLCPP_ERROR(this->get_logger(), "Bind UDP Socket that bai!");
        }
    }

    void receive_and_process_udp() {
        uint8_t recv_buf[1025];
        sockaddr_in temp_client_addr{};
        socklen_t addr_len = sizeof(temp_client_addr);

        while (!exit_ && rclcpp::ok()) {
            addr_len = sizeof(temp_client_addr);
            const ssize_t n = recvfrom(sock_fd_, recv_buf, sizeof(recv_buf), 0,
                                       reinterpret_cast<sockaddr*>(&temp_client_addr), &addr_len);
            if (n <= 0 || n > 1024 || exit_) continue;
            std::lock_guard<std::mutex> lock(client_mutex_);
            const auto t = film::now();
            const std::string peer = std::to_string(temp_client_addr.sin_addr.s_addr) + ":" +
                                     std::to_string(temp_client_addr.sin_port);
            auto remember = [&] {
                if (endpoints_.count(peer) || endpoints_.size() < 32)
                    endpoints_[peer] = {temp_client_addr, t};
            };
            auto reply = [&](const std::string& data) {
                if (data.empty()) return;
                sendto(sock_fd_, data.data(), data.size(), MSG_DONTWAIT,
                       reinterpret_cast<sockaddr*>(&temp_client_addr), sizeof(temp_client_addr));
            };

            lease_.tick(t);
            if (lease_.stop_due) enforce(t);

            // JSON Lease v1 / Mode / Framing side channel on UDP 5001
            if (recv_buf[0] == '{') {
                auto response = lease_.message(peer, std::string(reinterpret_cast<char*>(recv_buf), n), t);
                if (response.empty()) continue;
                remember();
                enforce(t);
                reply(response);
                if (response.find("\"ACK\"") != std::string::npos) reply(lease_.status(peer, t));
                continue;
            }

            // KỊCH BẢN 1 (5B): Request gửi lại frame telemetry xe bị thiếu (thread-safe ring_mutex_)
            if (n == 5 && recv_buf[0] == STX && recv_buf[1] == 0xFF && recv_buf[4] == ETX) {
                remember();
                const uint16_t req_seq = static_cast<uint16_t>(recv_buf[2] | (recv_buf[3] << 8));
                RobotFrameTX missing_frame{};
                bool found = false;
                {
                    std::lock_guard<std::mutex> rlock(ring_mutex_);
                    missing_frame = ring_buffer_[req_seq % 256];
                    found = (missing_frame.seq == req_seq);
                }
                if (found) {
                    sendto(sock_fd_, &missing_frame, sizeof(RobotFrameTX), MSG_DONTWAIT,
                           reinterpret_cast<sockaddr*>(&temp_client_addr), sizeof(temp_client_addr));
                }
                continue;
            }

            // KỊCH BẢN 2 (21B, FRAME_TYPE = 0x20): Gói điều khiển Gimbal từ App
            if (n == static_cast<ssize_t>(GIMBAL_CMD_FRAME_LEN) &&
                recv_buf[0] == STX &&
                recv_buf[1] == FRAME_TYPE_GIMBAL_CMD &&
                recv_buf[20] == ETX)
            {
                const uint16_t received_crc   = static_cast<uint16_t>(recv_buf[18] | (recv_buf[19] << 8));
                const uint16_t calculated_crc = calculate_crc16(recv_buf, 18);
                if (received_crc != calculated_crc) continue;

                remember();

                const uint16_t seq = static_cast<uint16_t>(recv_buf[2] | (recv_buf[3] << 8));
                const uint8_t  cmd = recv_buf[4];
                if (cmd > 9) continue;
                if (cmd != 0 && cmd != 8) {
                    if (!lease_.allowed(peer, t)) {
                        reply(lease_.reject_notice(peer, lease_.reject_reason(peer, t), t));
                        continue;
                    }
                    if (!lease_.clients.at(peer).gimbal.take(seq)) continue;
                }
                if (!cmd && lease_.allowed(peer, t)) lease_.clients.at(peer).gimbal.take(seq);
                float pan = 0.0f, tilt = 0.0f, roll = 0.0f;
                std::memcpy(&pan,  &recv_buf[5],  4);
                std::memcpy(&tilt, &recv_buf[9],  4);
                std::memcpy(&roll, &recv_buf[13], 4);
                const uint8_t speed_pct = recv_buf[17];
                if (cmd && (!std::isfinite(pan) || !std::isfinite(tilt) || !std::isfinite(roll))) continue;

                auto gimbal_msg = std_msgs::msg::Float32MultiArray();
                gimbal_msg.data = {
                    static_cast<float>(cmd),
                    static_cast<float>(seq),
                    pan,
                    tilt,
                    roll,
                    static_cast<float>(speed_pct),
                };
                gimbal_cmd_pub_->publish(gimbal_msg);
                continue;
            }

            // KỊCH BẢN 3 (47B): Gói điều khiển xe Mecanum từ App
            if (n == 47 && recv_buf[0] == STX && recv_buf[46] == ETX) {
                const uint16_t received_crc   = static_cast<uint16_t>(recv_buf[44] | (recv_buf[45] << 8));
                const uint16_t calculated_crc = calculate_crc16(recv_buf, 44);
                if (received_crc != calculated_crc) continue;

                remember();

                const uint8_t  state_run = recv_buf[3];
                const uint16_t drive_seq = static_cast<uint16_t>(recv_buf[1] | (recv_buf[2] << 8));
                if (state_run == 1 || state_run == 0x0E) {
                    if (lease_.allowed(peer, t)) lease_.clients.at(peer).drive.take(drive_seq);
                    if (lease_.requested_mode != "IDLE") {
                        lease_.requested_mode = "IDLE";
                        lease_.mode_changed = true;
                    }
                    stop_drive();
                    enforce(t);
                    continue;
                }
                if (!lease_.allowed(peer, t)) {
                    reply(lease_.reject_notice(peer, lease_.reject_reason(peer, t), t));
                    continue;
                }
                if (!lease_.clients.at(peer).drive.take(drive_seq)) continue;
                if ((state_run < 2 || state_run > 6) && state_run != 0x0D) continue;
                lease_.follow = (state_run == 0x0D);
                lease_.manual_until = lease_.follow ? 0 : t + 250;
                if (lease_.follow && lease_.requested_mode == "IDLE") {
                    lease_.requested_mode = "FOLLOW";
                    lease_.mode_changed = true;
                }
                enforce(t);

                if (state_run != last_state_run_) {
                    auto req = std::make_shared<std_srvs::srv::Trigger::Request>();
                    if (state_run == 0x0D) {
                        follow_start_cli_->async_send_request(req);
                    } else if (state_run == 0x0E || state_run == 0x01 || state_run == 0x02 || state_run == 0x03) {
                        if (last_state_run_ == 0x0D) {
                            follow_stop_cli_->async_send_request(req);
                        }
                    }
                    last_state_run_ = state_run;
                }

                if (state_run == 0x0D) {
                    continue;
                }

                float set_x, set_y, set_theta, set_vx, set_vy, set_w, set_w1, set_w2, set_w3, set_w4;
                std::memcpy(&set_x,     &recv_buf[4],  4);
                std::memcpy(&set_y,     &recv_buf[8],  4);
                std::memcpy(&set_theta, &recv_buf[12], 4);
                std::memcpy(&set_vx,    &recv_buf[16], 4);
                std::memcpy(&set_vy,    &recv_buf[20], 4);
                std::memcpy(&set_w,     &recv_buf[24], 4);
                std::memcpy(&set_w1,    &recv_buf[28], 4);
                std::memcpy(&set_w2,    &recv_buf[32], 4);
                std::memcpy(&set_w3,    &recv_buf[36], 4);
                std::memcpy(&set_w4,    &recv_buf[40], 4);

                auto mode_msg = std_msgs::msg::Int8();
                mode_msg.data = static_cast<int8_t>(state_run);
                mode_pub_->publish(mode_msg);

                auto cmd_msg = std_msgs::msg::Float32MultiArray();
                cmd_msg.data = {set_x, set_y, set_theta, set_vx, set_vy, set_w, set_w1, set_w2, set_w3, set_w4};
                manual_cmd_pub_->publish(cmd_msg);
            }
        }
    }

    // TX 1 (86B): Telemetry xe Mecanum (50Hz)
    void telemetry_callback(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        std::lock_guard<std::mutex> lock(client_mutex_);

        RobotFrameTX frame;
        frame.seq = seq_count_;

        const size_t copy_elements = std::min(static_cast<size_t>(20), msg->data.size());
        for (size_t i = 0; i < copy_elements; ++i) {
            frame.data[i] = msg->data[i];
        }

        frame.crc = calculate_crc16(reinterpret_cast<uint8_t*>(&frame), 83);
        {
            std::lock_guard<std::mutex> rlock(ring_mutex_);
            ring_buffer_[seq_count_ % 256] = frame;
        }

        send_all(&frame, sizeof(RobotFrameTX));
        seq_count_++;
    }

    // TX 2 (24B, FRAME_TYPE = 0x21): Telemetry riêng của Gimbal
    void gimbal_telemetry_callback(const std_msgs::msg::Float32MultiArray::SharedPtr msg) {
        if (msg->data.size() < 7) return;
        std::lock_guard<std::mutex> lock(client_mutex_);

        GimbalTelemetryFrameTX frame;
        frame.seq          = gimbal_seq_count_++;
        frame.flags        = static_cast<uint8_t>(std::lround(msg->data[0]));
        frame.battery_pct  = static_cast<uint8_t>(std::lround(msg->data[1]));
        frame.pan_deg      = msg->data[2];
        frame.tilt_deg     = msg->data[3];
        frame.roll_deg     = msg->data[4];
        frame.last_cmd     = static_cast<uint8_t>(std::lround(msg->data[5]));
        frame.last_cmd_seq = static_cast<uint16_t>(std::lround(msg->data[6]));
        frame.crc          = calculate_crc16(reinterpret_cast<uint8_t*>(&frame), 21);

        send_all(&frame, sizeof(GimbalTelemetryFrameTX));
    }

    // TX 3 (9 + 6*N bytes, FRAME_TYPE = 0x22): Trạng thái toàn bộ thiết bị BLE mở rộng
    void ble_status_callback(const std_msgs::msg::UInt8MultiArray::SharedPtr msg) {
        if (msg->data.size() < 2) return;
        std::lock_guard<std::mutex> lock(client_mutex_);

        const uint8_t adapter_flags = msg->data[0];
        lease_.last_ble = film::now();
        lease_.emergency = (adapter_flags & BLE_ADAPTER_EMERGENCY_STOP) != 0;
        enforce(lease_.last_ble);
        const uint8_t count = std::min<uint8_t>(msg->data[1], MAX_BLE_DEVICES);
        const size_t expected_payload = 2 + static_cast<size_t>(count) * 6;
        if (msg->data.size() < expected_payload) return;

        const size_t body_len  = 6 + static_cast<size_t>(count) * 6;
        const size_t total_len = body_len + 3; // +2 CRC16 +1 ETX

        std::vector<uint8_t> frame(total_len, 0);
        const uint16_t seq = ble_seq_count_++;

        frame[0] = STX;
        frame[1] = FRAME_TYPE_BLE_STATUS;
        frame[2] = static_cast<uint8_t>(seq & 0xFF);
        frame[3] = static_cast<uint8_t>((seq >> 8) & 0xFF);
        frame[4] = adapter_flags;
        frame[5] = count;

        if (count > 0) {
            std::memcpy(&frame[6], &msg->data[2], static_cast<size_t>(count) * 6);
        }

        const uint16_t crc = calculate_crc16(frame.data(), static_cast<uint16_t>(body_len));
        frame[body_len]     = static_cast<uint8_t>(crc & 0xFF);
        frame[body_len + 1] = static_cast<uint8_t>((crc >> 8) & 0xFF);
        frame[body_len + 2] = ETX;

        send_all(frame.data(), frame.size());
    }

    int sock_fd_;
    std::mutex client_mutex_;
    std::mutex ring_mutex_;

    uint16_t seq_count_;
    uint16_t gimbal_seq_count_;
    uint16_t ble_seq_count_;
    uint8_t  last_state_run_ = 0x01;

    std::vector<RobotFrameTX> ring_buffer_;
    std::thread udp_thread_;

    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr manual_cmd_pub_;
    rclcpp::Publisher<std_msgs::msg::Int8>::SharedPtr              mode_pub_;
    rclcpp::Publisher<std_msgs::msg::Float32MultiArray>::SharedPtr gimbal_cmd_pub_;

    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr telemetry_sub_;
    rclcpp::Subscription<std_msgs::msg::Float32MultiArray>::SharedPtr gimbal_tele_sub_;
    rclcpp::Subscription<std_msgs::msg::UInt8MultiArray>::SharedPtr   ble_status_sub_;

    rclcpp::Client<std_srvs::srv::Trigger>::SharedPtr follow_start_cli_;
    rclcpp::Client<std_srvs::srv::Trigger>::SharedPtr follow_stop_cli_;
};

int main(int argc, char* argv[]) {
    rclcpp::init(argc, argv);
    rclcpp::spin(std::make_shared<UDPBridgeNode>());
    rclcpp::shutdown();
    return 0;
}
