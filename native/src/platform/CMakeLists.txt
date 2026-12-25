set(sdl_source "${PROJECT_SOURCE_DIR}/third_party/sdl3")
set(sdl_config_source "${sdl_source}")
set(sdl_build "${CMAKE_CURRENT_BINARY_DIR}/sdl")

foreach(option IN ITEMS STATIC VIDEO JOYSTICK HIDAPI HIDAPI_JOYSTICK DUMMYVIDEO OFFSCREEN VULKAN)
    set(SDL_${option} ON)
endforeach()
foreach(option IN ITEMS SHARED FRAMEWORK AUDIO RENDER GPU CAMERA DIALOG TRAY HAPTIC SENSOR POWER
                        TEST_LIBRARY TESTS EXAMPLES INSTALL UNINSTALL OPENGL OPENGLES HIDAPI_LIBUSB)
    set(SDL_${option} OFF)
endforeach()

if(MSVC)
    # SDL's fallback probe writes to its source directory. MSVC provides _alloca in malloc.h.
    set(_ALLOCA_IN_MALLOC_H TRUE)
    set(SDL_PRESEED OFF)
    set(SDL_DIRECTX ON)
    set(SDL_XINPUT ON)
    foreach(probe IN ITEMS GAMEINPUT D3D9 D3D11 DDRAW DSOUND DXGI1_5 AUDIOCLIENT MMDEVICEAPI MFAPI SENSORSAPI)
        set(HAVE_${probe}_H FALSE CACHE INTERNAL "Unsupported SDL platform feature")
    endforeach()
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    include(linux-sdl.cmake)
endif()

add_subdirectory("${sdl_config_source}" "${sdl_build}")
set_target_properties(SDL3-static PROPERTIES
    DISABLE_PRECOMPILE_HEADERS ON
    POSITION_INDEPENDENT_CODE ON
    C_VISIBILITY_PRESET hidden
    CXX_VISIBILITY_PRESET hidden
    OBJC_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN ON)
set_target_properties(SDL3_Headers PROPERTIES SYSTEM ON)
# The pinned header owns the dynapi switch and rejects a command-line override inside its guard.
target_compile_definitions(SDL3-static PRIVATE SDL_dynapi_h_ SDL_DYNAMIC_API=0 SDL_DECLSPEC=)

# SDL has no storage or process switches. Keep the dummy process backend for internal SDL callers.
get_target_property(sdl_sources SDL3-static SOURCES)
list(FILTER sdl_sources EXCLUDE REGEX "/src/(storage/|process/(posix|windows)/)")
set_property(TARGET SDL3-static PROPERTY SOURCES "${sdl_sources}")
target_sources(SDL3-static PRIVATE "${sdl_source}/src/process/dummy/SDL_dummyprocess.c")
target_compile_definitions(SDL3-static PRIVATE SDL_PROCESS_DUMMY=1)

set(required_sdl_features HAVE_OFFSCREEN HAVE_DUMMYVIDEO HAVE_HIDAPI_JOYSTICK)
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    list(APPEND required_sdl_features HAVE_X11 HAVE_X11_SHARED HAVE_WAYLAND HAVE_WAYLAND_SHARED
         HAVE_LIBUDEV HAVE_DBUS HAVE_FCITX)
    khaoz_sdl_add_linux_joystick()
elseif(APPLE)
    list(APPEND required_sdl_features HAVE_COCOA)
elseif(MSVC)
    include(windows-sdl.cmake)
    khaoz_sdl_patch_windows_clipboard()
    list(APPEND required_sdl_features SDL_VIDEO_DRIVER_WINDOWS SDL_JOYSTICK_RAWINPUT SDL_JOYSTICK_XINPUT
         SDL_JOYSTICK_WGI SDL_JOYSTICK_DINPUT HAVE_DXGI_H HAVE_DXGI1_6_H HAVE_TPCSHRD_H HAVE_ROAPI_H
         HAVE_SHELLSCALINGAPI_H)
endif()
foreach(feature IN LISTS required_sdl_features)
    get_directory_property(enabled DIRECTORY "${sdl_build}" DEFINITION "${feature}")
    if(NOT enabled)
        message(FATAL_ERROR "SDL platform requires ${feature}")
    endif()
endforeach()

target_sources(khaoz_native_objects PRIVATE
    ../abi/platform_abi.cpp
    platform_batch.cpp
    platform_gamepads.cpp
    platform_gestures.cpp
    platform_icons.cpp
    platform_input.cpp
    platform_native_handles.cpp
    platform_posted_input.cpp
    platform_runtime.cpp
    platform_window.cpp
    platform_window_lease.cpp)
target_link_libraries(khaoz_native_objects PRIVATE SDL3::SDL3-static)
target_link_libraries(khaoz_native PRIVATE SDL3::SDL3-static)

if(APPLE)
    target_sources(khaoz_native_objects PRIVATE platform_cocoa_input.mm platform_gestures_cocoa.mm)
elseif(WIN32)
    target_sources(khaoz_native_objects PRIVATE platform_gestures_win32.cpp platform_icons_win32.cpp)
    target_link_libraries(khaoz_native_objects PRIVATE comctl32)
    target_link_libraries(khaoz_native PRIVATE comctl32)
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    target_sources(khaoz_native_objects PRIVATE platform_linux_driver.cpp)
    target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${wayland_include}")
endif()

if("gpu" IN_LIST KHAOZ_NATIVE_DOMAINS)
    target_sources(khaoz_native_objects PRIVATE platform_window_host.cpp)
    target_compile_definitions(khaoz_native_objects PRIVATE KHAOZ_PLATFORM_WINDOW_LEASE)
    if(APPLE)
        target_sources(khaoz_native_objects PRIVATE platform_cocoa_window.mm)
    endif()
endif()

if(BUILD_TESTING)
    add_subdirectory(tests)
endif()
