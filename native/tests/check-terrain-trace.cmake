execute_process(COMMAND "${test_executable}" --khaoz-expect-cases=1 --test-suite=terrain_trace
                COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${CMAKE_COMMAND}" -E sha256sum terrain.actual.bin
                OUTPUT_VARIABLE actual COMMAND_ERROR_IS_FATAL ANY)
file(STRINGS fixtures/terrain/terrain.expected expected LIMIT_COUNT 1)
string(REGEX MATCH "^[0-9a-f]+" digest "${actual}")
if(NOT "sha256 ${digest}" STREQUAL expected)
    message(FATAL_ERROR "Terrain trace SHA-256 differs. Expected '${expected}', got 'sha256 ${digest}'.")
endif()
message(STATUS "Terrain trace SHA-256 ${digest}")
