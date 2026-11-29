target_sources(khaoz_native_objects PRIVATE
    "${PROJECT_SOURCE_DIR}/src/abi/world_abi.cpp"
    world.cpp
    ordered_batch.cpp
    tick_publication.cpp
    worker_pool.cpp
)

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_physics_world.cpp")
    target_link_libraries(khaoz_native_tests PRIVATE Jolt)
    add_test(NAME physics_world COMMAND khaoz_native_tests --test-suite=physics_world)
endif()
