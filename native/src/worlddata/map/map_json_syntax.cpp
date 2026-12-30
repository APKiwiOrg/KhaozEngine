#include "map_json_syntax.hpp"

#include "refusal_error.hpp"

#include "../json/token_reader.hpp"

#include <cstddef>
#include <cstdint>

namespace khaoz::worlddata::map {
namespace {

enum class text_part : std::uint8_t { token, quoted, line_comment, block_comment };

refusal syntax_refusal(std::string_view before) noexcept {
    auto part = text_part::token;
    std::int64_t line = 0;
    std::size_t line_start = 0;
    for (std::size_t i = 0; i < before.size(); ++i) {
        const char current = before[i];
        const char next = i + 1 < before.size() ? before[i + 1] : '\0';
        // System.Text.Json counts a bare CR as a newline only when ending a line comment.
        if (current == '\n' || (current == '\r' && part == text_part::line_comment && next != '\n')) {
            ++line;
            line_start = i + 1;
        }
        switch (part) {
        case text_part::token:
            if (current == '"') {
                part = text_part::quoted;
            } else if (current == '/' && (next == '/' || next == '*')) {
                part = next == '/' ? text_part::line_comment : text_part::block_comment;
                ++i;
            }
            break;
        case text_part::quoted:
            if (current == '\\')
                ++i;
            else if (current == '"')
                part = text_part::token;
            break;
        case text_part::line_comment:
            if (current == '\r' || current == '\n')
                part = text_part::token;
            break;
        case text_part::block_comment:
            if (current == '*' && next == '/') {
                part = text_part::token;
                ++i;
            }
            break;
        }
    }
    return refusal(refusal_reason::schema_malformed)
        .line_number(line)
        .byte_position_in_line(static_cast<std::int64_t>(before.size() - line_start));
}

} // namespace

json_spans check_map_json_syntax(std::string_view text, bool strict) {
    json::token_reader reader(text, {.strict = strict});
    try {
        return json_spans(reader);
    } catch (const json::read_error&) {
        reject(syntax_refusal(text.substr(0, reader.position())));
    }
}

} // namespace khaoz::worlddata::map
