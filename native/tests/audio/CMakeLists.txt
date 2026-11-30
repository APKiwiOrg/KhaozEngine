target_sources(khaoz_native_tests PRIVATE audio_streaming.cpp audio_mp3_stream.cpp audio_mixer.cpp audio_output_worker.cpp audio_alsa_disconnect.cpp)
target_include_directories(khaoz_native_tests SYSTEM PRIVATE "${miniaudio_alsa}")
khaoz_add_doctest(audio.Mixer 13 --test-suite=audio-mixer)
khaoz_add_doctest(audio.MixerThreadedCancellation 1 --test-suite=audio-mixer-worker)
set_tests_properties(audio.MixerThreadedCancellation PROPERTIES TIMEOUT 90)
khaoz_add_doctest(audio.OutputFollower 4 --test-suite=audio-output)
khaoz_add_doctest(audio.OutputFollowerWorker 1 --test-suite=audio-output-worker)
set_tests_properties(audio.OutputFollowerWorker PROPERTIES TIMEOUT 30)
khaoz_add_doctest(audio.Mp3Stream 2 --test-suite=audio-mp3)
khaoz_add_doctest(audio.Streaming 2 --test-suite=audio-streaming)

add_executable(khaoz_native_audio_decoder audio_decoder.cpp)
target_link_libraries(khaoz_native_audio_decoder PRIVATE khaoz_native khaoz_native_doctest khaoz_native_warnings)
set_target_properties(khaoz_native_audio_decoder PROPERTIES RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
foreach(asset mono.ogg stereo.ogg mono.mp3 stereo.mp3)
    configure_file("fixtures/${asset}" "fixtures/${asset}" COPYONLY)
endforeach()
add_test(NAME audio_decoder COMMAND khaoz_native_audio_decoder)

if(MSVC)
    target_compile_options(khaoz_native_audio_decoder PRIVATE /utf-8)
    set(audio_symbol_input "-Dmap=${audio_link_map}")
else()
    set(audio_symbol_input "-Dnm=${CMAKE_NM}" "-Dlibrary=$<TARGET_FILE:khaoz_native>")
endif()
if(CMAKE_BUILD_TYPE STREQUAL "Release")
    add_test(NAME audio_decoder_no_vorbis_lpc_to_lsp
        COMMAND "${CMAKE_COMMAND}" ${audio_symbol_input} -P "${CMAKE_CURRENT_SOURCE_DIR}/check_decoder_symbols.cmake")
endif()


add_library(khaoz_native_audio_fixture SHARED managed_audio_fixture.cpp)
target_link_libraries(khaoz_native_audio_fixture PRIVATE khaoz_native_objects khaoz_audio_miniaudio
    khaoz_audio_vorbis khaoz_native_warnings)
target_include_directories(khaoz_native_audio_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_compile_definitions(khaoz_native_audio_fixture PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
set_target_properties(khaoz_native_audio_fixture PROPERTIES
    LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
    RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
