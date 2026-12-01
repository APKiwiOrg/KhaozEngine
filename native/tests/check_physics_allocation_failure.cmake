execute_process(COMMAND "${PROBE}" "${MODE}" RESULT_VARIABLE result ERROR_VARIABLE diagnostic)
if(NOT result STREQUAL "1" OR NOT diagnostic MATCHES "KhaozEngine physics: Jolt allocation failed")
    message(FATAL_ERROR "Expected fatal Jolt allocation diagnostic for ${MODE}, got exit ${result}: ${diagnostic}")
endif()
