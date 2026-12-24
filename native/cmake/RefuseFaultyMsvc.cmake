# MSVC 19.52 keeps the sign of a loop counter that starts below zero when it widens an unsigned 32-bit value,
# so a pair {-1, 0} passed in one register arrives as {-1, -1}.
function(khaoz_refuse_faulty_msvc)
    set(CMAKE_TRY_COMPILE_CONFIGURATION Release)
    try_run(KHAOZ_LOOP_COUNTER_RESULT KHAOZ_LOOP_COUNTER_COMPILED
        SOURCES "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/loop_counter_widening.cpp"
        COMPILE_OUTPUT_VARIABLE output)
    if(NOT KHAOZ_LOOP_COUNTER_COMPILED)
        message(FATAL_ERROR "The loop counter check does not compile:\n${output}")
    endif()
    if(KHAOZ_LOOP_COUNTER_RESULT EQUAL 1)
        message(FATAL_ERROR "MSVC ${CMAKE_CXX_COMPILER_VERSION} compiles a loop from a negative constant wrongly. "
            "Use the toolset named by msvc_toolset in native/ci/build-recipe.json.")
    elseif(NOT KHAOZ_LOOP_COUNTER_RESULT EQUAL 0)
        message(FATAL_ERROR "The loop counter check did not run: ${KHAOZ_LOOP_COUNTER_RESULT}")
    endif()
endfunction()
