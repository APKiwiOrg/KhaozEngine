target_sources(khaoz_native_objects PRIVATE bmp_compatibility.cpp image_abi.cpp visual_decode.cpp)
target_include_directories(khaoz_native_objects SYSTEM PRIVATE "${PROJECT_SOURCE_DIR}/third_party/stb")

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE test_visual_decode.cpp)
    khaoz_add_doctest(image.VisualDecode 6 --test-suite=image)
endif()
