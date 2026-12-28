#pragma once

#include <cstddef>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::tiles {

/// A text of a file in UTF-8, or UTF-16 units.
// libstdc++ destroys a variant of strings without looking whether its copy was finished, so a string is copied first
// and then moved in. The rule came with https://gcc.gnu.org/bugzilla/show_bug.cgi?id=87431.
class manifest_text : public std::variant<std::string, std::u16string> {
  public:
    using variant::variant;
    manifest_text() = default;
    manifest_text(const manifest_text& other) : variant(copy_of(other)) {}
    manifest_text(manifest_text&&) noexcept = default;
    manifest_text& operator=(const manifest_text& other) {
        variant::operator=(copy_of(other));
        return *this;
    }
    manifest_text& operator=(manifest_text&&) noexcept = default;
    ~manifest_text() = default;

  private:
    static variant copy_of(const variant& other) {
        return std::visit([](auto text) { return variant(std::move(text)); }, other);
    }
};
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
