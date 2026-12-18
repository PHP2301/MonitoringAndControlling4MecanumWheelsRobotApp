#include "my_robot_communication/ble/devices/dji_rs3_mini/gimbal_driver.hpp"
#include "my_robot_communication/ble/devices/dji_rs3_mini/duml_codec.hpp"

#include <algorithm>
#include <cmath>

namespace my_robot_communication::ble::dji_rs3_mini {

namespace {

float angleDiffDeg(float value, float reference) {
    float d = std::fmod(value - reference + 180.0f, 360.0f);
    if (d < 0.0f) d += 360.0f;
    return d - 180.0f;
}

} // namespace

GimbalDriver::GimbalDriver(GimbalWriteFn write_fn, IsConnectedFn is_connected_fn)
    : write_fn_(std::move(write_fn)), is_connected_fn_(std::move(is_connected_fn)) {}

GimbalDriver::~GimbalDriver() {
    stop();
}

void GimbalDriver::start() {
    if (running_.exchange(true)) return;
    tx_thread_ = std::thread(&GimbalDriver::runTxLoop, this);
}

void GimbalDriver::stop() {
    running_ = false;
    if (tx_thread_.joinable()) {
        tx_thread_.join();
    }
}

void GimbalDriver::onConnected() {
    std::lock_guard<std::mutex> lk(tele_mutex_);
    full_at_=steady_since_=0;
    motor_awake_ = true;
}

void GimbalDriver::onBleNotify(const uint8_t* data, size_t len) {
    GimbalNotifyUpdate upd;
    if (!DumlCodec::parseNotification(data, len, upd)) return;

    std::lock_guard<std::mutex> lk(tele_mutex_);
    if (upd.has_pose) {
        const uint64_t t=std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now().time_since_epoch()).count();
        const bool changed=std::abs(upd.tilt_deg-still_tilt_)>0.15f ||
            (upd.has_roll && std::abs(upd.roll_deg-still_roll_)>0.15f) ||
            (upd.has_pan && std::abs(upd.pan_deg-still_pan_)>0.15f);
        if (changed || t-full_at_>300) steady_since_=0;
        if (upd.has_pan && upd.has_roll) {
            if (!steady_since_) {
                steady_since_=t;
                still_pan_=upd.pan_deg;
                still_tilt_=upd.tilt_deg;
                still_roll_=upd.roll_deg;
            }
            full_at_=t;
        }
        raw_tilt_deg_ = upd.tilt_deg;
        raw_roll_deg_ = upd.roll_deg;
        if (upd.has_pan) raw_pan_deg_ = upd.pan_deg;
        pose_valid_ = true;
        last_pose_tp_ = std::chrono::steady_clock::now();
    }
    if (upd.has_battery) {
        battery_pct_ = upd.battery_pct;
    }
    if (upd.has_motor_state) {
        motor_awake_ = upd.motor_awake;
    }
}

void GimbalDriver::moveSmooth(float pan, float tilt, float roll, float scale, bool use_timeout) {
    std::lock_guard<std::mutex> lk(cmd_mutex_);
    pan_         = std::clamp(pan,   -1.0f, 1.0f);
    tilt_        = std::clamp(tilt,  -1.0f, 1.0f);
    roll_        = std::clamp(roll,  -1.0f, 1.0f);
    scale_       = std::clamp(scale,  0.1f, 1.0f);
    use_timeout_ = use_timeout;
    last_move_tp_ = std::chrono::steady_clock::now();
    need_stop_burst_ = false;
}

void GimbalDriver::moveDirection(int pan_dir, int tilt_dir, float scale, bool use_timeout) {
    moveSmooth(static_cast<float>(pan_dir), static_cast<float>(tilt_dir), 0.0f, scale, use_timeout);
}

void GimbalDriver::stopMove() {
    need_recenter_=false;
    {
        std::lock_guard<std::mutex> lk(cmd_mutex_);
        pan_ = tilt_ = roll_ = 0.0f;
    }
    need_stop_burst_ = true;
}

void GimbalDriver::recenter() {
    {
        std::lock_guard<std::mutex> lk(cmd_mutex_);
        pan_ = tilt_ = roll_ = 0.0f;
    }
    need_recenter_ = true;
}

void GimbalDriver::setSleep(bool sleep) {
    if (sleep) stopMove();
    pending_sleep_ = sleep ? 1 : 2;
}

void GimbalDriver::toggleMotor() {
    bool awake = true;
    {
        std::lock_guard<std::mutex> lk(tele_mutex_);
        awake = motor_awake_;
    }
    setSleep(awake);
}

void GimbalDriver::refreshTelemetry() {
    need_refresh_ = true;
}

bool GimbalDriver::calibrateZero() {
    std::lock_guard<std::mutex> lk(tele_mutex_);
    if (!pose_valid_) return false;
    ref_pan_deg_  = raw_pan_deg_;
    ref_tilt_deg_ = raw_tilt_deg_;
    ref_roll_deg_ = raw_roll_deg_;
    ref_zero_set_ = true;
    return true;
}

void GimbalDriver::clearZero() {
    std::lock_guard<std::mutex> lk(tele_mutex_);
    ref_zero_set_ = false;
    ref_pan_deg_ = ref_tilt_deg_ = ref_roll_deg_ = 0.0f;
}

void GimbalDriver::recordAck(uint8_t cmd, uint16_t seq) {
    std::lock_guard<std::mutex> lk(tele_mutex_);
    last_ack_cmd_ = cmd;
    last_ack_seq_ = seq;
}

