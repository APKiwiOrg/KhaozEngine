function(khaoz_sdl_patch_windows_clipboard)
    set(windows_dir "${sdl_source}/src/video/windows")
    set(original "${windows_dir}/SDL_windowsclipboard.c")
    get_target_property(sources SDL3-static SOURCES)
    if(NOT original IN_LIST sources)
        message(FATAL_ERROR "SDL's Windows clipboard source is missing from the platform build")
    endif()

    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${original}")
    file(READ "${original}" source)
    set(close_text_read [=[                WIN_CloseClipboard();
            }]=])
    string(CONCAT patched_close "${close_text_read}"
        [=[ else {
                SDL_SetError("Couldn't open clipboard");
            }]=])

    foreach(next_branch IN ITEMS
            "        } else if (IsClipboardFormatAvailable(CF_TEXT)) {"
            "        }\n        if (!text) {")
        set(unpatched "${close_text_read}\n${next_branch}")
        string(FIND "${source}" "${unpatched}" first)
        string(FIND "${source}" "${unpatched}" last REVERSE)
        if(first LESS 0 OR NOT first EQUAL last)
            message(FATAL_ERROR "The Windows clipboard open-error patch does not apply to this SDL revision")
        endif()
        string(REPLACE "${unpatched}" "${patched_close}\n${next_branch}" source "${source}")
    endforeach()

    set(generated "${sdl_build}/SDL_windowsclipboard.c")
    file(CONFIGURE OUTPUT "${generated}" CONTENT "${source}" @ONLY)
    list(REMOVE_ITEM sources "${original}")
    set_property(TARGET SDL3-static PROPERTY SOURCES "${sources}")
    target_sources(SDL3-static PRIVATE "${generated}")
    set_source_files_properties("${generated}" TARGET_DIRECTORY SDL3-static PROPERTIES INCLUDE_DIRECTORIES "${windows_dir}")
endfunction()
