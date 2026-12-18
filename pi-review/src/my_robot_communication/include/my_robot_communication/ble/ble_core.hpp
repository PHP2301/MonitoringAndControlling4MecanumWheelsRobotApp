#pragma once

#include "my_robot_communication/protocol/udp_protocol.hpp"

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <string>
#include <thread>
#include <vector>

namespace my_robot_communication::ble {

using RawNotifyCallback    = std::function<void(const uint8_t* data, size_t len)>;
using SimpleEventCallback  = std::function<void()>;

// Tầng lõi BlueZ D-Bus dùng chung cho mọi thiết bị BLE trên chip hci0
class BleCore {
public:
    explicit BleCore(const std::string& gimbal_suffix = "");
    ~BleCore();

    bool start();
    void stop();

    bool isGameSirConnected() const { return gamesir_connected_.load(); }
    bool isGimbalConnected()  const { return gimbal_connected_.load(); }

    void registerGameSirNotifyCallback(RawNotifyCallback cb)   { gamesir_notify_cb_ = std::move(cb); }
    void registerGimbalNotifyCallback(RawNotifyCallback cb)    { gimbal_notify_cb_  = std::move(cb); }
    void registerGimbalConnectedCallback(SimpleEventCallback cb) { gimbal_connected_cb_ = std::move(cb); }
    void registerStateChangeCallback(SimpleEventCallback cb)   { state_change_cb_   = std::move(cb); }

    // Ghi dữ liệu bất đồng bộ xuống characteristic fff5 của Gimbal DJI RS 3 Mini
    bool writeGimbalRawAsync(const std::vector<uint8_t>& frame);

    // Xuất danh sách trạng thái tất cả thiết bị BLE (dễ mở rộng thêm DEV_ID mới)
    void getDevicesStatusSnapshot(
        bool emergency_stop,
        uint8_t gimbal_battery_pct,
        uint8_t& out_adapter_flags,
        std::vector<protocol::BleDeviceStatus>& out_devices) const;

private:
    std::string gimbal_suffix_;
    std::atomic<bool> running_{false};
    std::atomic<bool> adapter_up_{false};
    std::atomic<bool> scanning_{false};

    std::atomic<bool>   gamesir_connected_{false};
    std::atomic<bool>   gamesir_connecting_{false};
    std::atomic<int8_t> gamesir_rssi_{0};

    std::atomic<bool>   gimbal_connected_{false};
    std::atomic<bool>   gimbal_connecting_{false};
    std::atomic<int8_t> gimbal_rssi_{0};

    RawNotifyCallback   gamesir_notify_cb_;
    RawNotifyCallback   gimbal_notify_cb_;
    SimpleEventCallback gimbal_connected_cb_;
    SimpleEventCallback state_change_cb_;

    std::thread mainloop_thread_;
    std::thread conn_thread_;

    struct Impl;
    std::unique_ptr<Impl> pimpl_;

    void notifyStateChange();
};

} // namespace my_robot_communication::ble
