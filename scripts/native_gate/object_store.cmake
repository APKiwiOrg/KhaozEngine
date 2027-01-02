# The gate includes this in the project, so that each compile goes through the launcher. A launcher of the rules stays out
# of compile_commands.json, whose readers see the commands of a plain build.
set(khaoz_object_launcher "${CMAKE_CURRENT_LIST_DIR}/object_store.sh" "${KHAOZ_OBJECT_STORE}" "${KHAOZ_OBJECT_TOOLS}"
    "${KHAOZ_OBJECT_SDK}" "${CMAKE_BINARY_DIR}" "${CMAKE_SOURCE_DIR}")
# A tool that compiles one object again reads here how this folder does it.
list(JOIN khaoz_object_launcher "\n" khaoz_object_record)
file(WRITE "${CMAKE_BINARY_DIR}/khaoz-object-launcher.txt" "${khaoz_object_record}\n")
list(TRANSFORM khaoz_object_launcher REPLACE "^(.*)$" "\"\\1\"")
list(JOIN khaoz_object_launcher " " khaoz_object_launcher)
set_property(GLOBAL PROPERTY RULE_LAUNCH_COMPILE "${khaoz_object_launcher}")
