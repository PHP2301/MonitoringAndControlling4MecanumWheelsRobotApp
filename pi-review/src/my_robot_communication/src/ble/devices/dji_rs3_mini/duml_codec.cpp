#include "my_robot_communication/ble/devices/dji_rs3_mini/duml_codec.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace my_robot_communication::ble::dji_rs3_mini {

namespace {

int32_t readSignedLE(const uint8_t* buf, size_t len) {
    if (len == 0) return 0;
    if (len == 1) return static_cast<int8_t>(buf[0]);
    if (len == 2) {
        uint16_t u = static_cast<uint16_t>(buf[0]) | (static_cast<uint16_t>(buf[1]) << 8);
        return static_cast<int16_t>(u);
    }
    if (len == 4) {
        uint32_t u = static_cast<uint32_t>(buf[0]) |
                     (static_cast<uint32_t>(buf[1]) << 8) |
                     (static_cast<uint32_t>(buf[2]) << 16) |
                     (static_cast<uint32_t>(buf[3]) << 24);
        return static_cast<int32_t>(u);
    }
    return 0;
}

bool anglesPlausible(int32_t tilt, int32_t roll, int32_t pan) {
    return std::abs(tilt) <= 3600 && std::abs(roll) <= 3600 && std::abs(pan) <= 3600;
}

bool decodeTlvPose(const uint8_t* payload, size_t len, bool require_pan, GimbalNotifyUpdate& out) {
    if (!payload || len < 4) return false;
    bool got_tilt = false, got_roll = false, got_pan = false;
    int32_t tilt = 0, roll = 0, pan = 0;

    size_t off = 1;
    while (off + 2 <= len) {
        const uint8_t tag  = payload[off];
        const uint8_t flen = payload[off + 1];
        off += 2;
        if (off + flen > len) return false;
        const int32_t val = readSignedLE(payload + off, flen);
        off += flen;

        if (tag == 0x22)      { tilt = val; got_tilt = true; }
        else if (tag == 0x23) { roll = val; got_roll = true; }
        else if (tag == 0x24) { pan  = val; got_pan  = true; }
    }

    if (!got_tilt) return false;
    if (require_pan && !got_pan) return false;
    if (!anglesPlausible(tilt, got_roll ? roll : 0, got_pan ? pan : 0)) return false;

    out.has_pose = true;
    out.has_roll = got_roll;
    out.has_pan  = got_pan;
    out.tilt_deg = static_cast<float>(tilt) / 10.0f;
    out.roll_deg = got_roll ? static_cast<float>(roll) / 10.0f : 0.0f;
    out.pan_deg  = got_pan  ? static_cast<float>(pan)  / 10.0f : 0.0f;
    return true;
}

} // namespace

uint16_t DumlCodec::msg_seq_ = 0x1700;

uint8_t DumlCodec::reflectByte(uint8_t b) {
    uint8_t res = 0;
    for (int i = 0; i < 8; ++i) {
        if ((b >> i) & 1) res |= static_cast<uint8_t>(1u << (7 - i));
    }
    return res;
}

uint16_t DumlCodec::reflectShort(uint16_t s) {
    uint16_t res = 0;
    for (int i = 0; i < 16; ++i) {
        if ((s >> i) & 1) res |= static_cast<uint16_t>(1u << (15 - i));
    }
    return res;
}

uint8_t DumlCodec::computeCrc8(const uint8_t* data, size_t length) {
    uint8_t crc = 0xEE;
    for (size_t i = 0; i < length; ++i) {
        crc ^= reflectByte(data[i]);
        for (int b = 0; b < 8; ++b) {
            if (crc & 0x80) crc = static_cast<uint8_t>(((crc << 1) ^ 0x31) & 0xFF);
            else            crc = static_cast<uint8_t>((crc << 1) & 0xFF);
        }
    }
    return reflectByte(crc);
}

