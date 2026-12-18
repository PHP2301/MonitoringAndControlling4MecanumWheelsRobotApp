cmake_minimum_required(VERSION 3.8)
project(my_robot_communication)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# 1. Tìm các dependencies cần thiết
find_package(ament_cmake REQUIRED)
find_package(rclcpp REQUIRED)
find_package(std_msgs REQUIRED)
find_package(std_srvs REQUIRED)
find_package(PkgConfig REQUIRED)
pkg_check_modules(GLIB REQUIRED gio-2.0 glib-2.0)

# 2. Định nghĩa các file thực thi (Executable)
add_executable(udp_node
  src/nodes/udp_node.cpp
)
target_include_directories(udp_node PRIVATE include)

add_executable(ble_hub_node
  src/nodes/ble_hub_node.cpp
  src/ble/ble_core.cpp
  src/ble/devices/gamesir_t1d/gamesir_driver.cpp
  src/ble/devices/dji_rs3_mini/duml_codec.cpp
  src/ble/devices/dji_rs3_mini/gimbal_driver.cpp
)
target_include_directories(ble_hub_node PRIVATE
  include
  ${GLIB_INCLUDE_DIRS}
)

# 3. Khai báo các thư viện phụ thuộc cho từng node
ament_target_dependencies(udp_node
  rclcpp
  std_msgs
  std_srvs
)

ament_target_dependencies(ble_hub_node
  rclcpp
  std_msgs
  std_srvs
)

target_link_libraries(ble_hub_node ${GLIB_LIBRARIES} pthread)

# 4. Cài đặt (Install) - Để ROS 2 tìm thấy file chạy sau khi build
install(TARGETS
  udp_node
  ble_hub_node
  DESTINATION lib/${PROJECT_NAME}
)

ament_package()
