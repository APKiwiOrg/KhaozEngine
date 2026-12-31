# Metal truncates the files of its shader cache while another process has them mapped, and windows share the window
# server, the cursor and the pasteboard. So CTest runs these cases one at a time, beside any others. The Vulkan driver
# of a Mac is MoltenVK, which compiles its shaders with Metal.
function(khaoz_lock_mac_display name)
    if(name MATCHES "^(gpu|render)[.]Metal[.]|[.]Cocoa" OR
            (CMAKE_SYSTEM_NAME STREQUAL "Darwin" AND name MATCHES "^(gpu[.](Device|Wait)|render[.]Device)[.]"))
        set_tests_properties("${name}" PROPERTIES RESOURCE_LOCK mac-display)
    endif()
endfunction()

function(khaoz_add_doctest name expected_cases)
    cmake_parse_arguments(PARSE_ARGV 2 test "" "TARGET;PORTABLE" "")
    if(NOT DEFINED test_TARGET)
        set(test_TARGET khaoz_native_tests)
    endif()
    set(options "--khaoz-expect-cases=${expected_cases}" ${test_UNPARSED_ARGUMENTS})
    add_test(NAME "${name}" COMMAND ${test_TARGET} ${options})
    khaoz_lock_mac_display("${name}")
    if(DEFINED test_PORTABLE)
        string(JOIN " " arguments ${options})
        file(APPEND "${test_PORTABLE}" "add_test(${name} ./${test_TARGET} ${arguments})\n")
    endif()
endfunction()