uint16_t DumlCodec::computeCrc16(const uint8_t* data, size_t length) {
    uint16_t crc = 0x496C;
    for (size_t i = 0; i < length; ++i) {
        crc ^= static_cast<uint16_t>(reflectByte(data[i]) << 8);
        for (int b = 0; b < 8; ++b) {
            if (crc & 0x8000) crc = static_cast<uint16_t>(((crc << 1) ^ 0x1021) & 0xFFFF);
            else              crc = static_cast<uint16_t>((crc << 1) & 0xFFFF);
        }
    }
    return reflectShort(crc);
}

std::vector<uint8_t> DumlCodec::buildMessage(
    uint16_t target, uint8_t flags, uint8_t cmd_set, uint8_t cmd_id,
    const std::vector<uint8_t>& payload)
{
    const size_t total_len = 13 + payload.size();
    std::vector<uint8_t> buf(total_len, 0);

    buf[0] = 0x55;
    buf[1] = static_cast<uint8_t>(total_len & 0xFF);
    buf[2] = static_cast<uint8_t>(((total_len >> 8) & 0x03) | (1 << 2));
    buf[3] = computeCrc8(buf.data(), 3);

    buf[4] = static_cast<uint8_t>(target & 0xFF);
    buf[5] = static_cast<uint8_t>((target >> 8) & 0xFF);

    const uint16_t seq = msg_seq_++;
    buf[6] = static_cast<uint8_t>(seq & 0xFF);
    buf[7] = static_cast<uint8_t>((seq >> 8) & 0xFF);

    buf[8]  = flags;
    buf[9]  = cmd_set;
    buf[10] = cmd_id;

    if (!payload.empty()) {
        std::copy(payload.begin(), payload.end(), buf.begin() + 11);
    }

    const uint16_t crc16 = computeCrc16(buf.data(), total_len - 2);
    buf[total_len - 2] = static_cast<uint8_t>(crc16 & 0xFF);
    buf[total_len - 1] = static_cast<uint8_t>((crc16 >> 8) & 0xFF);
    return buf;
}

std::vector<uint8_t> DumlCodec::buildJoystickFrame(uint16_t pan, uint16_t roll, uint16_t tilt) {
    std::vector<uint8_t> payload(9, 0);
    payload[0] = static_cast<uint8_t>(tilt & 0xFF);
    payload[1] = static_cast<uint8_t>((tilt >> 8) & 0xFF);
    payload[2] = static_cast<uint8_t>(roll & 0xFF);
    payload[3] = static_cast<uint8_t>((roll >> 8) & 0xFF);
    payload[4] = static_cast<uint8_t>(pan & 0xFF);
    payload[5] = static_cast<uint8_t>((pan >> 8) & 0xFF);
    payload[8] = 0x02;
    return buildMessage(TARGET_APP_TO_GIMBAL, FLAG_REQUEST, 0x04, 0x01, payload);
}

std::vector<uint8_t> DumlCodec::buildNeutralFrame() {
    return buildJoystickFrame(MID_STICK, MID_STICK, MID_STICK);
}

std::vector<uint8_t> DumlCodec::buildVelocityMoveFrame(float pan, float tilt, float roll, float scale) {
    scale = std::clamp(scale, 0.1f, 1.0f);
    pan   = std::clamp(pan,  -1.0f, 1.0f);
    tilt  = std::clamp(tilt, -1.0f, 1.0f);
    roll  = std::clamp(roll, -1.0f, 1.0f);

    auto mapAxis = [scale](float v) -> uint16_t {
        if (std::abs(v) < 1e-3f) return MID_STICK;
        const float half_span = static_cast<float>(MAX_STICK - MID_STICK);
        const int raw = static_cast<int>(std::lround(static_cast<float>(MID_STICK) + v * scale * half_span));
        return static_cast<uint16_t>(std::clamp(raw, static_cast<int>(MIN_STICK), static_cast<int>(MAX_STICK)));
    };

    return buildJoystickFrame(mapAxis(pan), mapAxis(roll), mapAxis(tilt));
}

std::vector<uint8_t> DumlCodec::buildCenterFrame() {
    return buildMessage(TARGET_APP_TO_GIMBAL, FLAG_REQUEST, 0x04, 0x4C, {0xFE, 0x01});
}

