set(vendor "${PROJECT_SOURCE_DIR}/third_party")

set(INCLUDE_INTTYPES_H 0)
set(INCLUDE_STDINT_H 1)
set(INCLUDE_SYS_TYPES_H 0)
set(SIZE16 int16_t)
set(USIZE16 uint16_t)
set(SIZE32 int32_t)
set(USIZE32 uint32_t)
set(SIZE64 int64_t)
set(USIZE64 uint64_t)
set(ogg_config "${CMAKE_CURRENT_BINARY_DIR}/generated")
configure_file("${vendor}/ogg/include/ogg/config_types.h.in" "${ogg_config}/ogg/config_types.h" @ONLY)

add_library(khaoz_audio_ogg STATIC "${vendor}/ogg/src/bitwise.c" "${vendor}/ogg/src/framing.c")
target_include_directories(khaoz_audio_ogg SYSTEM PUBLIC "${vendor}/ogg/include" "${ogg_config}")

set(vorbis_sources analysis bitrate block codebook envelope floor0 floor1 info lookup lpc lsp mapping0
    mdct psy registry res0 sharedbook smallft synthesis vorbisfile window)
list(TRANSFORM vorbis_sources PREPEND "${vendor}/vorbis/lib/")
list(TRANSFORM vorbis_sources APPEND ".c")
add_library(khaoz_audio_vorbis STATIC ${vorbis_sources})
target_include_directories(khaoz_audio_vorbis SYSTEM PUBLIC "${vendor}/vorbis/include")
target_link_libraries(khaoz_audio_vorbis PUBLIC khaoz_audio_ogg)
if(NOT WIN32)
    target_compile_definitions(khaoz_audio_vorbis PRIVATE HAVE_ALLOCA_H)
    target_link_libraries(khaoz_audio_vorbis PRIVATE m)
endif()

set(miniaudio_source "${vendor}/miniaudio")
set(miniaudio_alsa "${CMAKE_CURRENT_BINARY_DIR}/miniaudio-alsa")
if(CMAKE_SYSTEM_NAME STREQUAL "Linux" OR BUILD_TESTING)
    include(alsa-miniaudio.cmake)
    khaoz_miniaudio_alsa_wait("${miniaudio_source}/miniaudio.h" "${miniaudio_alsa}")
endif()
if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    set(miniaudio_source "${miniaudio_alsa}")
endif()

add_library(khaoz_audio_miniaudio STATIC device.cpp miniaudio_decoders.cpp mp3_stream.cpp wav_chunks.cpp)
target_link_libraries(khaoz_audio_miniaudio PRIVATE khaoz_native_warnings Threads::Threads ${CMAKE_DL_LIBS})
target_include_directories(khaoz_audio_miniaudio PRIVATE "${PROJECT_SOURCE_DIR}/include")
target_include_directories(khaoz_audio_miniaudio SYSTEM PRIVATE "${miniaudio_source}")
target_compile_definitions(khaoz_audio_miniaudio PRIVATE
    "$<$<PLATFORM_ID:Windows>:NOMINMAX>"
    MA_ENABLE_ONLY_SPECIFIC_BACKENDS MA_ENABLE_WASAPI MA_ENABLE_COREAUDIO MA_ENABLE_PULSEAUDIO MA_ENABLE_ALSA
    MA_NO_ENGINE MA_NO_NODE_GRAPH MA_NO_RESOURCE_MANAGER MA_NO_ENCODING MA_NO_FLAC MA_NO_GENERATION
    MA_DR_MP3_FLOAT_OUTPUT MA_DR_MP3_ONLY_MP3)
foreach(codec khaoz_audio_ogg khaoz_audio_vorbis khaoz_audio_miniaudio)
    set_target_properties(${codec} PROPERTIES POSITION_INDEPENDENT_CODE ON)
endforeach()

target_sources(khaoz_native_objects PRIVATE audio_abi.cpp audio_file.cpp audio_tokens.cpp decoder.cpp device_abi.cpp
    mixer.cpp mixer_abi.cpp music_track.cpp output_follower.cpp pcm_ring.cpp voice_table.cpp vorbis_decoder.cpp)
target_link_libraries(khaoz_native_objects PRIVATE khaoz_audio_miniaudio khaoz_audio_vorbis)
target_link_libraries(khaoz_native PRIVATE khaoz_audio_miniaudio khaoz_audio_vorbis)

if(BUILD_TESTING)
    if(MSVC)
        set(audio_link_map "$<TARGET_FILE_DIR:khaoz_native>/khaoz_native-audio.map")
        target_link_options(khaoz_native PRIVATE "/MAP:${audio_link_map}")
    endif()
    add_subdirectory("${PROJECT_SOURCE_DIR}/tests/audio" "${PROJECT_BINARY_DIR}/tests/audio")
endif()