uint8_t GimbalDriver::getBatteryPercent() const {
    if (!is_connected_fn_ || !is_connected_fn_()) return 0xFF;
    std::lock_guard<std::mutex> lk(tele_mutex_);
    return battery_pct_;
}

protocol::GimbalTelemetrySnapshot GimbalDriver::getTelemetrySnapshot() const {
    protocol::GimbalTelemetrySnapshot snap;

    bool moving = false;
    {
        std::lock_guard<std::mutex> lk(cmd_mutex_);
        moving = (std::abs(pan_) > 1e-3f || std::abs(tilt_) > 1e-3f || std::abs(roll_) > 1e-3f);
    }

    const bool connected = (is_connected_fn_ && is_connected_fn_());
    std::lock_guard<std::mutex> lk(tele_mutex_);
    const bool pose_fresh = pose_valid_ && connected &&
        (std::chrono::duration_cast<std::chrono::milliseconds>(
             std::chrono::steady_clock::now() - last_pose_tp_).count() < 5000);

    uint8_t flags = 0;
    if (motor_awake_) flags |= protocol::GIMBAL_FLAG_MOTOR_AWAKE;
    if (moving)       flags |= protocol::GIMBAL_FLAG_MOVING;
    if (ref_zero_set_) flags |= protocol::GIMBAL_FLAG_REF_ZERO_SET;
    if (pose_fresh)   flags |= protocol::GIMBAL_FLAG_TELEMETRY_VALID;

    if (connected && !moving && pose_fresh && steady_since_) {
        snap.sample_ms=full_at_;
        snap.stable_ms=steady_since_;
    }
    snap.flags        = flags;
    snap.battery_pct  = connected ? battery_pct_ : 0xFF;
    snap.pan_deg      = ref_zero_set_ ? angleDiffDeg(raw_pan_deg_,  ref_pan_deg_)  : raw_pan_deg_;
    snap.tilt_deg     = ref_zero_set_ ? angleDiffDeg(raw_tilt_deg_, ref_tilt_deg_) : raw_tilt_deg_;
    snap.roll_deg     = ref_zero_set_ ? angleDiffDeg(raw_roll_deg_, ref_roll_deg_) : raw_roll_deg_;
    snap.last_cmd     = last_ack_cmd_;
    snap.last_cmd_seq = last_ack_seq_;
    return snap;
}

void GimbalDriver::runTxLoop() {
    int tick = 0;
    while (running_) {
        std::this_thread::sleep_for(std::chrono::milliseconds(50));
        if (!is_connected_fn_ || !is_connected_fn_() || !write_fn_) continue;

        if (need_recenter_.exchange(false)) {
            {
                std::lock_guard<std::mutex> lk(cmd_mutex_);
                pan_ = tilt_ = roll_ = 0.0f;
            }
            write_fn_(DumlCodec::buildCenterFrame());
            std::this_thread::sleep_for(std::chrono::milliseconds(150));
            write_fn_(DumlCodec::buildCenterFrame());
            tick = 0;
            continue;
        }

        const int sleep_req = pending_sleep_.exchange(0);
        if (sleep_req == 1 || sleep_req == 2) {
            const bool do_sleep = (sleep_req == 1);
            write_fn_(DumlCodec::buildSleepWakeFrame(do_sleep));
            {
                std::lock_guard<std::mutex> lk(tele_mutex_);
                motor_awake_ = !do_sleep;
            }
            tick = 0;
            continue;
        }

        if (need_refresh_.exchange(false)) {
            write_fn_(DumlCodec::buildHeartbeat12Frame());
            std::this_thread::sleep_for(std::chrono::milliseconds(40));
            write_fn_(DumlCodec::buildStartContinuePushFrame());
            tick = 0;
            continue;
        }

        float pan = 0.0f, tilt = 0.0f, roll = 0.0f, scale = 0.75f;
        bool timed_out = false;
        {
            std::lock_guard<std::mutex> lk(cmd_mutex_);
            const bool active = (std::abs(pan_) > 1e-3f || std::abs(tilt_) > 1e-3f || std::abs(roll_) > 1e-3f);
            if (active && use_timeout_) {
                const auto age_ms = std::chrono::duration_cast<std::chrono::milliseconds>(
                    std::chrono::steady_clock::now() - last_move_tp_).count();
                if (age_ms > CMD_TIMEOUT_MS) {
                    pan_ = tilt_ = roll_ = 0.0f;
                    timed_out = true;
                }
            }
            pan   = pan_;
            tilt  = tilt_;
            roll  = roll_;
            scale = scale_;
        }

        if (timed_out) need_stop_burst_ = true;

        if (std::abs(pan) > 1e-3f || std::abs(tilt) > 1e-3f || std::abs(roll) > 1e-3f) {
            write_fn_(DumlCodec::buildVelocityMoveFrame(pan, tilt, roll, scale));
        } else if (need_stop_burst_.exchange(false)) {
            const auto neutral = DumlCodec::buildNeutralFrame();
            for (int i = 0; i < 3; ++i) {
                write_fn_(neutral);
                std::this_thread::sleep_for(std::chrono::milliseconds(20));
            }
        }

        if (++tick >= 20) {
            tick = 0;
            write_fn_(DumlCodec::buildHeartbeat12Frame());
        }
    }
}

} // namespace my_robot_communication::ble::dji_rs3_mini
