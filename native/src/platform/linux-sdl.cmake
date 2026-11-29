include(linux-sdl-configure.cmake)
set(khaoz_sdl_vendor_source "${sdl_source}")
set(khaoz_sdl_package_checks "${CMAKE_CURRENT_LIST_DIR}/linux-sdl-packages.cmake")
khaoz_sdl_prepare_linux_configure(sdl_config_source)
foreach(option IN ITEMS DEPS_SHARED X11 X11_SHARED WAYLAND WAYLAND_SHARED LIBUDEV DBUS)
    set(SDL_${option} ON)
endforeach()
foreach(option IN ITEMS KMSDRM RPI ROCKCHIP WAYLAND_LIBDECOR IBUS LIBURING FRIBIDI LIBTHAI DLOPEN_NOTES)
    set(SDL_${option} OFF)
endforeach()

# The upstream header probe selects both the console keyboard and the native joystick driver.
set(HAVE_LINUX_INPUT_H OFF)
set(SDL_JOYSTICK_LINUX ON)

function(khaoz_sdl_add_linux_joystick)
    set(evdev "${sdl_source}/src/core/linux/SDL_evdev.c")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${evdev}")
    file(READ "${evdev}" source)
    string(FIND "${source}" "#include \"SDL_internal.h\"" license_end)
    string(FIND "${source}" "// The field to look up in struct input_event for integer seconds" fields_start)
    string(FIND "${source}" "typedef struct SDL_evdevlist_item" fields_end)
    string(FIND "${source}" "Uint64 SDL_EVDEV_GetEventTimestamp(" timestamp_start)
    string(FIND "${source}" "#endif // SDL_INPUT_LINUXEV" timestamp_end)
    if(license_end LESS 1 OR fields_start LESS license_end OR fields_end LESS fields_start
       OR timestamp_start LESS fields_end OR timestamp_end LESS timestamp_start)
        message(FATAL_ERROR "Review the Linux joystick timestamp extraction for this SDL revision")
    endif()
    math(EXPR fields_length "${fields_end} - ${fields_start}")
    math(EXPR timestamp_length "${timestamp_end} - ${timestamp_start}")
    string(SUBSTRING "${source}" 0 ${license_end} license)
    string(SUBSTRING "${source}" ${fields_start} ${fields_length} fields)
    string(SUBSTRING "${source}" ${timestamp_start} ${timestamp_length} timestamp)
    set(generated "${CMAKE_CURRENT_BINARY_DIR}/sdl/SDL_evdev_timestamp.c")
    file(CONFIGURE OUTPUT "${generated}" CONTENT
        "${license}// Extracted from SDL_evdev.c for the Linux joystick driver.\n#include \"SDL_internal.h\"\n#include \"core/linux/SDL_evdev.h\"\n#include <linux/input.h>\n\n${fields}${timestamp}"
        @ONLY)
    set(joystick "${sdl_source}/src/joystick/linux/SDL_sysjoystick.c")
    target_sources(SDL3-static PRIVATE "${generated}" "${joystick}")
    target_compile_definitions(SDL3-static PRIVATE HAVE_LINUX_INPUT_H=1)
    set_source_files_properties("${generated}" "${joystick}" TARGET_DIRECTORY SDL3-static PROPERTIES
        COMPILE_DEFINITIONS SDL_INPUT_LINUXEV=1
        SKIP_PRECOMPILE_HEADERS ON)
endfunction()
