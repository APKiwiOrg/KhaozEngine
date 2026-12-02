#include "uniform_frames.hpp"

#include <cctype>
#include <cstdlib>
#include <memory>
#include <string>

namespace khaoz::vulkan {
namespace {

std::string frame_setting() {
    constexpr auto name = "KE_VULKAN_FRAMES_IN_FLIGHT";
#if defined(_WIN32)
    char* value{};
    size_t size{};
    if (_dupenv_s(&value, &size, name) != 0 || value == nullptr)
        return {};
    std::unique_ptr<char, decltype(&std::free)> owned(value, &std::free);
    return owned.get();
#else
    const char* value = std::getenv(name);
    return value == nullptr ? std::string{} : std::string{value};
#endif
}

uint32_t configured_frames() {
    constexpr uint32_t default_count = 3;
    const auto value = frame_setting();
    char* end{};
    const auto count = std::strtol(value.c_str(), &end, 10);
    while (*end != '\0' && std::isspace(static_cast<unsigned char>(*end)) != 0)
        ++end;
    return *end == '\0' && count >= 2 && count <= 16 ? static_cast<uint32_t>(count) : default_count;
}

} // namespace

uniform_frames::uniform_frames() : count_(configured_frames()) {}

} // namespace khaoz::vulkan
