set(sdl_source "${PROJECT_SOURCE_DIR}/third_party/sdl3")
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
    set(SDL_DIRECTX ON)
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    include(linux-sdl.cmake)
endif()

add_subdirectory("${sdl_source}" "${sdl_build}")
set_target_properties(SDL3-static PROPERTIES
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
    list(APPEND required_sdl_features SDL_JOYSTICK_DINPUT)
endif()
foreach(feature IN LISTS required_sdl_features)
    get_directory_property(enabled DIRECTORY "${sdl_build}" DEFINITION "${feature}")
    if(NOT enabled)
        message(FATAL_ERROR "SDL platform requires ${feature}")
    endif()
endforeach()

if(BUILD_TESTING)
    add_subdirectory(tests)
endif()
