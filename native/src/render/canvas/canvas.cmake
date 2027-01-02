target_sources(khaoz_render_objects PRIVATE canvas/canvas_abi.cpp canvas/canvas_images.cpp canvas/canvas_plan.cpp
    canvas/canvas_primitive.cpp canvas/canvas_rows.cpp canvas/canvas_scope.cpp canvas/canvas_state.cpp canvas/canvas_transform.cpp
    canvas/canvas_layers.cpp canvas/canvas_layer_layout.cpp canvas/canvas_layer_targets.cpp canvas/canvas_passes.cpp
    canvas/canvas_text.cpp canvas/canvas_uploads.cpp canvas/canvas_quads.cpp canvas/canvas_quad_area.cpp canvas/canvas_copy.cpp)
set_source_files_properties(canvas/canvas_plan.cpp canvas/canvas_state.cpp
    PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")
set_source_files_properties(canvas/canvas_primitive.cpp canvas/canvas_scope.cpp canvas/canvas_transform.cpp
    canvas/canvas_layers.cpp canvas/canvas_layer_layout.cpp canvas/canvas_text.cpp canvas/canvas_quads.cpp canvas/canvas_quad_area.cpp canvas/canvas_copy.cpp PROPERTIES COMPILE_OPTIONS "${render_packer_fp}")

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_canvas_plan.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_list.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_quads.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_piece_repairs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_text.cpp" "${PROJECT_SOURCE_DIR}/tests/test_canvas_at_rest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_device_inputs.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_device_lifetime.cpp")
    khaoz_add_doctest(render.Cpu.CanvasAtRest 6 --test-suite=CanvasAtRest)
    khaoz_add_doctest(render.Cpu.CanvasList 9 --test-suite=CanvasList)
    khaoz_add_doctest(render.Cpu.CanvasPlan 17 --test-suite=CanvasPlan)
    khaoz_add_doctest(render.Cpu.CanvasPieceRepairs 9 --test-suite=CanvasPieceRepairs)
    khaoz_add_doctest(render.Cpu.CanvasQuads 8 --test-suite=CanvasQuads)
    khaoz_add_doctest(render.Cpu.CanvasText 15 --test-suite=CanvasText)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_canvas_text.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_at_rest.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_device_lifetime.cpp" TARGET_DIRECTORY khaoz_native_tests
        APPEND PROPERTY COMPILE_DEFINITIONS "KHAOZ_REPOSITORY_ROOT=\"${PROJECT_SOURCE_DIR}/..\"")

    add_executable(khaoz_canvas_memory_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_canvas_memory.cpp")
    set_target_properties(khaoz_canvas_memory_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_canvas_memory_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_canvas_memory_tests PRIVATE khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_canvas_memory.cpp" TARGET_DIRECTORY khaoz_canvas_memory_tests
        APPEND PROPERTY COMPILE_DEFINITIONS "KHAOZ_REPOSITORY_ROOT=\"${PROJECT_SOURCE_DIR}/..\"")
    khaoz_add_doctest(render.Cpu.CanvasWarmMemory 4 TARGET khaoz_canvas_memory_tests --test-suite=CanvasMemory)
endif()
