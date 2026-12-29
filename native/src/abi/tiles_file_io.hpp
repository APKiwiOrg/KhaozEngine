#pragma once

#include "tiles_outputs.hpp"

#include <array>
#include <optional>
#include <string>

namespace khaoz::worlddata::tiles {

[[nodiscard]] inline output_range text_buffer(const khaoz_tiles_text_view& text) noexcept {
    return output_range(text.units, text.count);
}

[[nodiscard]] inline std::optional<std::u16string> read_file_text(const khaoz_tiles_text_view& text) {
    if (text.present != 1 || !std::ranges::all_of(text.reserved, [](uint8_t byte) { return byte == 0; }) ||
        !text_buffer(text).valid)
        return std::nullopt;
    if (text.count == 0)
        return std::u16string{};
    return std::u16string(text.units, text.units + text.count);
}

[[nodiscard]] inline std::optional<std::u16string> read_file_path(const khaoz_tiles_file_path& input) {
    auto path = read_file_text(input.path);
    if (!path || path->empty() || path->find(u'\0') != std::u16string::npos)
        return std::nullopt;
    return path;
}

[[nodiscard]] inline std::array<output_range, 2> path_ranges(const khaoz_tiles_file_path* input) noexcept {
    return {output_range(input), sized_descriptor(input) ? text_buffer(input->path) : output_range{}};
}

} // namespace khaoz::worlddata::tiles
