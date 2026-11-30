function(khaoz_sdl_patch_cocoa_window)
    set(cocoa_dir "${sdl_source}/src/video/cocoa")
    set(original "${cocoa_dir}/SDL_cocoawindow.m")
    get_target_property(sources SDL3-static SOURCES)
    if(NOT original IN_LIST sources)
        message(FATAL_ERROR "SDL's Cocoa window source is missing from the platform build")
    endif()

    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${original}")
    file(READ "${original}" source)
    set(unpatched [=[        if (pendingWindowWarpX != FLT_MAX && pendingWindowWarpY != FLT_MAX) {
            mouse->WarpMouseGlobal(pendingWindowWarpX, pendingWindowWarpY);
            pendingWindowWarpX = pendingWindowWarpY = FLT_MAX;
        }]=])
    string(FIND "${source}" "${unpatched}" first)
    string(FIND "${source}" "${unpatched}" last REVERSE)
    if(first LESS 0 OR NOT first EQUAL last)
        message(FATAL_ERROR "The deferred Cocoa warp patch does not apply to this SDL revision")
    endif()
    string(REPLACE "            mouse->WarpMouseGlobal"
        "            // KhaozEngine: discard the position recorded while this warp was pending.\n            mouse->has_position = false;\n            mouse->WarpMouseGlobal"
        replacement "${unpatched}")
    string(REPLACE "${unpatched}" "${replacement}" patched "${source}")

    set(generated "${sdl_build}/SDL_cocoawindow.m")
    file(CONFIGURE OUTPUT "${generated}" CONTENT "${patched}" @ONLY)
    list(REMOVE_ITEM sources "${original}")
    set_property(TARGET SDL3-static PROPERTY SOURCES "${sources}")
    target_sources(SDL3-static PRIVATE "${generated}")
    set_source_files_properties("${generated}" TARGET_DIRECTORY SDL3-static PROPERTIES INCLUDE_DIRECTORIES "${cocoa_dir}")
endfunction()
