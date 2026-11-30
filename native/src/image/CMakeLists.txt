target_sources(khaoz_native_objects PRIVATE bmp_compatibility.cpp image_abi.cpp jpeg_thumbnail.cpp visual_decode.cpp)
include(stb-png.cmake)
set(stb_generated "${CMAKE_CURRENT_BINARY_DIR}/stb-png")
khaoz_stb_exact_png_image_data("${PROJECT_SOURCE_DIR}/third_party/stb/stb_image.h" "${stb_generated}")
target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${stb_generated}")

# Separate products and sums preserve the managed YCbCr conversion at rounding boundaries.
if(MSVC)
    set_source_files_properties(jpeg_thumbnail.cpp TARGET_DIRECTORY khaoz_native_objects PROPERTIES COMPILE_OPTIONS "/fp:strict")
else()
    set_source_files_properties(jpeg_thumbnail.cpp TARGET_DIRECTORY khaoz_native_objects PROPERTIES COMPILE_OPTIONS "-ffp-contract=off")
endif()

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE test_visual_decode.cpp test_jpeg_thumbnail.cpp)
    khaoz_add_doctest(image.VisualDecode 6 --test-suite=image)
    khaoz_add_doctest(image.JpegWorkspace 1 --test-suite=image_jpeg_workspace)
    khaoz_add_doctest(image.JpegThumbnail 5 --test-suite=image_jpeg_thumbnail)
endif()
