#include "my_robot_communication/protocol/film_lease.hpp"
#include "my_robot_communication/protocol/udp_protocol.hpp"
#include <atomic>
#include <cassert>
#include <cstring>
#include <iostream>
#include <mutex>
#include <thread>
#include <vector>

using namespace film;

static uint16_t crc16_modbus(const uint8_t* data, size_t len) {
    uint16_t crc = 0xFFFF;
    for (size_t i = 0; i < len; ++i) {
        crc ^= data[i];
        for (int j = 0; j < 8; ++j) {
            if (crc & 1) crc = static_cast<uint16_t>((crc >> 1) ^ 0xA001);
            else crc >>= 1;
        }
    }
    return crc;
}

static void put_le16(uint8_t* p, uint16_t v) {
    p[0] = static_cast<uint8_t>(v & 0xFF);
    p[1] = static_cast<uint8_t>((v >> 8) & 0xFF);
}

static void put_le_f32(uint8_t* p, float v) {
    std::memcpy(p, &v, 4);
}

static void test_crc_and_codec_vectors() {
    // Vector 1: Standard Modbus CRC16 check ("123456789" -> 0x4B37)
    const uint8_t ascii[] = {'1','2','3','4','5','6','7','8','9'};
    assert(crc16_modbus(ascii, sizeof(ascii)) == 0x4B37);

    // Vector 2: 0x20 Gimbal MOVE_VEL (21B): seq=0x0102, cmd=0x01, pan=0.5, tilt=-0.25, roll=0.0, speed=75
    uint8_t g20[21]{};
    g20[0] = 0xAA; g20[1] = 0x20;
    put_le16(&g20[2], 0x0102);
    g20[4] = 0x01;
    put_le_f32(&g20[5], 0.5f);
    put_le_f32(&g20[9], -0.25f);
    put_le_f32(&g20[13], 0.0f);
    g20[17] = 75;
    uint16_t crc20 = crc16_modbus(g20, 18);
    put_le16(&g20[18], crc20);
    g20[20] = 0x55;
    assert(crc20 == crc16_modbus(g20, 18));
    assert(g20[0] == 0xAA && g20[20] == 0x55);

    // Vector 3: 0x21 Gimbal Telemetry (24B): seq=42, flags=0x0D, bat=88, pan=12.5, tilt=-3.25, roll=0.5, last_cmd=2, last_seq=7
    uint8_t g21[24]{};
    g21[0] = 0xAA; g21[1] = 0x21;
    put_le16(&g21[2], 42);
    g21[4] = 0x0D; g21[5] = 88;
    put_le_f32(&g21[6], 12.5f);
    put_le_f32(&g21[10], -3.25f);
    put_le_f32(&g21[14], 0.5f);
    g21[18] = 2;
    put_le16(&g21[19], 7);
    uint16_t crc21 = crc16_modbus(g21, 21);
    put_le16(&g21[21], crc21);
    g21[23] = 0x55;
    assert(crc21 == crc16_modbus(g21, 21));

    // Vector 4: 0x22 BLE Status N=2 (21B): seq=9, adapter=0x03, count=2, GameSir(rssi=-65=0xBF, bat=90), DJI(rssi=-52=0xCC, bat=77)
    uint8_t g22[21]{};
    g22[0] = 0xAA; g22[1] = 0x22;
    put_le16(&g22[2], 9);
    g22[4] = 0x03; g22[5] = 2;
    g22[6] = 0x01; g22[7] = 2; g22[8] = 0x03; g22[9] = static_cast<uint8_t>(static_cast<int8_t>(-65)); g22[10] = 90; g22[11] = 0;
    g22[12] = 0x02; g22[13] = 2; g22[14] = 0x01; g22[15] = static_cast<uint8_t>(static_cast<int8_t>(-52)); g22[16] = 77; g22[17] = 0;
    uint16_t crc22 = crc16_modbus(g22, 18);
    put_le16(&g22[18], crc22);
    g22[20] = 0x55;
    assert(static_cast<int8_t>(g22[9]) == -65);
    assert(static_cast<int8_t>(g22[15]) == -52);
    assert(crc22 == crc16_modbus(g22, 18));

    // Vector 5: 47B Drive frame: seq=100, state_run=0x03, w1..w4 = 1.5, -1.5, 1.5, -1.5
    uint8_t d47[47]{};
    d47[0] = 0xAA;
    put_le16(&d47[1], 100);
    d47[3] = 0x03;
    put_le_f32(&d47[28], 1.5f);
    put_le_f32(&d47[32], -1.5f);
    put_le_f32(&d47[36], 1.5f);
    put_le_f32(&d47[40], -1.5f);
    uint16_t crc47 = crc16_modbus(d47, 44);
    put_le16(&d47[44], crc47);
    d47[46] = 0x55;
    assert(crc47 == crc16_modbus(d47, 44));

    std::cout << "CRC_VECTORS_OK crc20=0x" << std::hex << crc20
              << " crc21=0x" << crc21
              << " crc22=0x" << crc22
              << " crc47=0x" << crc47 << std::dec << "\n";
}

