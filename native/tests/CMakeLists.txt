add_executable(khaoz_native_abi_header abi_header.c)
target_link_libraries(khaoz_native_abi_header PRIVATE khaoz_native khaoz_native_warnings)
if(CMAKE_CXX_FLAGS MATCHES "(^| )-fsanitize=([^ ]*,)?undefined(,| |$)")
    # The C++ linker driver supplies UBSan's vptr runtime.
    set_property(TARGET khaoz_native_abi_header PROPERTY LINKER_LANGUAGE CXX)
endif()
# Windows resolves an imported DLL beside the executable, and a miss blocks on a loader error dialog.
set_target_properties(khaoz_native_abi_header PROPERTIES RUNTIME_OUTPUT_DIRECTORY "$<TARGET_FILE_DIR:khaoz_native>")
add_test(NAME abi.AbiHeaderIsC11 COMMAND khaoz_native_abi_header)

add_library(khaoz_native_doctest INTERFACE)
target_include_directories(khaoz_native_doctest SYSTEM INTERFACE "${PROJECT_SOURCE_DIR}/third_party/doctest")

add_executable(khaoz_native_tests doctest_main.cpp test_abi_guard.cpp $<$<PLATFORM_ID:Windows>:test_crash_report.cpp>)
set_target_properties(khaoz_native_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
target_include_directories(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_native_tests PRIVATE khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)
function(khaoz_add_doctest name expected_cases)
    cmake_parse_arguments(PARSE_ARGV 2 test "" "TARGET;PORTABLE" "")
    if(NOT DEFINED test_TARGET)
        set(test_TARGET khaoz_native_tests)
    endif()
    set(options "--khaoz-expect-cases=${expected_cases}" ${test_UNPARSED_ARGUMENTS})
    add_test(NAME "${name}" COMMAND ${test_TARGET} ${options})
    if(DEFINED test_PORTABLE)
        string(JOIN " " arguments ${options})
        file(APPEND "${test_PORTABLE}" "add_test(${name} ./${test_TARGET} ${arguments})\n")
    endif()
endfunction()

khaoz_add_doctest(khaoz_native_abi nonempty --test-suite=abi)
khaoz_add_doctest(doctest.RefusesEmptySelection nonempty --test-suite=abi --test-case=khaoz-missing-case)
set_tests_properties(doctest.RefusesEmptySelection PROPERTIES WILL_FAIL TRUE)

add_library(khaoz_native_stale_abi_fixture SHARED stale_abi_fixture.cpp)
add_library(khaoz_native_abi_layout_fixture SHARED abi_layout_fixture.c render_layout_fixture.c assets_layout_fixture.c
    producers_layout_fixture.c)
add_library(khaoz_native_missing_export_fixture SHARED missing_export_fixture.c)
add_library(khaoz_native_missing_abi_fixture SHARED missing_abi_fixture.c)
add_library(khaoz_native_diagnostics_fixture SHARED diagnostics_fixture.cpp
    ../src/abi/abi_version.cpp ../src/abi/last_error.cpp ../src/abi/upper_halves.cpp)
target_include_directories(khaoz_native_diagnostics_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
target_link_libraries(khaoz_native_diagnostics_fixture PRIVATE Threads::Threads)

foreach(fixture khaoz_native_stale_abi_fixture khaoz_native_abi_layout_fixture
                khaoz_native_missing_export_fixture khaoz_native_diagnostics_fixture khaoz_native_missing_abi_fixture)
    target_link_libraries(${fixture} PRIVATE khaoz_native_warnings)
    target_include_directories(${fixture} PRIVATE "${PROJECT_SOURCE_DIR}/include")
    target_compile_definitions(${fixture} PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    set_target_properties(${fixture} PROPERTIES
        LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
        RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}"
    )
endforeach()
