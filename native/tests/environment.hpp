#pragma once

#include <cstddef>
#include <cstdlib>
#include <string>

namespace khaoz::test {

// The variable of the environment, empty without it.
inline std::string env_value(const char* name) {
#if defined(_WIN32)
    // MSVC deprecates getenv (C4996), and _dupenv_s is its supported replacement.
    char* raw = nullptr;
    std::size_t size = 0;
    std::string value;
    if (_dupenv_s(&raw, &size, name) == 0 && raw != nullptr)
        value = raw;
    std::free(raw);
    return value;
#else
    const char* raw = std::getenv(name);
    return raw != nullptr ? std::string(raw) : std::string();
#endif
}

} // namespace khaoz::test
