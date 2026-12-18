cmake_minimum_required(VERSION 3.8)
project(my_robot_controller)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# 1. Dependencies
find_package(ament_cmake REQUIRED)
find_package(rclcpp REQUIRED)
find_package(std_msgs REQUIRED)
find_package(std_srvs REQUIRED)
find_package(sensor_msgs REQUIRED)
find_package(nav_msgs REQUIRED)
find_package(tf2 REQUIRED)
find_package(tf2_geometry_msgs REQUIRED)
find_package(geometry_msgs REQUIRED)
find_package(Eigen3 REQUIRED)

# 2. Executables
add_executable(ekf_fusion_node src/ekf_fusion_node.cpp)
target_include_directories(ekf_fusion_node PRIVATE include)
target_link_libraries(ekf_fusion_node Eigen3::Eigen)
ament_target_dependencies(ekf_fusion_node
  rclcpp
  std_msgs
  sensor_msgs
  nav_msgs
  tf2
  tf2_geometry_msgs
  geometry_msgs
)

add_executable(robot_main_controller src/robot_controller.cpp)
target_include_directories(robot_main_controller PRIVATE include)
ament_target_dependencies(robot_main_controller
  rclcpp
  std_msgs
  sensor_msgs
  nav_msgs
  tf2
  tf2_geometry_msgs
  geometry_msgs
)

add_executable(cinematic_controller_node src/cinematics/cinematic_controller_node.cpp)
target_include_directories(cinematic_controller_node PRIVATE include)
ament_target_dependencies(cinematic_controller_node
  rclcpp
  std_msgs
  std_srvs
  sensor_msgs
  nav_msgs
  tf2
  geometry_msgs
)

# 3. Install binaries & YAML configs
install(TARGETS
  ekf_fusion_node
  robot_main_controller
  cinematic_controller_node
  DESTINATION lib/${PROJECT_NAME}
)

install(DIRECTORY
  config
  DESTINATION share/${PROJECT_NAME}
)

ament_package()
