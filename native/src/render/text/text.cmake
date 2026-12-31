target_sources(khaoz_render_objects PRIVATE text/call_memory.cpp text/contour.cpp text/font.cpp text/font_refusal.cpp
    text/font_registry.cpp text/font_tables.cpp text/height_fit.cpp text/letter_blur.cpp text/letter_pages.cpp text/line_breaker.cpp text/outer_path.cpp text/paragraph.cpp text/pen.cpp text/piece_pen.cpp text/text_abi.cpp text/truetype.cpp)
target_include_directories(khaoz_render_objects SYSTEM PRIVATE "${PROJECT_SOURCE_DIR}/third_party/stb")
set_source_files_properties(text/text_abi.cpp PROPERTIES COMPILE_OPTIONS "${render_fp_environment}")
set_source_files_properties(text/contour.cpp text/font.cpp text/height_fit.cpp text/letter_blur.cpp text/letter_pages.cpp text/line_breaker.cpp text/outer_path.cpp text/paragraph.cpp text/pen.cpp text/piece_pen.cpp text/truetype.cpp
    PROPERTIES COMPILE_OPTIONS "${render_packer_fp}")

if(BUILD_TESTING)
    target_sources(khaoz_native_tests PRIVATE "${PROJECT_SOURCE_DIR}/tests/test_text_font.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_font_tables.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_heights.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_lines.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_strokes.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_edges.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_paragraph.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_pages.cpp")
    khaoz_add_doctest(render.Cpu.TextEdges 7 --test-suite=TextEdges)
    khaoz_add_doctest(render.Cpu.TextFont 17 --test-suite=TextFont)
    khaoz_add_doctest(render.Cpu.TextHeights 12 --test-suite=TextHeights)
    khaoz_add_doctest(render.Cpu.TextLines 9 --test-suite=TextLines)
    khaoz_add_doctest(render.Cpu.TextPages 4 --test-suite=TextPages)
    khaoz_add_doctest(render.Cpu.TextParagraph 10 --test-suite=TextParagraph)
    khaoz_add_doctest(render.Cpu.TextStrokes 6 --test-suite=TextStrokes)

    # Its own program, because it replaces operator new to make allocations fail.
    add_executable(khaoz_text_memory_tests
        "${PROJECT_SOURCE_DIR}/tests/doctest_main.cpp" "${PROJECT_SOURCE_DIR}/tests/counted_allocations.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_memory.cpp")
    set_target_properties(khaoz_text_memory_tests PROPERTIES RUNTIME_OUTPUT_DIRECTORY "${PROJECT_BINARY_DIR}")
    target_include_directories(khaoz_text_memory_tests PRIVATE "${PROJECT_SOURCE_DIR}/src")
    target_link_libraries(khaoz_text_memory_tests PRIVATE khaoz_native_objects khaoz_native_doctest khaoz_native_warnings)
    khaoz_add_doctest(render.Cpu.TextMemory 3 TARGET khaoz_text_memory_tests --test-suite=TextMemory)

    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_text_font.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_font_tables.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_heights.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_lines.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_strokes.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_edges.cpp" "${PROJECT_SOURCE_DIR}/tests/test_text_paragraph.cpp"
        "${PROJECT_SOURCE_DIR}/tests/test_text_pages.cpp"
        TARGET_DIRECTORY khaoz_native_tests APPEND PROPERTY COMPILE_DEFINITIONS
        "KHAOZ_REPOSITORY_ROOT=\"${PROJECT_SOURCE_DIR}/..\"")
    set_property(SOURCE "${PROJECT_SOURCE_DIR}/tests/test_text_memory.cpp" TARGET_DIRECTORY khaoz_text_memory_tests
        APPEND PROPERTY COMPILE_DEFINITIONS "KHAOZ_REPOSITORY_ROOT=\"${PROJECT_SOURCE_DIR}/..\"")
endif()
