#pragma once

#include <cstddef>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata {

using byte_span = std::span<const std::byte>;

[[nodiscard]] bool decode_base64(std::string_view text, std::vector<std::byte>& bytes);
[[nodiscard]] std::string encode_base64(byte_span bytes);

}
