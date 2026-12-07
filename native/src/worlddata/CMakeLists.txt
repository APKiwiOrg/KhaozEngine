add_library(khaoz_native_worlddata_objects OBJECT
    "${PROJECT_SOURCE_DIR}/src/abi/worldstore_abi.cpp"
    store/change_set.cpp
    store/document.cpp
    store/product_cache.cpp
    store/version.cpp)
set_target_properties(khaoz_native_worlddata_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_native_worlddata_objects PRIVATE "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_native_worlddata_objects PRIVATE khaoz_native_warnings Threads::Threads)
target_link_libraries(khaoz_native_objects INTERFACE $<TARGET_OBJECTS:khaoz_native_worlddata_objects>)
target_include_directories(khaoz_native_objects INTERFACE "${CMAKE_CURRENT_SOURCE_DIR}/include")
if(MSVC)
    set(worlddata_fp_options /fp:precise)
    target_compile_options(khaoz_native_worlddata_objects PRIVATE /EHsc)
else()
    set(worlddata_fp_options -ffp-contract=off)
endif()
target_compile_options(khaoz_native_worlddata_objects PRIVATE ${worlddata_fp_options})

if(BUILD_TESTING)
    add_library(khaoz_native_worlddata_tests OBJECT
        "${PROJECT_SOURCE_DIR}/tests/test_worldstore.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_worldmath.cpp")
    target_include_directories(khaoz_native_worlddata_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/src" "${PROJECT_SOURCE_DIR}/include" "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_link_libraries(khaoz_native_worlddata_tests PRIVATE
        khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_worlddata_tests PRIVATE ${worlddata_fp_options})
    if(MSVC)
        target_compile_options(khaoz_native_worlddata_tests PRIVATE /EHsc)
    endif()
    target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_native_worlddata_tests>)
    khaoz_add_doctest(worlddata.Store 12 --test-suite=worldstore)
    khaoz_add_doctest(worlddata.Math 3 --test-suite=math)

    add_executable(khaoz_native_worldstore_layout_fixture "${PROJECT_SOURCE_DIR}/tests/worldstore_layout_fixture.c")
    target_link_libraries(khaoz_native_worldstore_layout_fixture PRIVATE khaoz_native khaoz_native_warnings)
    if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
        set_property(TARGET khaoz_native_worldstore_layout_fixture PROPERTY LINKER_LANGUAGE CXX)
    endif()
    set_target_properties(khaoz_native_worldstore_layout_fixture PROPERTIES
        RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
    add_test(NAME worlddata.Layout COMMAND khaoz_native_worldstore_layout_fixture)
endif()

add_subdirectory(math)
