#pragma once
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <iomanip>
#include <map>
#include <sstream>
#include <string>
#include <vector>

namespace film {
using Time = int64_t;
inline Time now() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
        std::chrono::steady_clock::now().time_since_epoch()).count();
}

struct Sequence {
    bool seen = false;
    uint16_t last = 0;
    bool take(uint16_t seq) {
        const uint16_t delta = static_cast<uint16_t>(seq - last);
        if (seen && (!delta || delta >= 32768)) return false;
        seen = true;
        last = seq;
        return true;
    }
};

struct StopWindow {
    Time first = 0, last = 0;
    unsigned count = 0;
    void sample(Time t, bool ok) {
        if (!ok || t <= last || t - last > 300) *this = {};
        if (!ok) return;
        if (!count++) first = t;
        last = t;
    }
    bool ready(Time t) const {
        return count >= 3 && last - first >= 500 && last <= t && t - last <= 300;
    }
};

struct LidarSummary {
    bool person_found = false;
    bool distance_valid = false;
    float distance_m = 0.0f;
    std::string distance_source = "NONE"; // NONE | LIDAR | VISION | SIM
    std::string lidar_state = "OFF";      // OFF | OK | LIDAR_SLOW | SAFETY_STOP | STALE
    bool simulated = false;
    Time updated_at = 0;
};

struct Client {
    std::string device, session, role;
    Time seen = 0;
    Time last_reject_sent = 0;
    Sequence drive, gimbal;
    std::map<std::string, std::string> replies;
};

inline bool valid(const std::string& s) {
    return !s.empty() && s.size() <= 80 &&
        s.find_first_not_of("0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ-_") == std::string::npos;
}

inline std::string json_safe(const std::string& s) {
    std::string out;
    out.reserve(s.size());
    for (char c : s) {
        if (c == '"' || c == '\\' || static_cast<unsigned char>(c) < 0x20) out.push_back(' ');
        else out.push_back(c);
    }
    return out;
}

inline bool valid_mode(const std::string& m) {
    return m == "IDLE" || m == "GIMBAL_ONLY" || m == "FOLLOW" || m == "ORBIT_360";
}

inline bool valid_framing(const std::string& f) {
    return f == "CENTER" || f == "LEFT" || f == "RIGHT";
}

