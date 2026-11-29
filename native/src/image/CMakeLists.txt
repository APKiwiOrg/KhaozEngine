target_sources(khaoz_native_objects PRIVATE bmp_compatibility.cpp image_abi.cpp jpeg_thumbnail.cpp visual_decode.cpp)
target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${PROJECT_SOURCE_DIR}/third_party/stb")

# Separate products and sums preserve the managed YCbCr conversion at rounding boundaries.
if(MSVC)
    set_source_files_properties(jpeg_thumbnail.cpp TARGET_DIRECTORY khaoz_native_objects PROPERTIES COMPILE_OPTIONS "/fp:strict")
else()
    set_source_files_properties(jpeg_thumbnail.cpp TARGET_DIRECTORY khaoz_native_objects PROPERTIES COMPILE_OPTIONS "-ffp-contract=off")
endif()

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE test_visual_decode.cpp test_jpeg_thumbnail.cpp)
    khaoz_add_doctest(image.VisualDecode 6 --test-suite=image)
    khaoz_add_doctest(image.JpegThumbnail 5 --test-suite=image_jpeg_thumbnail)
endif()
