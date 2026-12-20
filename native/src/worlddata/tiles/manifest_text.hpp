#pragma once

#include <optional>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::tiles {

using manifest_text = std::variant<std::string, std::u16string>;
using nullable_manifest_text = std::optional<manifest_text>;
using manifest_text_rows = std::vector<nullable_manifest_text>;

[[nodiscard]] std::string_view trim_file_text(std::string_view text);
[[nodiscard]] std::optional<std::u16string> ordinal_key(const manifest_text& name);

[[nodiscard]] inline const std::string& file_text(const manifest_text& value) { return std::get<std::string>(value); }

[[nodiscard]] inline std::optional<std::string_view> file_text(const nullable_manifest_text& value) {
    if (!value)
        return std::nullopt;
    return file_text(*value);
}

} // namespace khaoz::worlddata::tiles
