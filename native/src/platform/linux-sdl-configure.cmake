function(khaoz_sdl_replace variable before after)
    string(FIND "${${variable}}" "${before}" match)
    if(match EQUAL -1)
        message(FATAL_ERROR "Review the Linux CMake adaptation for this SDL revision: ${before}")
    endif()
    string(REPLACE "${before}" "${after}" result "${${variable}}")
    set(${variable} "${result}" PARENT_SCOPE)
endfunction()

# No wayland-scanner knows "frozen", and "deprecated-since" came after the 1.21 of the build image.
# Neither changes the generated code.
function(khaoz_sdl_copy_protocol vendored copy)
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${vendored}")
    file(READ "${vendored}" protocol)
    string(REGEX REPLACE "[ \t]*(frozen|deprecated-since)=\"[^\"]*\"" "" protocol "${protocol}")
    file(WRITE "${copy}.new" "${protocol}")
    file(COPY_FILE "${copy}.new" "${copy}" ONLY_IF_DIFFERENT)
endfunction()

function(khaoz_sdl_prepare_linux_configure result)
    set(adapted "${CMAKE_CURRENT_BINARY_DIR}/sdl-configure")
    set(root_config "${sdl_source}/CMakeLists.txt")
    set(checks_config "${sdl_source}/cmake/sdlchecks.cmake")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${root_config}" "${checks_config}")
    file(READ "${root_config}" root)
    file(READ "${checks_config}" checks)

    khaoz_sdl_replace(root [=[find_package(PkgConfig)]=] [=[
set(SDL3_SOURCE_DIR "${khaoz_sdl_vendor_source}")
set(PROJECT_SOURCE_DIR "${SDL3_SOURCE_DIR}")
set(PKG_CONFIG_FOUND FALSE)
include("${khaoz_sdl_package_checks}")
]=])
    khaoz_sdl_replace(root [=[include("${SDL3_SOURCE_DIR}/cmake/sdlchecks.cmake")]=]
        [=[include("${CMAKE_CURRENT_SOURCE_DIR}/sdlchecks.cmake")]=])
    khaoz_sdl_replace(root [=[configure_file(include/build_config/SDL_revision.h.cmake]=]
        [=[configure_file("${SDL3_SOURCE_DIR}/include/build_config/SDL_revision.h.cmake"]=])
    khaoz_sdl_replace(root [=[configure_package_config_file(cmake/SDL3Config.cmake.in]=]
        [=[configure_package_config_file("${SDL3_SOURCE_DIR}/cmake/SDL3Config.cmake.in"]=])
    khaoz_sdl_replace(root [=[
    if(PKG_CONFIG_FOUND)
      if(SDL_DBUS)
        pkg_search_module(DBUS dbus-1 dbus)]=] [=[
    if(SDL_DBUS OR PKG_CONFIG_FOUND)
      if(SDL_DBUS)
        khaoz_sdl_pkg_search_module(DBUS dbus-1 dbus)]=])
    khaoz_sdl_replace(checks [=[
    if(PKG_CONFIG_FOUND)
      pkg_check_modules(PC_WAYLAND IMPORTED_TARGET ${WAYLAND_PKG_CONFIG_SPEC})
    endif()]=] [=[
    khaoz_sdl_pkg_check_modules(PC_WAYLAND IMPORTED_TARGET ${WAYLAND_PKG_CONFIG_SPEC})]=])
    khaoz_sdl_replace(checks "PkgConfig::PC_WAYLAND" "khaoz_sdl_wayland_headers")
    khaoz_sdl_replace(checks "ARGS client-header" "ARGS --strict client-header")
    khaoz_sdl_replace(checks [=[ARGS "${_CODE_MODE}"]=] [=[ARGS --strict "${_CODE_MODE}"]=])
    khaoz_sdl_replace(checks [=[
        WaylandProtocolGen("${WAYLAND_SCANNER}" "${WAYLAND_SCANNER_CODE_MODE}" "${SDL3_SOURCE_DIR}/wayland-protocols/${_XML}" "${_PROTL}")]=] [=[
        khaoz_sdl_copy_protocol("${SDL3_SOURCE_DIR}/wayland-protocols/${_XML}" "${SDL3_BINARY_DIR}/wayland-protocols/${_XML}")
        WaylandProtocolGen("${WAYLAND_SCANNER}" "${WAYLAND_SCANNER_CODE_MODE}" "${SDL3_BINARY_DIR}/wayland-protocols/${_XML}" "${_PROTL}")]=])

    file(WRITE "${adapted}/CMakeLists.txt" "# KhaozEngine adaptation of SDL's Linux package checks.\n${root}")
    file(WRITE "${adapted}/sdlchecks.cmake" "# KhaozEngine adaptation of SDL's Wayland package check.\n${checks}")
    set(${result} "${adapted}" PARENT_SCOPE)
endfunction()
