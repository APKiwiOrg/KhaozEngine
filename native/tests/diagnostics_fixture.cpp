#include "abi/last_error.hpp"
#include "khaoz/khaoz_core.h"

extern "C" KHAOZ_API void KHAOZ_CALL khaoz_test_set_last_error(const char* message) {
    khaoz::abi::set_last_error(message);
}
