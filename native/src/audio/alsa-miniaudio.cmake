function(khaoz_miniaudio_alsa_wait original generated_dir)
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${original}")
    file(READ "${original}" source)

    set(unpatched [=[            if (state == MA_SND_PCM_STATE_XRUN) {
                /* The PCM is in a xrun state. This will be recovered from at a higher level. We can disregard this. */]=])
    set(patched [=[#if defined(MA_NO_RUNTIME_LINKING)
            if (state == SND_PCM_STATE_DISCONNECTED) {
#else
            if (state == MA_SND_PCM_STATE_DISCONNECTED) {
#endif
                return MA_UNAVAILABLE;
            }
            if (state == MA_SND_PCM_STATE_XRUN) {
                /* The PCM is in a xrun state. This will be recovered from at a higher level. We can disregard this. */]=])
    string(FIND "${source}" "${unpatched}" first)
    string(FIND "${source}" "${unpatched}" last REVERSE)
    if(first LESS 0 OR NOT first EQUAL last)
        message(FATAL_ERROR "The ALSA disconnect patch does not apply to this miniaudio revision")
    endif()
    string(REPLACE "${unpatched}" "${patched}" source "${source}")

    if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        file(CONFIGURE OUTPUT "${generated_dir}/miniaudio.h" CONTENT "${source}" @ONLY)
    endif()

    if(BUILD_TESTING)
        string(FIND "${source}" "static ma_result ma_device_wait__alsa(" begin)
        string(FIND "${source}" "static ma_result ma_device_wait_read__alsa(" end)
        if(begin LESS 0 OR end LESS_EQUAL begin)
            message(FATAL_ERROR "The ALSA wait test cannot extract the pinned miniaudio function")
        endif()
        math(EXPR length "${end} - ${begin}")
        string(SUBSTRING "${source}" "${begin}" "${length}" wait_function)
        file(CONFIGURE OUTPUT "${generated_dir}/alsa_wait_test.inc" CONTENT "${wait_function}" @ONLY)
    endif()
endfunction()
