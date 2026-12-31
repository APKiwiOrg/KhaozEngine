# Producers read the world data. A library without that domain still exports every door.
if("worlddata" IN_LIST KHAOZ_NATIVE_DOMAINS)
    set(producer_sources producers/ground_cover_abi.cpp producers/terrain_chunk.cpp producers/terrain_chunk_abi.cpp
        producers/tile_ground_abi.cpp
        producers/tile_ground_feather.cpp producers/tile_ground_mesher.cpp producers/tile_ground_source.cpp
        producers/tile_ground_streams.cpp producers/tile_interior_raster.cpp producers/tile_interiors.cpp
        producers/tile_interiors_abi.cpp producers/window_plants_abi.cpp)
    target_include_directories(khaoz_render_objects PRIVATE "${PROJECT_SOURCE_DIR}/src/worlddata/include")
    set_source_files_properties(${producer_sources} PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")
else()
    set(producer_sources producers/unsupported_abi.cpp)
endif()
target_sources(khaoz_render_objects PRIVATE ${producer_sources})

# Foliage layout and merged props read no world data, so every render library answers them.
set(worldless_producer_sources producers/foliage_patches.cpp producers/foliage_patches_abi.cpp
    producers/prop_cluster.cpp producers/prop_cluster_abi.cpp)
set_source_files_properties(${worldless_producer_sources} PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")
target_sources(khaoz_render_objects PRIVATE ${worldless_producer_sources} producers/outline_normals.cpp
    producers/producer_results.cpp)

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_producers_foliage.cpp")
    khaoz_add_doctest(render.Cpu.ProducersFoliage 4 --test-suite=RenderProducersFoliage)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_producers_props.cpp")
    khaoz_add_doctest(render.Cpu.ProducersProps 7 --test-suite=RenderProducersProps)

    if("worlddata" IN_LIST KHAOZ_NATIVE_DOMAINS)
        target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_producers_terrain.cpp"
            "${PROJECT_SOURCE_DIR}/tests/test_render_producers_tile_ground.cpp")
        khaoz_add_doctest(render.Cpu.ProducersTerrain 3 --test-suite=RenderProducersTerrain)
        khaoz_add_doctest(render.Cpu.ProducersTileGround 1 --test-suite=RenderProducersTileGround)
        # Producer calculations and their reference tests use the render FP options.
        add_library(khaoz_render_producer_tests OBJECT
            "${PROJECT_SOURCE_DIR}/tests/test_render_producers_interiors.cpp"
            "${PROJECT_SOURCE_DIR}/tests/test_render_producers_window_plants.cpp")
        target_include_directories(khaoz_render_producer_tests PRIVATE "${PROJECT_SOURCE_DIR}/include"
            "${PROJECT_SOURCE_DIR}/src" "${PROJECT_SOURCE_DIR}/src/worlddata/include")
        target_link_libraries(khaoz_render_producer_tests PRIVATE
            khaoz_native_doctest khaoz_native_warnings Threads::Threads)
        target_compile_options(khaoz_render_producer_tests PRIVATE ${render_fp_environment})
        target_sources(khaoz_native_tests PRIVATE $<TARGET_OBJECTS:khaoz_render_producer_tests>)
        khaoz_add_doctest(render.Cpu.ProducersInteriors 4 --test-suite=RenderProducersInteriors)
        khaoz_add_doctest(render.Cpu.ProducersWindowPlants 7 --test-suite=RenderProducersWindowPlants)
        set_tests_properties(render.Cpu.ProducersWindowPlants PROPERTIES WORKING_DIRECTORY "${PROJECT_BINARY_DIR}")
        target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_render_producers_ground_cover.cpp")
        khaoz_add_doctest(render.Cpu.ProducersGroundCover 5 --test-suite=RenderProducersGroundCover)

        # Its own program, because it replaces operator new to make allocations fail.
        add_executable(khaoz_render_producer_memory_tests
            "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
            "${PROJECT_SOURCE_DIR}/tests/test_render_producers_memory.cpp")
        set_target_properties(khaoz_render_producer_memory_tests PROPERTIES
            RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
        target_include_directories(khaoz_render_producer_memory_tests PRIVATE
            "${PROJECT_SOURCE_DIR}/src" "${PROJECT_SOURCE_DIR}/src/worlddata/include")
        target_link_libraries(khaoz_render_producer_memory_tests PRIVATE
            khaoz_native_objects khaoz_native_doctest khaoz_native_warnings Threads::Threads)
        khaoz_add_doctest(render.Cpu.ProducersMemory 1 TARGET khaoz_render_producer_memory_tests
            --test-suite=RenderProducersMemory)
    endif()

    # The stub has its own executable, so every build proves it, with or without the world data.
    add_executable(khaoz_producers_unsupported_tests producers/unsupported_abi.cpp
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_render_producers_unsupported.cpp")
    set_target_properties(khaoz_producers_unsupported_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_producers_unsupported_tests PRIVATE
        "${PROJECT_SOURCE_DIR}/include" "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_producers_unsupported_tests PRIVATE khaoz_native_doctest khaoz_native_warnings)
    khaoz_add_doctest(render.Cpu.ProducersUnsupported 1 TARGET khaoz_producers_unsupported_tests)
endif()
