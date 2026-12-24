find_library(metal_framework Metal REQUIRED)
find_library(foundation_framework Foundation REQUIRED)
find_library(appkit_framework AppKit REQUIRED)
find_library(quartzcore_framework QuartzCore REQUIRED)
target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${PROJECT_SOURCE_DIR}/third_party/metal-cpp")
target_sources(khaoz_native_objects PRIVATE device.cpp timeline.cpp submission.cpp buffer.cpp buffer_api.cpp
    commands_api.cpp recording.cpp timestamps.cpp uniform_front.cpp uniform_upload.cpp shader_program.cpp image.cpp texture_api.cpp
    texture_copy.cpp texture_mapping.cpp texture_resolve.cpp texture_setup.cpp
    resources.cpp pipeline.cpp pipeline_diagnostics.cpp pipeline_reflection.cpp compute_api.cpp compute_pipeline.cpp compute_recording.cpp render_pass.cpp render_recording.cpp render_api.cpp metal_cpp.cpp)
target_sources(khaoz_native_objects PRIVATE cocoa_attachment.mm cocoa_window_metrics.mm
    cocoa_drawable_retirement.mm window_close.cpp window_frames.cpp window_submission.cpp window_trace.mm)
target_link_libraries(khaoz_native_objects PRIVATE "${metal_framework}" "${foundation_framework}"
    "${appkit_framework}" "${quartzcore_framework}" objc)
