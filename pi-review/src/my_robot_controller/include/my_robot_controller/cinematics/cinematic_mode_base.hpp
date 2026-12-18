#pragma once

#include "my_robot_controller/cinematics/cinematic_types.hpp"

#include <string>

namespace my_robot_controller::cinematics {

class ICinematicMode {
public:
    virtual ~ICinematicMode() = default;

    virtual const char* name() const = 0;
    virtual CinematicModeId mode_id() const = 0;
    virtual void reset() = 0;

    // Tính lệnh vận tốc xe & gimbal cho 1 chu kỳ điều khiển dt (giây).
    // out_completed = true nếu chế độ đã hoàn thành mục tiêu (vd: đủ 1 vòng Orbit 360°).
    virtual void compute(
        const TargetState& target,
        const VehicleState& vehicle,
        const GimbalState& gimbal,
        double dt,
        CinematicCommand& out_cmd,
        bool& out_completed,
        std::string& out_detail) = 0;
};

} // namespace my_robot_controller::cinematics
