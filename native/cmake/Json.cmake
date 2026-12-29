# yyjson and the reader of src/worlddata/json, built once for every domain that reads JSON.
set(json_vendor "${CMAKE_CURRENT_SOURCE_DIR}/third_party")
set(json_sources "${CMAKE_CURRENT_SOURCE_DIR}/src/worlddata/json")
if(MSVC)
    set(json_fp_options /fp:precise)
    set(json_fp_environment_options "/FI${CMAKE_CURRENT_SOURCE_DIR}/src/common/fp_environment.hpp")
else()
    set(json_fp_options -ffp-contract=off)
    set(json_fp_environment_options -frounding-math)
endif()

add_library(khaoz_yyjson STATIC "${json_vendor}/yyjson/src/yyjson.c")
set_target_properties(khaoz_yyjson PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_compile_definitions(khaoz_yyjson PUBLIC YYJSON_DISABLE_WRITER=1 YYJSON_DISABLE_UTILS=1)
target_compile_options(khaoz_yyjson PRIVATE ${json_fp_options})
target_include_directories(khaoz_yyjson SYSTEM PUBLIC "${json_vendor}/yyjson/src")

add_library(khaoz_native_json_objects OBJECT "${json_sources}/json_reader.cpp" "${json_sources}/token_reader.cpp")
set_target_properties(khaoz_native_json_objects PROPERTIES POSITION_INDEPENDENT_CODE ON)
target_include_directories(khaoz_native_json_objects PRIVATE
    "${CMAKE_CURRENT_SOURCE_DIR}/include" "${CMAKE_CURRENT_SOURCE_DIR}/src")
target_include_directories(khaoz_native_json_objects SYSTEM PRIVATE "${json_vendor}/fast_float/include")
target_link_libraries(khaoz_native_json_objects PRIVATE khaoz_native_warnings khaoz_yyjson)
if(MSVC)
    target_compile_options(khaoz_native_json_objects PRIVATE /EHsc)
endif()
target_compile_options(khaoz_native_json_objects PRIVATE ${json_fp_options})
# The reader restores the floating point environment of its caller.
set_property(SOURCE "${json_sources}/json_reader.cpp" APPEND PROPERTY COMPILE_OPTIONS ${json_fp_environment_options})
target_link_libraries(khaoz_native_objects INTERFACE
    $<TARGET_OBJECTS:khaoz_native_json_objects> $<LINK_ONLY:khaoz_yyjson>)
