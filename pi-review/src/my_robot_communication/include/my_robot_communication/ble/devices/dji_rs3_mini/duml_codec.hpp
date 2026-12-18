#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace my_robot_communication::ble::dji_rs3_mini {

struct GimbalNotifyUpdate {
    bool    has_pose        = false;
    bool    has_roll = false;
    bool    has_pan         = false;
    float   pan_deg         = 0.0f;
    float   tilt_deg        = 0.0f;
    float   roll_deg        = 0.0f;
    bool    has_battery     = false;
    uint8_t battery_pct     = 0xFF;
    bool    has_motor_state = false;
    bool    motor_awake     = true;
};

class DumlCodec {
public:
    static constexpr uint16_t TARGET_APP_TO_GIMBAL = 0x0402;
    static constexpr uint16_t TARGET_APP_TO_PARAMS = 0xE502;
    static constexpr uint8_t  FLAG_REQUEST         = 0x40;
    static constexpr uint16_t MID_STICK            = 1024;
    static constexpr uint16_t MIN_STICK            = 360;
    static constexpr uint16_t MAX_STICK            = 1688;

    static uint8_t  computeCrc8(const uint8_t* data, size_t length);
    static uint16_t computeCrc16(const uint8_t* data, size_t length);

    static std::vector<uint8_t> buildMessage(
        uint16_t target, uint8_t flags, uint8_t cmd_set, uint8_t cmd_id,
        const std::vector<uint8_t>& payload);

    static std::vector<uint8_t> buildJoystickFrame(
        uint16_t pan = MID_STICK, uint16_t roll = MID_STICK, uint16_t tilt = MID_STICK);

    static std::vector<uint8_t> buildNeutralFrame();

    // Smooth 3-axis velocity frame: pan, tilt, roll in [-1.0 .. +1.0], scale in [0.1 .. 1.0]
    static std::vector<uint8_t> buildVelocityMoveFrame(
        float pan, float tilt, float roll, float scale = 0.75f);

    static std::vector<uint8_t> buildCenterFrame();
    static std::vector<uint8_t> buildSleepWakeFrame(bool sleep);
    static std::vector<uint8_t> buildHeartbeat12Frame();
    static std::vector<uint8_t> buildStartContinuePushFrame();
    static std::vector<std::vector<uint8_t>> getSessionPrologueFrames();

    // Parse inbound DUML notification from RS 3 Mini (characteristic fff4)
    static bool parseNotification(const uint8_t* data, size_t len, GimbalNotifyUpdate& out);

    static std::vector<uint8_t> fromHex(const std::string& hex);

private:
    static uint16_t msg_seq_;
    static uint8_t  reflectByte(uint8_t b);
    static uint16_t reflectShort(uint16_t s);
};

} // namespace my_robot_communication::ble::dji_rs3_mini
