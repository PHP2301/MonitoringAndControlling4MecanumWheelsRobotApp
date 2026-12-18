#pragma once

#include <cstddef>
#include <cstdint>

namespace my_robot_communication::protocol {

// =========================================================================
// GIAO THỨC UDP CỔNG 5001 (DÙNG CHUNG STX=0xAA, ETX=0x55, CRC16 MODBUS)
// =========================================================================
constexpr uint8_t FRAME_STX = 0xAA;
constexpr uint8_t FRAME_ETX = 0x55;

// Frame Types trên cổng 5001
constexpr uint8_t FRAME_TYPE_GIMBAL_CMD  = 0x20; // App -> Pi (21 bytes)
constexpr uint8_t FRAME_TYPE_GIMBAL_TELE = 0x21; // Pi -> App (24 bytes)
constexpr uint8_t FRAME_TYPE_BLE_STATUS  = 0x22; // Pi -> App (9 + 6*N bytes)

constexpr size_t  GIMBAL_CMD_FRAME_LEN   = 21;
constexpr size_t  GIMBAL_TELE_FRAME_LEN  = 24;
constexpr uint8_t MAX_BLE_DEVICES        = 12;

// Mã lệnh GIMBAL_CMD (byte [4] của frame 0x20)
enum class GimbalCmd : uint8_t {
    STOP              = 0x00,
    MOVE_VEL          = 0x01,
    RECENTER          = 0x02,
    SLEEP             = 0x03,
    WAKE              = 0x04,
    MOTOR_TOGGLE      = 0x05,
    CALIBRATE_ZERO    = 0x06,
    CALIBRATE_CLEAR   = 0x07,
    TELEMETRY_REFRESH = 0x08,
    HW_CALIBRATE      = 0x09, // Dự phòng cho Auto-Tune/IMU Calibrate phần cứng
};

// Bitmask GIMBAL_FLAGS (byte [4] của frame 0x21)
constexpr uint8_t GIMBAL_FLAG_MOTOR_AWAKE     = (1u << 0);
constexpr uint8_t GIMBAL_FLAG_MOVING          = (1u << 1);
constexpr uint8_t GIMBAL_FLAG_REF_ZERO_SET    = (1u << 2);
constexpr uint8_t GIMBAL_FLAG_TELEMETRY_VALID = (1u << 3);

// Bitmask ADAPTER_FLAGS (byte [4] của frame 0x22)
constexpr uint8_t BLE_ADAPTER_HCI_UP          = (1u << 0);
constexpr uint8_t BLE_ADAPTER_SCANNING        = (1u << 1);
constexpr uint8_t BLE_ADAPTER_EMERGENCY_STOP  = (1u << 2);

// Định danh thiết bị BLE (thêm 0x03..0xFE sau này không cần sửa udp_node/App parser)
enum class BleDeviceId : uint8_t {
    GAMESIR_T1D  = 0x01,
    DJI_RS3_MINI = 0x02,
};

enum class BleDeviceState : uint8_t {
    DISCONNECTED = 0,
    CONNECTING   = 1,
    CONNECTED    = 2,
    ERROR        = 3,
};

constexpr uint8_t BLE_DEV_FLAG_READY  = (1u << 0);
constexpr uint8_t BLE_DEV_FLAG_ACTIVE = (1u << 1);

// Tên các ROS 2 topic nội bộ giữa udp_node và ble_hub_node
constexpr const char* TOPIC_GIMBAL_CMD       = "gimbal/cmd";
constexpr const char* TOPIC_GIMBAL_TELEMETRY = "gimbal/telemetry";
constexpr const char* TOPIC_BLE_DEV_STATUS   = "ble/devices_status";

struct BleDeviceStatus {
    uint8_t dev_id      = 0;
    uint8_t state       = 0;
    uint8_t flags       = 0;
    int8_t  rssi_dbm    = 0;
    uint8_t battery_pct = 0xFF;
    uint8_t err_code    = 0;
};

struct GimbalTelemetrySnapshot {
    uint64_t sample_ms=0, stable_ms=0;
    uint8_t  flags        = 0;
    uint8_t  battery_pct  = 0xFF;
    float    pan_deg      = 0.0f;
    float    tilt_deg     = 0.0f;
    float    roll_deg     = 0.0f;
    uint8_t  last_cmd     = 0;
    uint16_t last_cmd_seq = 0;
};

} // namespace my_robot_communication::protocol