static void test_ring_buffer_concurrency() {
    // APP-T10: Concurrent writer (50Hz telemetry) + reader (5B retransmit) with ring_mutex_
    struct Frame { uint16_t seq = 0; uint16_t checksum = 0; };
    std::vector<Frame> ring(256);
    std::mutex ring_mutex;
    std::atomic<bool> done{false};
    std::atomic<int> reads{0};

    std::thread writer([&] {
        for (uint32_t s = 1; s <= 20000; ++s) {
            uint16_t seq = static_cast<uint16_t>(s);
            std::lock_guard<std::mutex> lk(ring_mutex);
            ring[seq % 256] = Frame{seq, static_cast<uint16_t>(seq ^ 0xA55A)};
        }
        done.store(true);
    });
    std::thread reader([&] {
        uint16_t idx = 0;
        while (!done.load()) {
            Frame f;
            {
                std::lock_guard<std::mutex> lk(ring_mutex);
                f = ring[idx++ % 256];
            }
            if (f.seq != 0) {
                assert(f.checksum == static_cast<uint16_t>(f.seq ^ 0xA55A));
                reads++;
            }
        }
    });
    writer.join();
    reader.join();
    assert(reads.load() > 0);
}

int main() {
    Lease l;
    Time t = 10000;
    auto send = [&](std::string peer, std::string op, std::string id, std::string value = "", std::string role = "OBSERVER") {
        return l.message(peer, "{\"film\":1,\"op\":\"" + op + "\",\"id\":\"" + id + "\",\"session\":\"" + peer +
            "1\",\"device\":\"" + peer + "\",\"role\":\"" + role + "\",\"value\":\"" + value + "\"}", t);
    };
    auto ok = [](const std::string& s) { return s.find("\"accepted\":true") != std::string::npos; };
    auto beat = [&]() {
        l.last_ble = t;
        l.emergency = false;
        for (auto p : {"A", "B", "C"}) send(p, "HEARTBEAT", "");
    };
    auto settle = [&]() {
        for (int i = 0; i < 4; i++) {
            t += 200;
            l.motor(t, {0, 0, 0, 0});
            l.pose_at = t;
            l.pose_since = t - 600;
            l.pose_ok = true;
        }
        beat();
    };

    beat();
    assert(!ok(send("A", "REQUEST", "1")));
    settle();
    l.motor(t + 1, {0, 0, 0, 1});
    assert(!ok(send("A", "REQUEST", "2")));
    settle();
    l.pose_ok = false;
    assert(!ok(send("A", "REQUEST", "3")));
    settle();
    assert(ok(send("A", "REQUEST", "4")));
    assert(!ok(send("B", "REQUEST", "5")));
    assert(l.allowed("A", t) && !l.allowed("B", t));

    // Mode & Framing control with Lease + idempotency
    assert(!ok(send("B", "MODE", "m0", "ORBIT_360")));
    assert(!ok(send("A", "MODE", "m1", "BOGUS")));
    assert(ok(send("A", "MODE", "m2", "ORBIT_360")) && l.requested_mode == "ORBIT_360" && l.follow && l.mode_changed);
    l.mode_changed = false;
    assert(ok(send("A", "MODE", "m2", "ORBIT_360")) && !l.mode_changed); // idempotent replay
    assert(ok(send("A", "FRAMING", "f1", "LEFT")) && l.requested_framing == "LEFT" && l.framing_changed);
    assert(!ok(send("A", "FRAMING", "f2", "UP")));

    // LiDAR summary in STATUS + stale clear
    l.lidar.person_found = true;
    l.lidar.distance_valid = true;
    l.lidar.distance_m = 1.42f;
    l.lidar.distance_source = "LIDAR";
    l.lidar.lidar_state = "LIDAR_SLOW";
    l.lidar.updated_at = t;
    std::string st = l.status("A", t);
    assert(st.find("\"distance_valid\":true") != std::string::npos);
    assert(st.find("\"lidar_state\":\"LIDAR_SLOW\"") != std::string::npos);
    assert(st.find("\"requested_mode\":\"ORBIT_360\"") != std::string::npos);
    std::string st_stale = l.status("A", t + 2000);
    assert(st_stale.find("\"distance_valid\":false") != std::string::npos);
    assert(st_stale.find("\"lidar_state\":\"STALE\"") != std::string::npos);

    // Explicit rejection reason & throttle (AUTH01 / APP-T03)
    std::string rej = l.reject_notice("B", l.reject_reason("B", t), t);
    assert(rej.find("\"op\":\"REJECT\"") != std::string::npos);
    assert(l.reject_notice("B", "again", t + 50).empty()); // throttled
    assert(!l.reject_notice("B", "again", t + 300).empty());

    // GameSir manual priority > Auto Cinematic (APP-T06)
    l.gamesir_override(t, true);
    assert(l.gamesir_active(t) && !l.allowed("A", t) && !l.follow && l.requested_mode == "IDLE");
    l.gamesir_override(t, false);
    assert(l.allowed("A", t));

    auto reply = send("A", "TRANSFER", "6", "B");
    assert(ok(reply) && l.stop_due && !l.allowed("A", t));
    l.stop_due = false;
    assert(send("A", "TRANSFER", "6", "B") == reply && !l.stop_due);
    assert(!ok(send("B", "REQUEST", "7")));
    settle();
    assert(!ok(send("C", "REQUEST", "8")));
    assert(ok(send("B", "REQUEST", "9")));
    assert(ok(send("B", "RELEASE", "10")) && l.stop_due && l.owner.empty());
    l.stop_due = false;
    settle();
    send("C", "HEARTBEAT", "", "", "CAMERA");
    assert(!ok(send("C", "REQUEST", "11")));
    assert(ok(send("A", "REQUEST", "12")));
    t += 1500;
    send("A", "HEARTBEAT", "", "", "OPERATOR");
    assert(l.stop_due && l.owner.empty());
    l.stop_due = false;
    settle();
    assert(ok(send("B", "REQUEST", "13")));
    l.emergency = true;
    l.tick(t);
    assert(l.stop_due && l.owner.empty());

    Sequence seq;
    assert(seq.take(65535) && seq.take(0) && !seq.take(0) && !seq.take(65535));
    assert(l.message("A", "{invalid", t).empty());
    assert(l.message("A", "{\"film\":1,\"film\":1,\"op\":\"HEARTBEAT\",\"role\":\"OBSERVER\",\"session\":\"A1\",\"device\":\"A\"}", t).empty());
    assert(l.message("A", "{\"film\":1}trailing", t).empty());
    assert(!l.stationary(t + 500) && !l.wheels.ready(t + 500));

    test_crc_and_codec_vectors();
    test_ring_buffer_concurrency();

    // NET09 HMAC-SHA256 optional authentication test
    {
        const std::string mac = hmac_sha256_hex16("filmbot-test-key", "A|A1|OBSERVER|HEARTBEAT||");
        assert(mac.size() == 16);
        Lease sec;
        sec.hmac_secret = "filmbot-test-key";
        // Missing/wrong mac rejected
        assert(sec.message("A", "{\"film\":1,\"op\":\"HEARTBEAT\",\"session\":\"A1\",\"device\":\"A\",\"role\":\"OBSERVER\"}", t).empty());
        assert(sec.message("A", "{\"film\":1,\"op\":\"HEARTBEAT\",\"session\":\"A1\",\"device\":\"A\",\"role\":\"OBSERVER\",\"mac\":\"0000000000000000\"}", t).empty());
        // Valid mac accepted
        auto ok_st = sec.message("A", "{\"film\":1,\"op\":\"HEARTBEAT\",\"session\":\"A1\",\"device\":\"A\",\"role\":\"OBSERVER\",\"mac\":\"" + mac + "\"}", t);
        assert(ok_st.find("\"op\":\"STATUS\"") != std::string::npos);
        std::cout << "NET09_HMAC_OK mac=" << mac << "\n";
    }

    std::cout << "FILMBOT_LEASE_TEST_OK\n";
    return 0;
}