std::vector<uint8_t> DumlCodec::buildSleepWakeFrame(bool sleep) {
    return buildMessage(TARGET_APP_TO_GIMBAL, 0x00, 0x04, 0x0F,
                        {0x23, 0x01, static_cast<uint8_t>(sleep ? 0x11 : 0x10)});
}

std::vector<uint8_t> DumlCodec::fromHex(const std::string& hex) {
    std::vector<uint8_t> out;
    out.reserve(hex.size() / 2);
    for (size_t i = 0; i + 1 < hex.size(); i += 2) {
        out.push_back(static_cast<uint8_t>(std::stoul(hex.substr(i, 2), nullptr, 16)));
    }
    return out;
}

std::vector<uint8_t> DumlCodec::buildHeartbeat12Frame() {
    static const std::vector<uint8_t> payload = fromHex("1051010000000c00005000f1036624c01d00001c");
    return buildMessage(TARGET_APP_TO_PARAMS, 0x00, 0x04, 0x12, payload);
}

std::vector<uint8_t> DumlCodec::buildStartContinuePushFrame() {
    return buildMessage(TARGET_APP_TO_GIMBAL, 0xC0, 0x04, 0x66, {0x00, 0x00, 0x00});
}

std::vector<std::vector<uint8_t>> DumlCodec::getSessionPrologueFrames() {
    std::vector<std::vector<uint8_t>> frames;
    const auto hb = buildHeartbeat12Frame();
    const char* hexes[] = {
        "550d0433020401004000014eff",
        "550d04330204020040000182e2",
        "550d04330227030040070e24d5",
        "550d0433022704004000010750",
        nullptr,
        "550e046602e50600400032118702",
        "550d043302040700400001d6c4",
        "550d043302e508004000011228",
        nullptr,
        "550d043302270a004007078119",
        nullptr,
        "5514046d02e50c00400071040004000002014583",
        "550e046602e50d0040003211a22f",
        nullptr,
    };
    for (const char* h : hexes) {
        frames.push_back(h ? fromHex(h) : hb);
    }
    frames.push_back(buildStartContinuePushFrame());
    return frames;
}

bool DumlCodec::parseNotification(const uint8_t* data, size_t len, GimbalNotifyUpdate& out) {
    out = GimbalNotifyUpdate{};
    if (!data || len < 13 || data[0] != 0x55) return false;

    const size_t frame_len = static_cast<size_t>(data[1]) | (static_cast<size_t>(data[2] & 0x03) << 8);
    if (frame_len < 13 || frame_len > len) return false;

    if (computeCrc8(data, 3) != data[3]) return false;
    const uint16_t expected_crc16 = static_cast<uint16_t>(data[frame_len - 2]) |
                                    (static_cast<uint16_t>(data[frame_len - 1]) << 8);
    if (computeCrc16(data, frame_len - 2) != expected_crc16) return false;

    const uint8_t  cmd_set     = data[9];
    const uint8_t  cmd_id      = data[10];
    const uint8_t* payload     = data + 11;
    const size_t   payload_len = frame_len - 13;

    if (cmd_set == 0x0D && cmd_id == 0x02 && payload_len >= 17) {
        const uint8_t pct = payload[payload_len - 1];
        if (pct <= 100) {
            out.has_battery = true;
            out.battery_pct = pct;
            return true;
        }
        return false;
    }

    if (cmd_set != 0x04) return false;

    if (cmd_id == 0x0F && payload_len >= 3 && payload[0] == 0x23 && payload[1] == 0x01) {
        if (payload[2] == 0x11 || payload[2] == 0x10) {
            out.has_motor_state = true;
            out.motor_awake = (payload[2] == 0x10);
            return true;
        }
        return false;
    }

    if (cmd_id == 0x27 && payload_len >= 5) {
        out.has_motor_state = true;
        out.motor_awake = ((payload[4] & 0x01) == 0);
        return true;
    }

    if (cmd_id == 0x66) {
        return decodeTlvPose(payload, payload_len, true, out);
    }

    if (cmd_id == 0x10 && payload_len >= 6) {
        return decodeTlvPose(payload, payload_len, false, out);
    }

    return false;
}

} // namespace my_robot_communication::ble::dji_rs3_mini
