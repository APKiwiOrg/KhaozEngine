set(core_math_root "${CMAKE_CURRENT_LIST_DIR}/../../../third_party/core-math/src")
set(core_math_sources)
foreach(name acos cos exp log2 pow sin)
    list(APPEND core_math_sources
        "${core_math_root}/binary32/${name}/${name}f.c"
        "${core_math_root}/binary64/${name}/${name}.c")
endforeach()
