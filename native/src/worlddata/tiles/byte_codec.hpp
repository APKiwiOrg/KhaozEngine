#pragma once

#include "../common/base64.hpp"
#include "../common/sha256.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles {

[[nodiscard]] inline std::string digest_hex(const digest256& digest) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string text;
    text.reserve(digest.size() * 2);
    for (auto value : digest) {
        const auto byte = std::to_integer<unsigned>(value);
        text.push_back(digits[byte >> 4u]);
        text.push_back(digits[byte & 0x0fu]);
    }
    return text;
}

struct layer_byte_field {
    std::string_view layer_name;
    std::optional<std::string_view> source_name;
    std::optional<std::int32_t> plane;

    bool operator==(const layer_byte_field&) const = default;
};

enum class layer_byte_error : std::uint8_t { malformed_base64, wrong_byte_count };

struct layer_byte_refusal {
    layer_byte_error reason;
    layer_byte_field field;
    std::size_t expected_bytes;
    std::optional<std::size_t> actual_bytes;
};

[[nodiscard]] inline std::optional<layer_byte_refusal> decode_layer_base64(std::string_view text,
                                                                           layer_byte_field field,
                                                                           std::size_t expected_bytes,
                                                                           std::vector<std::byte>& bytes) {
    std::vector<std::byte> decoded;
    if (!decode_base64(text, decoded))
        return layer_byte_refusal{layer_byte_error::malformed_base64, field, expected_bytes, std::nullopt};
    if (decoded.size() != expected_bytes)
        return layer_byte_refusal{layer_byte_error::wrong_byte_count, field, expected_bytes, decoded.size()};

    bytes = std::move(decoded);
    return std::nullopt;
}

} // namespace khaoz::worlddata::tiles
