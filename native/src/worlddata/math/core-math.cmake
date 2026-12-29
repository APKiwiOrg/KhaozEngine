# worlddata and render both link this, so it is defined once whichever of them a build selects.
# The file list stays out of the scope that SDL is configured in, because SDL's kept answers count every variable there.
block()
    include("${CMAKE_CURRENT_LIST_DIR}/core-math-sources.cmake")
    if(MSVC)
        include("${CMAKE_CURRENT_LIST_DIR}/core-math-windows.cmake")
    else()
        add_library(khaoz_core_math STATIC ${core_math_sources})
        set_target_properties(khaoz_core_math PROPERTIES C_EXTENSIONS ON POSITION_INDEPENDENT_CODE ON)
        target_compile_options(khaoz_core_math PRIVATE -ffp-contract=off)
    endif()
    target_link_libraries(khaoz_native_objects INTERFACE khaoz_core_math)
endblock()
