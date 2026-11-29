add_executable(khaoz_native_abi_header abi_header.c)
target_link_libraries(khaoz_native_abi_header PRIVATE khaoz_native)
add_test(NAME abi.AbiHeaderIsC11 COMMAND khaoz_native_abi_header)
set_tests_properties(abi.AbiHeaderIsC11 PROPERTIES ENVIRONMENT_MODIFICATION "PATH=path_list_prepend:$<TARGET_FILE_DIR:khaoz_native>")

add_library(khaoz_native_doctest INTERFACE)
target_include_directories(khaoz_native_doctest SYSTEM INTERFACE "${PROJECT_SOURCE_DIR}/third_party/doctest")

add_executable(khaoz_native_tests test_abi_guard.cpp)
target_include_directories(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_native_tests PRIVATE khaoz_native_objects khaoz_native_doctest Threads::Threads)
add_test(NAME khaoz_native_abi COMMAND khaoz_native_tests)

add_library(khaoz_native_stale_abi_fixture SHARED stale_abi_fixture.cpp)
add_library(khaoz_native_abi_layout_fixture SHARED abi_layout_fixture.c)
foreach(fixture khaoz_native_stale_abi_fixture khaoz_native_abi_layout_fixture)
    target_include_directories(${fixture} PRIVATE "${PROJECT_SOURCE_DIR}/include")
    target_compile_definitions(${fixture} PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    set_target_properties(${fixture} PROPERTIES
        LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
        RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
    )
endforeach()
