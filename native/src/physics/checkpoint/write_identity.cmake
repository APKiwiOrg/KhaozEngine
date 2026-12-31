cmake_minimum_required(VERSION 3.28)

if(MULTI_CONFIG)
    set(multi_config --multi-config)
endif()
execute_process(
    COMMAND "${PYTHON}" -B "${CMAKE_CURRENT_LIST_DIR}/../../../scripts/write_checkpoint_identity.py"
        "${ROOT}" "${BUILD}" "${FOLDER}" "${COMPILER}" "${CONFIGURATION}" ${multi_config}
    COMMAND_ERROR_IS_FATAL ANY)
