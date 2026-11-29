# SDL's Wayland and D-Bus probes expect these FindPkgConfig results.
set(PkgConfig_FOUND TRUE)
set(PKG_CONFIG_FOUND TRUE)

function(khaoz_sdl_pc_version module library minimum result)
    get_filename_component(directory "${library}" DIRECTORY)
    set(metadata "${directory}/pkgconfig/${module}.pc")
    file(STRINGS "${metadata}" line REGEX "^Version: [0-9]+[.][0-9]+[.][0-9]+")
    if(NOT line MATCHES "^Version: ([0-9]+[.][0-9]+[.][0-9]+)")
        message(FATAL_ERROR "SDL could not read the ${module} version from ${metadata}")
    endif()
    if(CMAKE_MATCH_1 VERSION_LESS minimum)
        message(FATAL_ERROR "SDL requires ${module} >= ${minimum} in ${metadata}")
    endif()
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${metadata}")
    set(${result} "${CMAKE_MATCH_1}" PARENT_SCOPE)
endfunction()

function(pkg_check_modules prefix)
    if(NOT prefix STREQUAL "PC_WAYLAND" OR NOT ARGN STREQUAL
       "IMPORTED_TARGET;wayland-client>=1.18;wayland-egl;wayland-cursor;egl;xkbcommon>=0.5.0")
        message(FATAL_ERROR "Unsupported SDL module lookup: ${prefix} ${ARGN}")
    endif()

    find_path(wayland_include NAMES wayland-client.h REQUIRED)
    find_path(wayland_egl_include NAMES wayland-egl.h REQUIRED)
    find_path(wayland_cursor_include NAMES wayland-cursor.h REQUIRED)
    find_path(egl_include NAMES EGL/egl.h REQUIRED)
    find_path(xkbcommon_include NAMES xkbcommon/xkbcommon.h REQUIRED)
    find_library(WAYLAND_CLIENT_LIB NAMES wayland-client REQUIRED)
    find_library(WAYLAND_EGL_LIB NAMES wayland-egl REQUIRED)
    find_library(WAYLAND_CURSOR_LIB NAMES wayland-cursor REQUIRED)
    find_library(egl_library NAMES EGL REQUIRED)
    find_library(XKBCOMMON_LIB NAMES xkbcommon REQUIRED)

    khaoz_sdl_pc_version(wayland-client "${WAYLAND_CLIENT_LIB}" 1.18.0 wayland_version)
    khaoz_sdl_pc_version(xkbcommon "${XKBCOMMON_LIB}" 0.5.0 xkbcommon_version)
    message(STATUS "SDL Wayland headers: client ${wayland_version}, xkbcommon ${xkbcommon_version}")

    add_library(PkgConfig::PC_WAYLAND INTERFACE IMPORTED)
    target_include_directories(PkgConfig::PC_WAYLAND SYSTEM INTERFACE
        "${wayland_include}" "${wayland_egl_include}" "${wayland_cursor_include}"
        "${egl_include}" "${xkbcommon_include}")
    set(PC_WAYLAND_xkbcommon_VERSION "${xkbcommon_version}" PARENT_SCOPE)
    set(PC_WAYLAND_FOUND TRUE PARENT_SCOPE)
endfunction()

function(pkg_search_module prefix)
    if(NOT prefix STREQUAL "DBUS" OR NOT ARGN STREQUAL "dbus-1;dbus")
        message(FATAL_ERROR "Unsupported SDL module lookup: ${prefix} ${ARGN}")
    endif()

    find_path(dbus_include NAMES dbus/dbus.h PATH_SUFFIXES dbus-1.0 REQUIRED)
    find_library(dbus_library NAMES dbus-1 REQUIRED)
    get_filename_component(directory "${dbus_library}" DIRECTORY)
    find_path(dbus_arch_include NAMES dbus/dbus-arch-deps.h
        PATHS "${directory}/dbus-1.0/include" NO_DEFAULT_PATH REQUIRED)
    set(DBUS_INCLUDE_DIRS "${dbus_include};${dbus_arch_include}" PARENT_SCOPE)
    set(DBUS_FOUND TRUE PARENT_SCOPE)
endfunction()
