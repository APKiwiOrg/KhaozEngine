#include "abi/abi_guard.hpp"

#include <stdexcept>

extern "C" KHAOZ_API khaoz_status KHAOZ_CALL khaoz_test_record_exception(const char* message) {
    return khaoz::abi::guard([message]() -> khaoz_status { throw std::runtime_error(message); });
}
