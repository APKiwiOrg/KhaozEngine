find_library(metal_framework Metal REQUIRED)
find_library(foundation_framework Foundation REQUIRED)
target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${PROJECT_SOURCE_DIR}/third_party/metal-cpp")
target_sources(khaoz_native_objects PRIVATE device.cpp timeline.cpp submission.cpp buffer.cpp buffer_api.cpp
    commands_api.cpp recording.cpp uniform_upload.cpp metal_cpp.cpp)
target_link_libraries(khaoz_native_objects PRIVATE "${metal_framework}" "${foundation_framework}" objc)
