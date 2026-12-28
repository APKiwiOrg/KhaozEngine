#pragma once

#include "json_spans.hpp"

#include "../json/token_reader.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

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

    /// Calls visit(name, value) for each member of an object, in the order of the file.
    template <typename Visit> void for_each_member(Visit&& visit) const {
        auto reader = before_;
        if (reader.read() != json::token::start_object)
            return;
        json_spans::cursor ends(spans_);
        while (reader.read() == json::token::name) {
            const raw_text name{reader.text(), reader.escaped(), reader.fault()};
            const json_value value(reader, spans_);
            skip(reader, ends);
            visit(name, value);
        }
    }

    /// Calls visit(index, value) for each element of an array.
    template <typename Visit> void for_each_element(Visit&& visit) const {
        auto reader = before_;
        if (reader.read() != json::token::start_array)
            return;
        json_spans::cursor ends(spans_);
        for (std::size_t index = 0;; ++index) {
            auto ahead = reader;
            if (ahead.read() == json::token::end_array)
                return;
            const json_value value(reader, spans_);
            skip(reader, ends);
            visit(index, value);
        }
    }

  private:
    friend class json_children;

    static void skip(json::token_reader& reader, json_spans::cursor& ends);

    json::token_reader before_;
    const json_spans* spans_;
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
