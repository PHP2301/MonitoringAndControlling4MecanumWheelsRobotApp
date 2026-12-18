#include "my_robot_communication/ble/ble_core.hpp"
#include "my_robot_communication/ble/devices/dji_rs3_mini/duml_codec.hpp"

#include <algorithm>
#include <cctype>
#include <chrono>
#include <iostream>
#include <mutex>

#include <gio/gio.h>
#include <glib.h>

namespace my_robot_communication::ble {

namespace {

std::string toLower(std::string s) {
    std::transform(s.begin(), s.end(), s.begin(),
                   [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return s;
}

int8_t clampRssi(int16_t raw) {
    return static_cast<int8_t>(std::clamp<int>(raw, -127, 0));
}

} // namespace

struct BleCore::Impl {
    BleCore* parent = nullptr;
    GDBusConnection* bus = nullptr;
    GMainLoop* loop = nullptr;
    std::atomic<bool> bus_ready{false};

    std::mutex path_mutex;
    std::string gamesir_dev_path;
    std::string gimbal_dev_path;
    std::string gamesir_char_path;
    std::string gimbal_fff4_char_path;
    std::string gimbal_fff5_char_path;

    guint notify_sub_id = 0;

    void runMainLoop() {
        GError* err = nullptr;
        bus = g_bus_get_sync(G_BUS_TYPE_SYSTEM, nullptr, &err);
        if (!bus) {
            std::cerr << "[BLE] Khong the ket noi D-Bus System: "
                      << (err ? err->message : "unknown") << std::endl;
            if (err) g_error_free(err);
            parent->adapter_up_ = false;
            return;
        }

        loop = g_main_loop_new(nullptr, FALSE);
        notify_sub_id = g_dbus_connection_signal_subscribe(
            bus, "org.bluez", "org.freedesktop.DBus.Properties", "PropertiesChanged",
            nullptr, nullptr, G_DBUS_SIGNAL_FLAGS_NONE, onSignalPropertiesChanged, this, nullptr
        );

        parent->adapter_up_ = true;
        bus_ready = true;
        g_main_loop_run(loop);
        bus_ready = false;
        parent->adapter_up_ = false;

        if (notify_sub_id) {
            g_dbus_connection_signal_unsubscribe(bus, notify_sub_id);
            notify_sub_id = 0;
        }
        g_main_loop_unref(loop);
        loop = nullptr;
        g_object_unref(bus);
        bus = nullptr;
    }

    void runConnectionManager() {
        while (parent->running_ && !bus_ready) {
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
        }
        if (!parent->running_) return;

        bool discovering = false;
        int scan_cooldown = 0;

        while (parent->running_) {
            if (!bus) {
                std::this_thread::sleep_for(std::chrono::milliseconds(200));
                continue;
            }

            const bool gs_conn = parent->gamesir_connected_.load();
            const bool gb_conn = parent->gimbal_connected_.load();

            if (gs_conn && gb_conn) {
                if (discovering) { setDiscovery(false); discovering = false; }
                checkDevicesHealth();
                std::this_thread::sleep_for(std::chrono::milliseconds(1500));
                continue;
            }

            if (gs_conn && !gb_conn && scan_cooldown > 0) {
                if (discovering) { setDiscovery(false); discovering = false; }
                --scan_cooldown;
                checkDevicesHealth();
                std::this_thread::sleep_for(std::chrono::milliseconds(1000));
                continue;
            }

            if (!discovering) {
                setDiscovery(true);
                discovering = true;
            }

            pollAndConnectDevices();
            checkDevicesHealth();

            if (parent->gamesir_connected_.load() && parent->gimbal_connected_.load()) {
                setDiscovery(false);
                discovering = false;
            } else if (parent->gamesir_connected_.load() && !parent->gimbal_connected_.load()) {
                setDiscovery(false);
                discovering = false;
                scan_cooldown = 20;
            }

            std::this_thread::sleep_for(std::chrono::milliseconds(1500));
        }

        if (discovering && bus) setDiscovery(false);
    }

    void setDiscovery(bool enable) {
        GError* err = nullptr;
        GDBusProxy* adapter = g_dbus_proxy_new_sync(
            bus, G_DBUS_PROXY_FLAGS_NONE, nullptr,
            "org.bluez", "/org/bluez/hci0", "org.bluez.Adapter1",
            nullptr, &err
        );
        if (adapter) {
            GError* call_err = nullptr;
            GVariant* res = g_dbus_proxy_call_sync(
                adapter, enable ? "StartDiscovery" : "StopDiscovery",
                nullptr, G_DBUS_CALL_FLAGS_NONE, 2000, nullptr, &call_err
            );
            if (res) {
                g_variant_unref(res);
                parent->scanning_ = enable;
            }
            if (call_err) {
                if (enable && std::string(call_err->message).find("InProgress") != std::string::npos) {
                    parent->scanning_ = true;
                } else if (!enable) {
                    parent->scanning_ = false;
                }
                g_error_free(call_err);
            }
            g_object_unref(adapter);
        } else {
            parent->scanning_ = false;
        }
        if (err) g_error_free(err);
    }

    bool isDeviceConnectedDbus(const std::string& dev_path) {
        if (dev_path.empty() || !bus) return false;
        GError* err = nullptr;
        GVariant* res = g_dbus_connection_call_sync(
            bus, "org.bluez", dev_path.c_str(),
            "org.freedesktop.DBus.Properties", "Get",
            g_variant_new("(ss)", "org.bluez.Device1", "Connected"),
            G_VARIANT_TYPE("(v)"), G_DBUS_CALL_FLAGS_NONE, 1000, nullptr, &err
        );
        bool connected = false;
        if (res) {
            GVariant* inner = nullptr;
            g_variant_get(res, "(v)", &inner);
            if (inner && g_variant_is_of_type(inner, G_VARIANT_TYPE_BOOLEAN)) {
                connected = g_variant_get_boolean(inner) != FALSE;
            }
            if (inner) g_variant_unref(inner);
            g_variant_unref(res);
        }
        if (err) g_error_free(err);
        return connected;
    }

    void checkDevicesHealth() {
        std::string gs_dev, gb_dev;
        {
            std::lock_guard<std::mutex> lk(path_mutex);
            gs_dev = gamesir_dev_path;
            gb_dev = gimbal_dev_path;
        }

        if (parent->gamesir_connected_.load() && !gs_dev.empty() && !isDeviceConnectedDbus(gs_dev)) {
            std::cout << "[BLE] GameSir T1d da ngat ket noi. Dang cho ket noi lai..." << std::endl;
            parent->gamesir_connected_ = false;
            parent->gamesir_connecting_ = false;
            parent->gamesir_rssi_ = 0;
            { std::lock_guard<std::mutex> lk(path_mutex); gamesir_char_path.clear(); }
            parent->notifyStateChange();
        }
        if (parent->gimbal_connected_.load() && !gb_dev.empty() && !isDeviceConnectedDbus(gb_dev)) {
            std::cout << "[BLE] DJI RS 3 Mini da ngat ket noi. Dang cho ket noi lai..." << std::endl;
            parent->gimbal_connected_ = false;
            parent->gimbal_connecting_ = false;
            parent->gimbal_rssi_ = 0;
            {
                std::lock_guard<std::mutex> lk(path_mutex);
                gimbal_fff4_char_path.clear();
                gimbal_fff5_char_path.clear();
            }
            parent->notifyStateChange();
        }
    }

    void pollAndConnectDevices() {
        GError* err = nullptr;
        GVariant* res = g_dbus_connection_call_sync(
            bus, "org.bluez", "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects",
            nullptr, G_VARIANT_TYPE("(a{oa{sa{sv}}})"), G_DBUS_CALL_FLAGS_NONE, 3000, nullptr, &err
        );
        if (!res) {
            if (err) g_error_free(err);
            return;
        }

        std::string found_gs_dev, found_gb_dev, found_gs_char, found_gb_fff4, found_gb_fff5;
        {
            std::lock_guard<std::mutex> lk(path_mutex);
            found_gs_dev = gamesir_dev_path;
            found_gb_dev = gimbal_dev_path;
        }

        const std::string suffix_lower = toLower(parent->gimbal_suffix_);
        GVariantIter* objects = nullptr;
        g_variant_get(res, "(a{oa{sa{sv}}})", &objects);

        const gchar* obj_path = nullptr;
        GVariantIter* ifaces = nullptr;
        std::vector<std::pair<std::string, std::string>> char_entries;

        while (g_variant_iter_loop(objects, "{oa{sa{sv}}}", &obj_path, &ifaces)) {
            const gchar* iface_name = nullptr;
            GVariantIter* props = nullptr;

            while (g_variant_iter_loop(ifaces, "{sa{sv}}", &iface_name, &props)) {
                if (g_strcmp0(iface_name, "org.bluez.Device1") == 0) {
                    const gchar* prop_name = nullptr;
                    GVariant* val = nullptr;
                    std::string dev_name, dev_addr;
                    bool dev_connected = false, has_rssi = false;
                    int16_t rssi_val = 0;

                    while (g_variant_iter_loop(props, "{sv}", &prop_name, &val)) {
                        if (g_strcmp0(prop_name, "Name") == 0 || g_strcmp0(prop_name, "Alias") == 0) {
                            if (g_variant_is_of_type(val, G_VARIANT_TYPE_STRING))
                                dev_name = g_variant_get_string(val, nullptr);
                        } else if (g_strcmp0(prop_name, "Address") == 0) {
                            if (g_variant_is_of_type(val, G_VARIANT_TYPE_STRING))
                                dev_addr = g_variant_get_string(val, nullptr);
                        } else if (g_strcmp0(prop_name, "Connected") == 0) {
                            if (g_variant_is_of_type(val, G_VARIANT_TYPE_BOOLEAN))
                                dev_connected = g_variant_get_boolean(val) != FALSE;
                        } else if (g_strcmp0(prop_name, "RSSI") == 0) {
                            if (g_variant_is_of_type(val, G_VARIANT_TYPE_INT16)) {
                                rssi_val = g_variant_get_int16(val);
                                has_rssi = true;
                            }
                        }
                    }

                    const std::string name_l = toLower(dev_name);
                    const std::string addr_l = toLower(dev_addr);
                    const std::string path_l = toLower(obj_path ? obj_path : "");

                    const bool is_gamesir = (addr_l.find("c6:86:a1:05:51:fc") != std::string::npos ||
                                             addr_l.find("51:fc") != std::string::npos ||
                                             path_l.find("51_fc") != std::string::npos ||
                                             name_l.find("gamesir") != std::string::npos ||
                                             name_l.find("51fc") != std::string::npos ||
                                             name_l.find("t1d") != std::string::npos);

                    bool is_gimbal = (name_l.find("rs3") != std::string::npos ||
                                      name_l.find("ronin") != std::string::npos ||
                                      path_l.find("rs3") != std::string::npos);
                    if (is_gimbal && !suffix_lower.empty()) {
                        is_gimbal = (name_l.find(suffix_lower) != std::string::npos ||
                                     path_l.find(suffix_lower) != std::string::npos);
                    }

                    if (is_gamesir) {
                        found_gs_dev = obj_path;
                        if (has_rssi) parent->gamesir_rssi_ = clampRssi(rssi_val);
                        if (!dev_connected && !parent->gamesir_connected_.load()) {
                            std::cout << "[BLE] Phat hien GameSir T1d: " << dev_name
                                      << " (" << dev_addr << ") -> Ket noi..." << std::endl;
                            parent->gamesir_connecting_ = true;
                            parent->notifyStateChange();
                            connectDevice(obj_path);
                            parent->gamesir_connecting_ = false;
                        }
                    }
                    if (is_gimbal) {
                        found_gb_dev = obj_path;
                        if (has_rssi) parent->gimbal_rssi_ = clampRssi(rssi_val);
                        if (!dev_connected && !parent->gimbal_connected_.load()) {
                            std::cout << "[BLE] Phat hien DJI RS 3 Mini: " << dev_name
                                      << " (" << dev_addr << ") -> Ket noi..." << std::endl;
                            parent->gimbal_connecting_ = true;
                            parent->notifyStateChange();
                            connectDevice(obj_path);
                            parent->gimbal_connecting_ = false;
                        }
                    }
                } else if (g_strcmp0(iface_name, "org.bluez.GattCharacteristic1") == 0) {
                    const gchar* prop_name = nullptr;
                    GVariant* val = nullptr;
                    std::string uuid;
                    while (g_variant_iter_loop(props, "{sv}", &prop_name, &val)) {
                        if (g_strcmp0(prop_name, "UUID") == 0 && g_variant_is_of_type(val, G_VARIANT_TYPE_STRING)) {
                            uuid = toLower(g_variant_get_string(val, nullptr));
                        }
                    }
                    if (!uuid.empty() && obj_path) char_entries.emplace_back(obj_path, uuid);
                }
            }
        }

        g_variant_iter_free(objects);
        g_variant_unref(res);

        for (const auto& [ch_path, uuid] : char_entries) {
            if (!found_gs_dev.empty() && ch_path.rfind(found_gs_dev + "/", 0) == 0) {
                if (uuid.find("8651") != std::string::npos) found_gs_char = ch_path;
            }
            if (!found_gb_dev.empty() && ch_path.rfind(found_gb_dev + "/", 0) == 0) {
                if (uuid.find("fff4") != std::string::npos)      found_gb_fff4 = ch_path;
                else if (uuid.find("fff5") != std::string::npos) found_gb_fff5 = ch_path;
            }
        }

        {
            std::lock_guard<std::mutex> lk(path_mutex);
            if (!found_gs_dev.empty())  gamesir_dev_path      = found_gs_dev;
            if (!found_gb_dev.empty())  gimbal_dev_path       = found_gb_dev;
            if (!found_gs_char.empty()) gamesir_char_path     = found_gs_char;
            if (!found_gb_fff4.empty()) gimbal_fff4_char_path = found_gb_fff4;
            if (!found_gb_fff5.empty()) gimbal_fff5_char_path = found_gb_fff5;
        }

        if (!found_gs_char.empty() && !parent->gamesir_connected_.load()) {
            if (startNotify(found_gs_char)) {
                parent->gamesir_connected_ = true;
                parent->gamesir_connecting_ = false;
                std::cout << "[BLE] Da bat Notify cho tay cam GameSir T1d: " << found_gs_char << std::endl;
                parent->notifyStateChange();
            }
        }

        if (!found_gb_fff4.empty() && !found_gb_fff5.empty() && !parent->gimbal_connected_.load()) {
            std::cout << "[BLE] Dang khoi tao phien DJI RS 3 Mini (fff4 notify + fff5 prologue)..." << std::endl;
            writeCharSync(found_gb_fff4, {0x01, 0x00});
            startNotify(found_gb_fff4);
            std::this_thread::sleep_for(std::chrono::milliseconds(300));

            const auto prologue = dji_rs3_mini::DumlCodec::getSessionPrologueFrames();
            for (const auto& frame : prologue) {
                writeCharSync(found_gb_fff5, frame);
                std::this_thread::sleep_for(std::chrono::milliseconds(50));
            }

            parent->gimbal_connected_ = true;
            parent->gimbal_connecting_ = false;
            if (parent->gimbal_connected_cb_) parent->gimbal_connected_cb_();
            std::cout << "[BLE] DJI RS 3 Mini san sang!" << std::endl;
            parent->notifyStateChange();
        }
    }

    void connectDevice(const char* dev_path) {
        GError* err = nullptr;
        GDBusProxy* dev = g_dbus_proxy_new_sync(
            bus, G_DBUS_PROXY_FLAGS_NONE, nullptr,
            "org.bluez", dev_path, "org.bluez.Device1", nullptr, &err);
        if (dev) {
            GError* call_err = nullptr;
            GVariant* res = g_dbus_proxy_call_sync(
                dev, "Connect", nullptr, G_DBUS_CALL_FLAGS_NONE, 6000, nullptr, &call_err);
            if (res) g_variant_unref(res);
            if (call_err) g_error_free(call_err);
            g_object_unref(dev);
        }
        if (err) g_error_free(err);
    }

    bool startNotify(const std::string& char_path) {
        GError* err = nullptr;
        bool ok = false;
        GDBusProxy* ch = g_dbus_proxy_new_sync(
            bus, G_DBUS_PROXY_FLAGS_NONE, nullptr,
            "org.bluez", char_path.c_str(), "org.bluez.GattCharacteristic1", nullptr, &err);
        if (ch) {
            GError* call_err = nullptr;
            GVariant* res = g_dbus_proxy_call_sync(
                ch, "StartNotify", nullptr, G_DBUS_CALL_FLAGS_NONE, 3000, nullptr, &call_err);
            if (res) {
                g_variant_unref(res);
                ok = true;
            } else if (call_err) {
                if (std::string(call_err->message).find("Already") != std::string::npos) ok = true;
                g_error_free(call_err);
            }
            g_object_unref(ch);
        }
        if (err) g_error_free(err);
        return ok;
    }

    bool writeCharSync(const std::string& char_path, const std::vector<uint8_t>& frame) {
        if (!bus || char_path.empty()) return false;
        GVariantBuilder builder;
        g_variant_builder_init(&builder, G_VARIANT_TYPE("ay"));
        for (uint8_t b : frame) g_variant_builder_add(&builder, "y", b);
        GVariant* val_bytes = g_variant_builder_end(&builder);

        GVariantBuilder opts_b;
        g_variant_builder_init(&opts_b, G_VARIANT_TYPE("a{sv}"));
        g_variant_builder_add(&opts_b, "{sv}", "type", g_variant_new_string("command"));
        GVariant* params = g_variant_new("(@ay@a{sv})", val_bytes, g_variant_builder_end(&opts_b));

        GError* err = nullptr;
        GVariant* res = g_dbus_connection_call_sync(
            bus, "org.bluez", char_path.c_str(), "org.bluez.GattCharacteristic1", "WriteValue",
            params, nullptr, G_DBUS_CALL_FLAGS_NONE, 500, nullptr, &err);
        if (res) { g_variant_unref(res); return true; }
        if (err) g_error_free(err);
        return false;
    }

    bool writeCharAsync(const std::string& char_path, const std::vector<uint8_t>& frame) {
        if (!bus || char_path.empty()) return false;
        GVariantBuilder builder;
        g_variant_builder_init(&builder, G_VARIANT_TYPE("ay"));
        for (uint8_t b : frame) g_variant_builder_add(&builder, "y", b);
        GVariant* val_bytes = g_variant_builder_end(&builder);

        GVariantBuilder opts_b;
        g_variant_builder_init(&opts_b, G_VARIANT_TYPE("a{sv}"));
        g_variant_builder_add(&opts_b, "{sv}", "type", g_variant_new_string("command"));
        GVariant* params = g_variant_new("(@ay@a{sv})", val_bytes, g_variant_builder_end(&opts_b));

        g_dbus_connection_call(
            bus, "org.bluez", char_path.c_str(), "org.bluez.GattCharacteristic1", "WriteValue",
            params, nullptr, G_DBUS_CALL_FLAGS_NONE, 100, nullptr, nullptr, nullptr);
        return true;
    }

    static void onSignalPropertiesChanged(
        GDBusConnection*, const gchar*, const gchar* object_path,
        const gchar*, const gchar*, GVariant* parameters, gpointer user_data)
    {
        Impl* self = static_cast<Impl*>(user_data);
        if (!self || !object_path) return;

        const gchar* iface = nullptr;
        GVariantIter* changed_props = nullptr;
        g_variant_get(parameters, "(&sa{sv}^as)", &iface, &changed_props, nullptr);

        if (g_strcmp0(iface, "org.bluez.Device1") == 0) {
            const gchar* key = nullptr;
            GVariant* val = nullptr;
            while (g_variant_iter_loop(changed_props, "{&sv}", &key, &val)) {
                if (g_strcmp0(key, "Connected") == 0) {
                    GVariant* bval = g_variant_is_of_type(val, G_VARIANT_TYPE_VARIANT)
                                     ? g_variant_get_variant(val) : g_variant_ref(val);
                    const bool connected = g_variant_is_of_type(bval, G_VARIANT_TYPE_BOOLEAN) &&
                                           (g_variant_get_boolean(bval) != FALSE);
                    g_variant_unref(bval);
                    if (!connected) {
                        bool changed = false;
                        {
                            std::lock_guard<std::mutex> lk(self->path_mutex);
                            if (!self->gamesir_dev_path.empty() && self->gamesir_dev_path == object_path) {
                                if (self->parent->gamesir_connected_.exchange(false)) {
                                    std::cout << "[BLE] GameSir T1d ngat ket noi -> Dung xe an toan!" << std::endl;
                                    changed = true;
                                }
                                self->parent->gamesir_rssi_ = 0;
                                self->gamesir_char_path.clear();
                            } else if (!self->gimbal_dev_path.empty() && self->gimbal_dev_path == object_path) {
                                if (self->parent->gimbal_connected_.exchange(false)) {
                                    std::cout << "[BLE] DJI RS 3 Mini ngat ket noi!" << std::endl;
                                    changed = true;
                                }
                                self->parent->gimbal_rssi_ = 0;
                                self->gimbal_fff4_char_path.clear();
                                self->gimbal_fff5_char_path.clear();
                            }
                        }
                        if (changed) self->parent->notifyStateChange();
                    }
                } else if (g_strcmp0(key, "RSSI") == 0) {
                    GVariant* rval = g_variant_is_of_type(val, G_VARIANT_TYPE_VARIANT)
                                     ? g_variant_get_variant(val) : g_variant_ref(val);
                    if (g_variant_is_of_type(rval, G_VARIANT_TYPE_INT16)) {
                        const int8_t rssi = clampRssi(g_variant_get_int16(rval));
                        std::lock_guard<std::mutex> lk(self->path_mutex);
                        if (!self->gamesir_dev_path.empty() && self->gamesir_dev_path == object_path)
                            self->parent->gamesir_rssi_ = rssi;
                        else if (!self->gimbal_dev_path.empty() && self->gimbal_dev_path == object_path)
                            self->parent->gimbal_rssi_ = rssi;
                    }
                    g_variant_unref(rval);
                }
            }
            if (changed_props) g_variant_iter_free(changed_props);
            return;
        }

        if (g_strcmp0(iface, "org.bluez.GattCharacteristic1") != 0) {
            if (changed_props) g_variant_iter_free(changed_props);
            return;
        }

        std::string gs_char, gb_fff4;
        {
            std::lock_guard<std::mutex> lk(self->path_mutex);
            gs_char = self->gamesir_char_path;
            gb_fff4 = self->gimbal_fff4_char_path;
        }

        const bool is_gs_char = (!gs_char.empty() && gs_char == object_path);
        const bool is_gb_char = (!gb_fff4.empty() && gb_fff4 == object_path);
        if (!is_gs_char && !is_gb_char) {
            if (changed_props) g_variant_iter_free(changed_props);
            return;
        }

        const gchar* key = nullptr;
        GVariant* val = nullptr;
        while (g_variant_iter_loop(changed_props, "{&sv}", &key, &val)) {
            if (g_strcmp0(key, "Value") == 0) {
                GVariant* byte_arr = g_variant_is_of_type(val, G_VARIANT_TYPE_VARIANT)
                                     ? g_variant_get_variant(val) : g_variant_ref(val);
                const gsize n_bytes = g_variant_get_size(byte_arr);
                const uint8_t* raw = static_cast<const uint8_t*>(g_variant_get_data(byte_arr));
                if (raw && n_bytes > 0) {
                    if (is_gs_char && n_bytes >= 12 && self->parent->gamesir_notify_cb_) {
                        self->parent->gamesir_notify_cb_(raw, n_bytes);
                    } else if (is_gb_char && self->parent->gimbal_notify_cb_) {
                        self->parent->gimbal_notify_cb_(raw, n_bytes);
                    }
                }
                g_variant_unref(byte_arr);
            }
        }
        if (changed_props) g_variant_iter_free(changed_props);
    }
};

BleCore::BleCore(const std::string& gimbal_suffix)
    : gimbal_suffix_(gimbal_suffix), pimpl_(std::make_unique<Impl>())
{
    pimpl_->parent = this;
}

BleCore::~BleCore() {
    stop();
}

bool BleCore::start() {
    running_ = true;
    mainloop_thread_ = std::thread([this]() {
        while (running_) {
            pimpl_->runMainLoop();
            if (running_) std::this_thread::sleep_for(std::chrono::seconds(1));
        }
    });
    conn_thread_ = std::thread([this]() {
        pimpl_->runConnectionManager();
    });
    return true;
}

void BleCore::stop() {
    running_ = false;
    if (pimpl_ && pimpl_->loop) g_main_loop_quit(pimpl_->loop);
    if (conn_thread_.joinable())     conn_thread_.join();
    if (mainloop_thread_.joinable()) mainloop_thread_.join();
}

void BleCore::notifyStateChange() {
    if (state_change_cb_) state_change_cb_();
}

bool BleCore::writeGimbalRawAsync(const std::vector<uint8_t>& frame) {
    if (!pimpl_) return false;
    std::string fff5_path;
    {
        std::lock_guard<std::mutex> lk(pimpl_->path_mutex);
        fff5_path = pimpl_->gimbal_fff5_char_path;
    }
    return pimpl_->writeCharAsync(fff5_path, frame);
}

void BleCore::getDevicesStatusSnapshot(
    bool emergency_stop,
    uint8_t gimbal_battery_pct,
    uint8_t& out_adapter_flags,
    std::vector<protocol::BleDeviceStatus>& out_devices) const
{
    out_adapter_flags = 0;
    if (adapter_up_.load()) out_adapter_flags |= protocol::BLE_ADAPTER_HCI_UP;
    if (scanning_.load())   out_adapter_flags |= protocol::BLE_ADAPTER_SCANNING;
    if (emergency_stop)     out_adapter_flags |= protocol::BLE_ADAPTER_EMERGENCY_STOP;

    out_devices.clear();
    out_devices.reserve(2);

    protocol::BleDeviceStatus gs;
    gs.dev_id = static_cast<uint8_t>(protocol::BleDeviceId::GAMESIR_T1D);
    if (gamesir_connected_.load()) {
        gs.state = static_cast<uint8_t>(protocol::BleDeviceState::CONNECTED);
        gs.flags = protocol::BLE_DEV_FLAG_READY;
    } else if (gamesir_connecting_.load()) {
        gs.state = static_cast<uint8_t>(protocol::BleDeviceState::CONNECTING);
    } else {
        gs.state = static_cast<uint8_t>(protocol::BleDeviceState::DISCONNECTED);
    }
    gs.rssi_dbm    = gamesir_rssi_.load();
    gs.battery_pct = 0xFF;
    out_devices.push_back(gs);

    protocol::BleDeviceStatus gb;
    gb.dev_id = static_cast<uint8_t>(protocol::BleDeviceId::DJI_RS3_MINI);
    if (gimbal_connected_.load()) {
        gb.state = static_cast<uint8_t>(protocol::BleDeviceState::CONNECTED);
        gb.flags = protocol::BLE_DEV_FLAG_READY;
    } else if (gimbal_connecting_.load()) {
        gb.state = static_cast<uint8_t>(protocol::BleDeviceState::CONNECTING);
    } else {
        gb.state = static_cast<uint8_t>(protocol::BleDeviceState::DISCONNECTED);
    }
    gb.rssi_dbm    = gimbal_rssi_.load();
    gb.battery_pct = gimbal_connected_.load() ? gimbal_battery_pct : 0xFF;
    out_devices.push_back(gb);
}

} // namespace my_robot_communication::ble