// Header-only standard SHA-256 & HMAC-SHA256 (NET09 optional session authentication, zero external deps)
inline std::array<uint8_t, 32> sha256(const uint8_t* data, size_t len) {
    static constexpr uint32_t K[64] = {
        0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
        0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
        0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
        0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
        0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
        0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
        0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
        0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2
    };
    auto rotr = [](uint32_t x, uint32_t n) { return (x >> n) | (x << (32 - n)); };
    uint32_t h[8] = {
        0x6a09e667,0xbb67ae85,0x3c6ef372,0xa54ff53a,
        0x510e527f,0x9b05688c,0x1f83d9ab,0x5be0cd19
    };
    std::vector<uint8_t> buf(data, data + len);
    buf.push_back(0x80);
    while ((buf.size() % 64) != 56) buf.push_back(0);
    const uint64_t bit_len = static_cast<uint64_t>(len) * 8ULL;
    for (int i = 7; i >= 0; --i) buf.push_back(static_cast<uint8_t>((bit_len >> (i * 8)) & 0xFF));

    for (size_t chunk = 0; chunk < buf.size(); chunk += 64) {
        uint32_t w[64];
        for (int i = 0; i < 16; ++i) {
            w[i] = (static_cast<uint32_t>(buf[chunk + i * 4]) << 24) |
                   (static_cast<uint32_t>(buf[chunk + i * 4 + 1]) << 16) |
                   (static_cast<uint32_t>(buf[chunk + i * 4 + 2]) << 8) |
                   (static_cast<uint32_t>(buf[chunk + i * 4 + 3]));
        }
        for (int i = 16; i < 64; ++i) {
            uint32_t s0 = rotr(w[i - 15], 7) ^ rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint32_t s1 = rotr(w[i - 2], 17) ^ rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint32_t a=h[0], b=h[1], c=h[2], d=h[3], e=h[4], f=h[5], g=h[6], hh=h[7];
        for (int i = 0; i < 64; ++i) {
            uint32_t S1 = rotr(e, 6) ^ rotr(e, 11) ^ rotr(e, 25);
            uint32_t ch = (e & f) ^ ((~e) & g);
            uint32_t t1 = hh + S1 + ch + K[i] + w[i];
            uint32_t S0 = rotr(a, 2) ^ rotr(a, 13) ^ rotr(a, 22);
            uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
            uint32_t t2 = S0 + maj;
            hh = g; g = f; f = e; e = d + t1;
            d = c; c = b; b = a; a = t1 + t2;
        }
        h[0]+=a; h[1]+=b; h[2]+=c; h[3]+=d; h[4]+=e; h[5]+=f; h[6]+=g; h[7]+=hh;
    }
    std::array<uint8_t, 32> out{};
    for (int i = 0; i < 8; ++i) {
        out[i*4]   = static_cast<uint8_t>((h[i] >> 24) & 0xFF);
        out[i*4+1] = static_cast<uint8_t>((h[i] >> 16) & 0xFF);
        out[i*4+2] = static_cast<uint8_t>((h[i] >> 8) & 0xFF);
        out[i*4+3] = static_cast<uint8_t>(h[i] & 0xFF);
    }
    return out;
}

inline std::string hmac_sha256_hex16(const std::string& key, const std::string& msg) {
    uint8_t kblock[64]{};
    if (key.size() > 64) {
        auto kh = sha256(reinterpret_cast<const uint8_t*>(key.data()), key.size());
        std::copy(kh.begin(), kh.end(), kblock);
    } else {
        std::copy(key.begin(), key.end(), kblock);
    }
    std::vector<uint8_t> ipad(64 + msg.size()), opad(64 + 32);
    for (int i = 0; i < 64; ++i) {
        ipad[i] = kblock[i] ^ 0x36;
        opad[i] = kblock[i] ^ 0x5c;
    }
    std::copy(msg.begin(), msg.end(), ipad.begin() + 64);
    auto inner = sha256(ipad.data(), ipad.size());
    std::copy(inner.begin(), inner.end(), opad.begin() + 64);
    auto mac = sha256(opad.data(), opad.size());
    static const char* hex = "0123456789abcdef";
    std::string out(16, '0');
    for (int i = 0; i < 8; ++i) {
        out[i*2]   = hex[(mac[i] >> 4) & 0xF];
        out[i*2+1] = hex[mac[i] & 0xF];
    }
    return out;
}

inline bool constant_time_eq(const std::string& a, const std::string& b) {
    if (a.size() != b.size()) return false;
    uint8_t diff = 0;
    for (size_t i = 0; i < a.size(); ++i) diff |= static_cast<uint8_t>(a[i] ^ b[i]);
    return diff == 0;
}

// Caller serializes all access, including sensor callbacks and command dispatch.
struct Lease {
    std::map<std::string, Client> clients;
    std::string hmac_secret; // Optional NET09 shared secret; empty = backward-compatible open LAN
    std::string owner, target, target_session, reason = "Waiting for stop feedback";
    std::string requested_mode = "IDLE", actual_mode = "IDLE";
    std::string requested_framing = "CENTER", actual_framing = "CENTER";
    Time until = 0, reserved = 0, barrier = 0, manual_until = 0, last_ble = 0, gamesir_override_until = 0;
    bool emergency = true, stop_due = false, follow = false;
    bool mode_changed = false, framing_changed = false;
    uint64_t status_seq = 0;
    StopWindow wheels;
    Time pose_at = 0, pose_since = 0;
    bool pose_ok = false;
    LidarSummary lidar;

    void revoke(Time t, const std::string& why) {
        owner.clear();
        target.clear();
        target_session.clear();
        until = manual_until = 0;
        follow = false;
        stop_due = true;
        if (requested_mode != "IDLE") {
            requested_mode = "IDLE";
            mode_changed = true;
        }
        barrier = t;
        wheels = {};
        pose_ok = false;
        reason = why;
    }

    void gamesir_override(Time t, bool active) {
        if (active && !emergency) {
            gamesir_override_until = t + 400;
            if (follow || requested_mode != "IDLE") {
                follow = false;
                requested_mode = "IDLE";
                mode_changed = true;
                reason = "GameSir manual override";
            }
        } else if (!active) {
            gamesir_override_until = 0;
        }
    }

    bool gamesir_active(Time t) const {
        return !emergency && gamesir_override_until > 0 && t < gamesir_override_until;
    }

    void motor(Time t, const std::vector<float>& w) {
        bool ok = w.size() >= 4;
        for (size_t i = 0; ok && i < 4; i++) ok = std::isfinite(w[i]) && std::abs(w[i]) <= 0.02f;
        wheels.sample(t, ok);
    }

    bool stationary(Time t) const {
        return pose_ok && pose_since > 0 && pose_at <= t && t - pose_at <= 400 &&
            pose_at - std::max(pose_since, barrier) >= 500;
    }

    void tick(Time t) {
        if (!owner.empty() && (t >= until || emergency || t - last_ble > 2200))
            revoke(t, "Lease expired or BLE safety stop");
        if (emergency) gamesir_override_until = 0;
        if (t >= reserved) target.clear();
        for (auto i = clients.begin(); i != clients.end();) {
            if (t - i->second.seen > 10000 && i->first != owner) i = clients.erase(i);
            else ++i;
        }
    }

    bool allowed(const std::string& peer, Time t) const {
        return !owner.empty() && peer == owner && t < until && !emergency &&
               t - last_ble <= 2200 && !gamesir_active(t);
    }

    std::string reject_reason(const std::string& peer, Time t) const {
        if (emergency) return "E-Stop active";
        if (t - last_ble > 2200) return "BLE safety telemetry stale";
        if (gamesir_active(t)) return "GameSir manual priority active";
        if (!clients.count(peer)) return "Unregistered session (heartbeat required)";
        const auto& c = clients.at(peer);
        if (c.role == "CAMERA") return "Camera role is read-only";
        if (c.role == "OBSERVER") return "Observer role cannot drive";
        if (owner.empty()) return "No active operator lease";
        if (owner != peer) return "Lease held by another operator";
        if (t >= until) return "Operator lease expired";
        return "Not authorized";
    }

    std::string reject_notice(const std::string& peer, const std::string& why, Time t) {
        std::string sess;
        if (clients.count(peer)) {
            auto& c = clients.at(peer);
            if (c.last_reject_sent > 0 && t - c.last_reject_sent < 250) return {};
            c.last_reject_sent = t;
            sess = c.session;
        }
        std::ostringstream s;
        s << "{\"film\":1,\"op\":\"REJECT\",\"session\":\"" << json_safe(sess)
          << "\",\"reason\":\"" << json_safe(why) << "\"}";
        return s.str();
    }

    std::string status(const std::string& peer, Time t) {
        if (!clients.count(peer)) return {};
        Client empty;
        const auto& holder = owner.empty() ? empty : clients.at(owner);
        const bool lidar_fresh = (lidar.updated_at > 0 && t - lidar.updated_at <= 1500);
        const bool dist_valid = lidar_fresh && lidar.distance_valid && std::isfinite(lidar.distance_m);
        const float dist_m = dist_valid ? lidar.distance_m : 0.0f;
        const std::string lidar_state = lidar_fresh
            ? lidar.lidar_state
            : (lidar.updated_at > 0 ? "STALE" : "OFF");

        std::ostringstream s;
        s << "{\"film\":1,\"op\":\"STATUS\",\"session\":\"" << clients.at(peer).session
          << "\",\"seq\":" << ++status_seq
          << ",\"owner\":\"" << holder.device
          << "\",\"owner_session\":\"" << holder.session
          << "\",\"ttl_ms\":" << std::max<Time>(0, until - t)
          << ",\"vehicle_stopped\":" << (wheels.ready(t) ? "true" : "false")
          << ",\"gimbal_stopped\":" << (stationary(t) ? "true" : "false")
          << ",\"mode\":\"" << json_safe(actual_mode)
          << "\",\"requested_mode\":\"" << json_safe(requested_mode)
          << "\",\"framing\":\"" << json_safe(actual_framing)
          << "\",\"requested_framing\":\"" << json_safe(requested_framing)
          << "\",\"gamesir_override\":" << (gamesir_active(t) ? "true" : "false")
          << ",\"person_found\":" << ((lidar_fresh && lidar.person_found) ? "true" : "false")
          << ",\"distance_valid\":" << (dist_valid ? "true" : "false")
          << ",\"distance_m\":" << std::fixed << std::setprecision(2) << dist_m
          << ",\"distance_source\":\"" << json_safe(lidar_fresh ? lidar.distance_source : "NONE")
          << "\",\"lidar_state\":\"" << json_safe(lidar_state)
          << "\",\"lidar_simulated\":" << ((lidar_fresh && lidar.simulated) ? "true" : "false")
          << ",\"reason\":\"" << json_safe(reason) << "\"}";
        return s.str();
    }

    std::string message(const std::string& peer, const std::string& wire, Time t) {
        tick(t);
        if (peer.empty() || wire.size() > 1024 || wire.empty() || wire[0] != '{') return {};
        // Flat JSON object parser (zero external JSON deps). Reject duplicates, nesting and escapes.
        size_t i = 1;
        auto ws = [&] {
            while (i < wire.size() && (wire[i] == ' ' || wire[i] == '\t' ||
                                       wire[i] == '\r' || wire[i] == '\n')) ++i;
        };
        auto take = [&](char ch) {
            ws();
            if (i >= wire.size() || wire[i] != ch) return false;
            ++i;
            return true;
        };
        auto token = [&](std::string& out) {
            if (!take('"')) return false;
            auto end = wire.find('"', i);
            if (end == std::string::npos || end - i > 80) return false;
            out = wire.substr(i, end - i);
            i = end + 1;
            return out.empty() || valid(out);
        };
        std::map<std::string, std::string> fields;
        do {
            std::string k, v;
            if (!token(k) || k.empty() || fields.count(k) || !take(':')) return {};
            if (k == "film") {
                if (!take('1')) return {};
                v = "1";
            } else if (!token(v)) return {};
            fields.emplace(k, v);
        } while (take(','));
        if (!take('}')) return {};
        ws();
        if (i != wire.size()) return {};

        auto field = [&](const char* key) { return fields[key]; };
        auto device = field("device"), session = field("session"), role = field("role");
        auto op = field("op"), id = field("id"), value = field("value"), mac = field("mac");
        if (field("film") != "1" || !valid(device) || !valid(session)) return {};
        if (!hmac_secret.empty()) {
            const std::string canon = device + "|" + session + "|" + role + "|" + op + "|" + id + "|" + value;
            const std::string expected = hmac_sha256_hex16(hmac_secret, canon);
            if (!constant_time_eq(mac, expected)) return {};
        }

        if (op == "HEARTBEAT") {
            if (role != "CAMERA" && role != "OBSERVER" && role != "OPERATOR") return {};
            if (!clients.count(peer) && clients.size() >= 32) return {};
            auto& c = clients[peer];
            if (c.session != session || c.device != device) {
                if (owner == peer) revoke(t, "Session changed");
                c = {};
                c.device = device;
                c.session = session;
            }
            c.seen = t;
            c.role = role;
            if (owner == peer && role == "CAMERA") revoke(t, "Camera only");
            if (owner == peer && role == "OPERATOR") until = t + 1500;
            return status(peer, t);
        }

        if (!clients.count(peer) || !valid(id)) return {};
        auto& c = clients.at(peer);
        if (c.session != session || c.device != device) return {};
        if (c.replies.count(id)) return c.replies.at(id);

        auto ack = [&](bool accepted, const std::string& why) {
            std::string reply = "{\"film\":1,\"op\":\"ACK\",\"session\":\"" + session +
                "\",\"id\":\"" + id + "\",\"accepted\":" + (accepted ? "true" : "false") +
                ",\"reason\":\"" + json_safe(why) + "\"}";
            if (c.replies.size() >= 256) c.replies.erase(c.replies.begin());
            c.replies[id] = reply;
            return reply;
        };

        if (c.role == "CAMERA" || t - c.seen >= 1500) return ack(false, "Observer heartbeat required");
        if (op == "REQUEST") {
            if (!owner.empty()) return ack(false, "Busy");
            if (!target.empty() && (target != peer || target_session != session)) return ack(false, "Reserved");
            if (emergency || t - last_ble > 2200 || stop_due || !wheels.ready(t) || !stationary(t))
                return ack(false, "Check BLE, wheel and gimbal stop feedback");
            owner = peer;
            until = t + 1500;
            target.clear();
            reason.clear();
            return ack(true, "Granted");
        }
        if (!allowed(peer, t)) return ack(false, reject_reason(peer, t));
        if (op == "RELEASE") {
            revoke(t, "Released");
            return ack(true, reason);
        }
        if (op == "TRANSFER") {
            std::string next;
            for (const auto& item : clients) {
                const auto& other = item.second;
                if (other.device == value && other.role == "OBSERVER" && t - other.seen < 1500) {
                    if (!next.empty()) return ack(false, "Ambiguous target");
                    next = item.first;
                }
            }
            if (next.empty() || value == device) return ack(false, "Unknown target");
            revoke(t, "Waiting for stop and recipient request");
            target = next;
            target_session = clients.at(next).session;
            reserved = t + 10000;
            return ack(true, reason);
        }
        if (op == "MODE") {
            if (!valid_mode(value)) return ack(false, "Invalid mode");
            requested_mode = value;
            follow = (value != "IDLE");
            manual_until = 0;
            mode_changed = true;
            if (value == "IDLE") {
                stop_due = true;
                reason = "Mode IDLE";
            } else {
                reason.clear();
            }
            return ack(true, "Mode " + value);
        }
        if (op == "FRAMING") {
            if (!valid_framing(value)) return ack(false, "Invalid framing");
            requested_framing = value;
            framing_changed = true;
            return ack(true, "Framing " + value);
        }
        return ack(false, "Unsupported operation");
    }
};
} // namespace film
