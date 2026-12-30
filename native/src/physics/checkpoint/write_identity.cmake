# Saved checkpoints hold this value, so the order and the form of what it hashes stay as they are.
set(inputs "")
foreach(piece RANGE ${LAST_PIECE})
    file(READ "identity/${piece}.hashes" hashes)
    string(APPEND inputs "${hashes}")
endforeach()
# Read here and not during the configure, so that an updated compiler counts without one.
file(SHA256 "${COMPILER}" compiler)
string(SHA256 compiler "${compiler}")
file(READ "${FOLDER}/checkpoint_settings.txt" settings)
string(SHA256 identity "${inputs}${compiler}${settings}")
file(CONFIGURE OUTPUT "${FOLDER}/checkpoint_build.hpp"
     CONTENT "#define KHAOZ_CHECKPOINT_BUILD \"${identity}\"\n" @ONLY)
