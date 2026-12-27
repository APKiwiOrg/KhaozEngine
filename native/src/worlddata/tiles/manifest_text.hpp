#pragma once

#include <cstddef>
#include <optional>
#include <ranges>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::tiles {

using manifest_text = std::variant<std::string, std::u16string>;
using nullable_manifest_text = std::optional<manifest_text>;
using manifest_text_rows = std::vector<nullable_manifest_text>;

/// A text of a row, borrowed from its owner: null, the UTF-8 of a file or UTF-16 units.
class text_ref {
  public:
    text_ref() = default;
    explicit text_ref(const manifest_text& text) noexcept {
        if (const auto* bytes = std::get_if<std::string>(&text))
            held_ = std::string_view(*bytes);
        else if (const auto* units = std::get_if<std::u16string>(&text))
            held_ = std::u16string_view(*units);
    }
    explicit text_ref(const nullable_manifest_text& text) noexcept {
        if (text)
            *this = text_ref(*text);
    }

    /// False for null only, so an empty text is true.
    [[nodiscard]] explicit operator bool() const noexcept { return !std::holds_alternative<std::monostate>(held_); }
    /// The bytes of a text out of a file, otherwise null.
    [[nodiscard]] const std::string_view* bytes() const noexcept { return std::get_if<std::string_view>(&held_); }
    /// The units of a text that came as UTF-16, otherwise null.
    [[nodiscard]] const std::u16string_view* units() const noexcept { return std::get_if<std::u16string_view>(&held_); }

  private:
    std::variant<std::monostate, std::string_view, std::u16string_view> held_;
};

/// The tags of a row, borrowed from their owner. A null list and an empty one stay two things.
class tags_ref {
  public:
    tags_ref() = default;
    explicit tags_ref(const std::optional<manifest_text_rows>& tags) noexcept : rows_(tags ? &*tags : nullptr) {}

    /// False for a null list only.
    [[nodiscard]] explicit operator bool() const noexcept { return rows_ != nullptr; }
    [[nodiscard]] std::size_t size() const noexcept { return rows_ ? rows_->size() : 0; }
    /// The tags in their order. A null list has none.
    [[nodiscard]] auto texts() const {
        const auto held = rows_ ? std::span<const nullable_manifest_text>(*rows_)
                                : std::span<const nullable_manifest_text>{};
        return held | std::views::transform([](const nullable_manifest_text& tag) { return text_ref(tag); });
    }

  private:
    const manifest_text_rows* rows_ = nullptr;
};

[[nodiscard]] std::string_view trim_file_text(std::string_view text);
/// The UTF-16 units that a text compares and hashes by. Nothing for null and for malformed UTF-8.
[[nodiscard]] std::optional<std::u16string> ordinal_key(const text_ref& name);
[[nodiscard]] std::optional<std::u16string> ordinal_key(const manifest_text& name);
/// Ordinal equality. The encoding alone does not decide it, because units can hold well-formed text too.
[[nodiscard]] bool same_text(const text_ref& left, const text_ref& right) noexcept;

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
