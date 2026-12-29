#pragma once

#include "../common/siphash.hpp"
#include "tag_run.hpp"

#include <cstddef>
#include <iterator>
#include <optional>
#include <ranges>
#include <span>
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
    explicit text_ref(std::optional<std::u16string_view> text) noexcept {
        if (text)
            held_ = *text;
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
    class iterator {
      public:
        using value_type = text_ref;
        using difference_type = std::ptrdiff_t;

        iterator() = default;
        explicit iterator(const nullable_manifest_text* text) noexcept : current_(text) {}
        explicit iterator(tag_run::iterator tag) noexcept : current_(tag) {}

        [[nodiscard]] value_type operator*() const noexcept {
            if (const auto* text = std::get_if<const nullable_manifest_text*>(&current_))
                return text_ref(**text);
            const auto* tag = std::get_if<tag_run::iterator>(&current_);
            return tag ? text_ref(**tag) : text_ref{};
        }

        iterator& operator++() noexcept {
            if (auto* text = std::get_if<const nullable_manifest_text*>(&current_))
                ++*text;
            else if (auto* tag = std::get_if<tag_run::iterator>(&current_))
                ++*tag;
            return *this;
        }
        void operator++(int) noexcept { ++*this; }
        [[nodiscard]] bool operator==(const iterator&) const = default;

      private:
        std::variant<const nullable_manifest_text*, tag_run::iterator> current_;
    };

    tags_ref() = default;
    explicit tags_ref(const std::optional<manifest_text_rows>& tags) noexcept : held_(tags ? &*tags : nullptr) {}
    explicit tags_ref(std::optional<tag_run> tags) noexcept {
        if (tags)
            held_ = *tags;
    }

    /// False for a null list only.
    [[nodiscard]] explicit operator bool() const noexcept {
        return std::holds_alternative<tag_run>(held_) || legacy_rows();
    }
    [[nodiscard]] std::size_t size() const noexcept {
        if (const auto* run = std::get_if<tag_run>(&held_))
            return run->size();
        const auto* rows = legacy_rows();
        return rows ? rows->size() : 0;
    }
    /// The tags in their order. A null list has none.
    [[nodiscard]] auto texts() const noexcept {
        if (const auto* run = std::get_if<tag_run>(&held_))
            return std::ranges::subrange(iterator(run->begin()), iterator(run->end()));
        const auto* rows = legacy_rows();
        const auto values = rows ? std::span(*rows) : std::span<const nullable_manifest_text>{};
        return std::ranges::subrange(iterator(values.data()), iterator(values.data() + values.size()));
    }

  private:
    [[nodiscard]] const manifest_text_rows* legacy_rows() const noexcept {
        const auto* rows = std::get_if<const manifest_text_rows*>(&held_);
        return rows ? *rows : nullptr;
    }

    std::variant<const manifest_text_rows*, tag_run> held_;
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
    ordinal_hash() : key_(process_text_key()) {}
    explicit ordinal_hash(siphash_key key) noexcept : key_(key) {}
    [[nodiscard]] std::size_t operator()(std::u16string_view units) const noexcept;
    [[nodiscard]] std::size_t operator()(utf8_key key) const noexcept;

  private:
    siphash_key key_;
};

[[nodiscard]] inline const std::string& file_text(const manifest_text& value) { return std::get<std::string>(value); }

[[nodiscard]] inline std::optional<std::string_view> file_text(const nullable_manifest_text& value) {
    if (!value)
        return std::nullopt;
    return file_text(*value);
}

} // namespace khaoz::worlddata::tiles
