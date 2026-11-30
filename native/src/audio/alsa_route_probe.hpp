#pragma once

#include <optional>
#include <string>

struct ma_context;

namespace khaoz::audio {

std::optional<std::string> read_alsa_route(ma_context& context) noexcept;

} // namespace khaoz::audio
