#pragma once

#include <string>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::tiles {

using file_text_snapshot = std::variant<std::string_view, std::string>;

[[nodiscard]] file_text_snapshot decode_file_text(std::string_view bytes);
[[nodiscard]] std::string_view text_view(const file_text_snapshot& text);

} // namespace khaoz::worlddata::tiles
