#pragma once

#include "khaoz/khaoz_core.h"
#include "last_error.hpp"
#include "upper_halves.hpp"

#include <exception>
#include <new>
#include <utility>

namespace khaoz::abi {

template <class F> khaoz_status guard(F&& body) noexcept {
    clear_upper_halves();
    try {
        return std::forward<F>(body)();
    } catch (const std::bad_alloc& error) {
        set_last_error(error.what());
        return KHAOZ_ERROR_OUT_OF_MEMORY;
    } catch (const std::exception& error) {
        set_last_error(error.what());
        return KHAOZ_ERROR_INTERNAL;
    } catch (...) {
        set_last_error("Unknown C++ exception");
        return KHAOZ_ERROR_INTERNAL;
    }
}

} // namespace khaoz::abi
