target_sources(khaoz_render_objects PRIVATE canvas/canvas_abi.cpp canvas/canvas_images.cpp canvas/canvas_plan.cpp
    canvas/canvas_primitive.cpp canvas/canvas_scope.cpp canvas/canvas_state.cpp canvas/canvas_transform.cpp
    canvas/canvas_layers.cpp canvas/canvas_layer_layout.cpp canvas/canvas_layer_targets.cpp canvas/canvas_passes.cpp)
set_source_files_properties(canvas/canvas_plan.cpp canvas/canvas_primitive.cpp canvas/canvas_scope.cpp canvas/canvas_transform.cpp canvas/canvas_layers.cpp canvas/canvas_layer_layout.cpp PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_canvas_plan.cpp")
    khaoz_add_doctest(render.Cpu.CanvasPlan 8 --test-suite=CanvasPlan)
endif()
