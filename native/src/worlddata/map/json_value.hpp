#pragma once

#include "json_spans.hpp"

#include "../json/token_reader.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {

enum class json_kind : std::uint8_t { object, array, string, number, boolean, null };

/// A member name or a string as it stands in the file, escapes included.
struct raw_text {
    std::string_view raw;
    bool escaped = false;
    json::text_fault fault = json::text_fault::none;

    /// The UTF-8 text, or nothing where C# cannot read it.
    [[nodiscard]] std::optional<std::string> decoded() const;
};

/// Counts default encoder bytes using one bounded scratch buffer.
[[nodiscard]] std::size_t escaped_text_size(std::string_view text, std::string& scratch);
/// The byte count of the quoted text System.Text.Json writes for a text as it stands in the file.
[[nodiscard]] std::size_t compact_text_size(const raw_text& text, std::string& scratch);

class json_children;

/// One value of a text that is already checked, held as the shared reader just before it.
class json_value {
  public:
    /// The spans are those of the whole text and outlive the value. Without them each pass reads all that is inside.
    explicit json_value(const json::token_reader& before, const json_spans* spans = nullptr) noexcept
        : before_(before), spans_(spans) {}
    /// The single value of a whole text, comments and trailing commas allowed.
    [[nodiscard]] static json_value document(std::string_view text, const json_spans* spans = nullptr) {
        return json_value(json::token_reader(text), spans);
    }

    [[nodiscard]] json::token_reader tokens() const noexcept { return before_; }

    [[nodiscard]] json_kind kind() const;
    /// Only for a string.
    [[nodiscard]] raw_text string() const;
    /// Only for a number, its text as the file has it.
    [[nodiscard]] std::string_view number() const;
    /// Only for a boolean.
    [[nodiscard]] bool boolean() const;
    /// Whether JsonNode can copy every string and member name in this value into a converter.
    [[nodiscard]] bool has_readable_text() const;
    /// The byte count of the compact value System.Text.Json gives its converters.
    [[nodiscard]] std::int64_t compact_size() const;

    /// The same checked object without its first member.
    [[nodiscard]] json_value object_tail() const noexcept {
        auto result = *this;
        result.omit_first_member_ = true;
        return result;
    }

    /// Calls visit(name, value) for each member of an object, in the order of the file.
    template <typename Visit> void for_each_member(Visit&& visit) const {
        auto reader = before_;
        if (reader.read() != json::token::start_object)
            return;
        json_spans::cursor ends(spans_);
        if (omit_first_member_)
            skip_first_member(reader, ends);
        while (reader.read() == json::token::name) {
            const raw_text name{reader.text(), reader.escaped(), reader.fault()};
            json_value value(reader, spans_);
            value.keep(skip(reader, ends), reader);
            visit(name, std::as_const(value));
        }
    }

    /// Calls visit(index, value) for each element of an array.
    template <typename Visit> void for_each_element(Visit&& visit) const {
        auto reader = before_;
        if (reader.read() != json::token::start_array)
            return;
        json_spans::cursor ends(spans_);
        for (std::size_t index = 0;; ++index) {
            json_value value(reader, spans_);
            const auto first = skip(reader, ends);
            if (first == json::token::end_array)
                return;
            value.keep(first, reader);
            visit(index, std::as_const(value));
        }
    }

  private:
    friend class json_children;

    /// Reads or steps over one value and gives its first token.
    static json::token skip(json::token_reader& reader, json_spans::cursor& ends);
    /// Keeps what the pass has read of the value, so that no question about a scalar reads it again.
    void keep(json::token first, const json::token_reader& after) noexcept {
        first_ = first;
        if (first != json::token::start_object && first != json::token::start_array)
            scalar_ = {after.text(), after.escaped(), after.fault()};
    }
    static void skip_first_member(json::token_reader& reader, json_spans::cursor& ends);
    [[nodiscard]] json_value read() const;

    json::token_reader before_;
    const json_spans* spans_;
    raw_text scalar_;
    json::token first_ = json::token::none;
    bool omit_first_member_ = false;
};

/// A cursor over one checked container, for callers that keep their own stack.
class json_children {
  public:
    struct entry {
        std::optional<raw_text> name;
        json_value value;
    };

    explicit json_children(const json_value& value);
    [[nodiscard]] std::optional<entry> next();

  private:
    json::token_reader reader_;
    const json_spans* spans_;
    json_spans::cursor ends_;
    bool object_;
    bool finished_ = false;
};

} // namespace khaoz::worlddata::map
