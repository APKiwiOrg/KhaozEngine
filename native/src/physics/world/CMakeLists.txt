set(world_fp_boundaries world.cpp ordered_batch.cpp tick_publication.cpp worker_pool.cpp)
target_sources(khaoz_native_physics_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/world_abi.cpp"
    solver_allocator.cpp
    step_scratch.cpp
    ${world_fp_boundaries})

if(MSVC)
    set(world_fp_options "/FI${PROJECT_SOURCE_DIR}/src/common/fp_environment.hpp")
else()
    set(world_fp_options -frounding-math)
endif()

set_property(SOURCE ${world_fp_boundaries} TARGET_DIRECTORY khaoz_native_physics_objects
    APPEND PROPERTY COMPILE_OPTIONS ${world_fp_options})

if(BUILD_TESTING)
    set(world_tests "${PROJECT_SOURCE_DIR}/tests/test_physics_world.cpp")
    add_library(khaoz_native_physics_world_tests OBJECT "${world_tests}" "${PROJECT_SOURCE_DIR}/tests/test_fp_scope.cpp")
    target_include_directories(khaoz_native_physics_world_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_native_physics_world_tests PRIVATE
        Jolt khaoz_native_doctest khaoz_native_warnings Threads::Threads)
    target_compile_options(khaoz_native_physics_world_tests PRIVATE ${physics_precise_options} ${world_fp_options})
    target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_native_physics_world_tests>)
    target_sources(khaoz_native_abi_layout_fixture PRIVATE "${PROJECT_SOURCE_DIR}/tests/world_layout_fixture.c")
    add_library(khaoz_native_world_partial_fixture SHARED "${PROJECT_SOURCE_DIR}/tests/world_partial_fixture.c")
    target_include_directories(khaoz_native_world_partial_fixture PRIVATE "${PROJECT_SOURCE_DIR}/include")
    target_compile_definitions(khaoz_native_world_partial_fixture PRIVATE KHAOZ_NATIVE_FIXTURE_BUILD)
    target_link_libraries(khaoz_native_world_partial_fixture PRIVATE khaoz_native_warnings)
    set_target_properties(khaoz_native_world_partial_fixture PROPERTIES
        LIBRARY_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}" RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    add_executable(khaoz_native_physics_allocation "${PROJECT_SOURCE_DIR}/tests/test_physics_allocation.cpp")
    target_include_directories(khaoz_native_physics_allocation PRIVATE "${PROJECT_SOURCE_DIR}/src")
    # Links the objects of the checkpoint identity and no others, so a call from them into any other source fails here.
    target_sources(khaoz_native_physics_allocation PRIVATE
        $<TARGET_OBJECTS:khaoz_native_core_objects> $<TARGET_OBJECTS:khaoz_native_physics_objects>)
    target_include_directories(khaoz_native_physics_allocation PRIVATE "${PROJECT_SOURCE_DIR}/include")
    target_link_libraries(khaoz_native_physics_allocation PRIVATE khaoz_native_warnings Jolt Threads::Threads)
    target_compile_options(khaoz_native_physics_allocation PRIVATE ${physics_precise_options})
    add_test(NAME physics.ScratchAdmission COMMAND khaoz_native_physics_allocation scratch)
    add_test(NAME physics.DenseStaticQueryDoesNotAllocate COMMAND khaoz_native_physics_allocation dense-static-query)
    add_test(NAME physics.MeshSeamsDoNotAllocatePerTriangle COMMAND khaoz_native_physics_allocation mesh-seams)
    set(allocation_modes allocate reallocate aligned)
    if(UNIX)
        list(APPEND allocation_modes deferred-cancel)
    endif()
    foreach(mode IN LISTS allocation_modes)
        add_test(NAME "physics.AllocationFailure.${mode}" COMMAND "${CMAKE_COMMAND}"
            "-DPROBE=$<TARGET_FILE:khaoz_native_physics_allocation>" "-DMODE=${mode}"
            -P "${PROJECT_SOURCE_DIR}/tests/check_physics_allocation_failure.cmake")
    endforeach()
    if(APPLE)
        add_executable(khaoz_native_physics_allocation_first_touch
            "${PROJECT_SOURCE_DIR}/tests/test_physics_allocation_first_touch.cpp" solver_allocator.cpp)
        target_include_directories(khaoz_native_physics_allocation_first_touch PRIVATE "${PROJECT_SOURCE_DIR}/src")
        target_link_libraries(khaoz_native_physics_allocation_first_touch PRIVATE Jolt khaoz_native_warnings Threads::Threads)
        target_compile_options(khaoz_native_physics_allocation_first_touch
            PRIVATE ${physics_precise_options} -femulated-tls)
        add_test(NAME physics.AllocationFailure.first-touch COMMAND "${CMAKE_COMMAND}"
            "-DPROBE=$<TARGET_FILE:khaoz_native_physics_allocation_first_touch>" "-DMODE=first-touch"
            -P "${PROJECT_SOURCE_DIR}/tests/check_physics_allocation_failure.cmake")
    endif()
    khaoz_add_doctest(physics.World 13 --case-sensitive=true --test-suite=physics_world)
endif()
