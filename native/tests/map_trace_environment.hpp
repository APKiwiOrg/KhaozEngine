#pragma once

#include <cstdlib>
#include <optional>
#include <string>

namespace map_trace {

/// An environment variable of a trace run, such as the folder its rows go to.
[[nodiscard]] inline std::optional<std::string> environment(const char* name) {
#ifdef _MSC_VER
    // MSVC deprecates getenv (C4996), and _dupenv_s is its supported replacement.
    char* raw = nullptr;
    std::size_t size = 0;
    if (_dupenv_s(&raw, &size, name) != 0 || raw == nullptr)
        return std::nullopt;
    std::string value(raw);
    std::free(raw);
    return value;
#else
    const auto* value = std::getenv(name);
    return value == nullptr ? std::nullopt : std::optional<std::string>(value);
#endif
}

} // namespace map_trace
