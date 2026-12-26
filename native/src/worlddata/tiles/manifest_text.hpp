#pragma once

#include <cstddef>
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

/// Well-formed UTF-8 that compares and hashes as the UTF-16 units of its ordinal key, without building them.
struct utf8_key {
    std::string_view bytes;

    [[nodiscard]] bool operator==(std::u16string_view units) const noexcept;
};

struct ordinal_hash {
    using is_transparent = void;
    [[nodiscard]] std::size_t operator()(std::u16string_view units) const noexcept;
    [[nodiscard]] std::size_t operator()(utf8_key key) const noexcept;
};

[[nodiscard]] inline const std::string& file_text(const manifest_text& value) { return std::get<std::string>(value); }

[[nodiscard]] inline std::optional<std::string_view> file_text(const nullable_manifest_text& value) {
    if (!value)
        return std::nullopt;
    return file_text(*value);
}

} // namespace khaoz::worlddata::tiles
