set(vendor "${PROJECT_SOURCE_DIR}/third_party")
add_library(khaoz_native_gpu_deps STATIC "${vendor}/volk/volk.c")
set_target_properties(khaoz_native_gpu_deps PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_native_gpu_deps SYSTEM PUBLIC
    "${vendor}/volk" "${vendor}/vulkan-headers/include" "${vendor}/vma/include")
target_compile_definitions(khaoz_native_gpu_deps PUBLIC
    VK_NO_PROTOTYPES VMA_STATIC_VULKAN_FUNCTIONS=0 VMA_DYNAMIC_VULKAN_FUNCTIONS=1)
target_link_libraries(khaoz_native_gpu_deps PUBLIC ${CMAKE_DL_LIBS})
target_link_libraries(khaoz_native_objects PRIVATE khaoz_native_gpu_deps)
target_sources(khaoz_native_objects PRIVATE
    gpu_api.cpp buffer_api.cpp queue_api.cpp
    vulkan/adapter.cpp vulkan/device.cpp vulkan/loader.cpp vulkan/memory.cpp vulkan/recording.cpp
    vulkan/submission.cpp vulkan/validation.cpp)

if(BUILD_TESTING)
    add_executable(khaoz_native_gpu_tests ../../tests/test_gpu.cpp)
    target_link_libraries(khaoz_native_gpu_tests PRIVATE khaoz_native khaoz_native_doctest khaoz_native_warnings)
    set_target_properties(khaoz_native_gpu_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")

    set(portable_ctest "${PROJECT_BINARY_DIR}/gpu-ctest/CTestTestfile.cmake")
    if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
        file(WRITE "${portable_ctest}" "")
    endif()

    function(add_gpu_suite name suite)
        list(JOIN ARGN "," cases)
        add_test(NAME "${name}" COMMAND khaoz_native_gpu_tests "--test-suite=${suite}" "--test-case=${cases}")
        if(name STREQUAL "gpu.Abi")
            set_tests_properties("${name}" PROPERTIES ENVIRONMENT
                "KHAOZ_NATIVE_VULKAN_LOADER=${PROJECT_BINARY_DIR}/uninstalled-gpu-loader.file")
        else()
            set_tests_properties("${name}" PROPERTIES LABELS gpu-driver)
            if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
                file(APPEND "${portable_ctest}" "add_test(${name} ./khaoz_native_gpu_tests --test-suite=${suite} --test-case=${cases})\n")
            endif()
        endif()
    endfunction()

    add_gpu_suite(gpu.Abi GpuAbi DescriptorSize DescriptorVersion InvalidDevice LoaderUnavailable)
    add_gpu_suite(gpu.Device GpuDevice HeadlessDevice BufferTransfer WrongOwner StaleHandle RecordedBufferSurvivesDisposal)

    if(UNIX)
        add_library(khaoz_gpu_wait_fixture SHARED ../../tests/gpu_wait_fixture.cpp vulkan/loader.cpp)
        target_include_directories(khaoz_gpu_wait_fixture PRIVATE "${PROJECT_SOURCE_DIR}/src")
        target_link_libraries(khaoz_gpu_wait_fixture PRIVATE khaoz_native_gpu_deps khaoz_native_warnings)
        set_target_properties(khaoz_gpu_wait_fixture PROPERTIES LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
        add_gpu_suite(gpu.Wait GpuWait InconclusiveWait)
        set_tests_properties(gpu.Wait PROPERTIES ENVIRONMENT
            "KHAOZ_NATIVE_VULKAN_LOADER=$<TARGET_FILE:khaoz_gpu_wait_fixture>")
        if(CMAKE_SYSTEM_NAME STREQUAL "Linux")
            file(APPEND "${portable_ctest}" [=[
set_tests_properties(gpu.Wait PROPERTIES ENVIRONMENT "KHAOZ_NATIVE_VULKAN_LOADER=./libkhaoz_gpu_wait_fixture.so")
]=])
        endif()
    endif()
endif()
