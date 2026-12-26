#pragma once

#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata {

using byte_span = std::span<const std::byte>;

enum class base64_mode : std::uint8_t { convert, json_byte_array };

[[nodiscard]] bool decode_base64(std::string_view text, std::vector<std::byte>& bytes,
                                 base64_mode mode = base64_mode::convert);
void append_base64(std::string& text, byte_span bytes);
void append_base64_escaped_plus(std::string& text, byte_span bytes);
[[nodiscard]] std::string encode_base64(byte_span bytes);

} // namespace khaoz::worlddata
