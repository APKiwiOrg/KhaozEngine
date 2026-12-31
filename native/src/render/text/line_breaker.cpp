#include "line_breaker.hpp"

namespace khaoz::render::text {

float line_limits::indent(float width) const noexcept {
    switch (align) {
    case KHAOZ_TEXT_ALIGN_CENTER:
        return (max_width - width) * 0.5F;
    case KHAOZ_TEXT_ALIGN_RIGHT:
        return max_width - width;
    default:
        return 0;
    }
}

std::optional<text_line> line_breaker::read(size_t from, bool last) const {
    std::optional<text_line> line = find(from);
    if (!line || (limits_.options & KHAOZ_TEXT_BREAK_ELLIPSIS) == 0)
        return line;
    const bool leaves_text = last && line->next != text_line::no_next && !blank_from(line->next);
    if (leaves_text || line->width > limits_.max_width)
        return shorten(*line, last ? paragraph_end(line->start) : line->end);
    return line;
}

std::optional<text_line> line_breaker::find(size_t from) const {
    const size_t start = skip_spaces(from);
    if (start == text_.units.size()) {
        if (from == 0 || text_.units[from - 1] != u'\n')
            return {};
        return text_line{from, from, text_line::no_next, 0, false};
    }
    if (const size_t units = break_units(start); units != 0)
        return text_line{from, from, start + units, 0, false};
    return (limits_.options & KHAOZ_TEXT_BREAK_NO_WRAP) != 0 ? unwrapped(start) : fill(start);
}

text_line line_breaker::unwrapped(size_t start) const {
    const size_t stop = paragraph_end(start);
    size_t end = stop;
    while (end > start && text_.units[end - 1] == u' ')
        --end;
    piece_pen line{text_, start};
    line.place_to(end);
    const size_t next = stop == text_.units.size() ? text_line::no_next : stop + break_units(stop);
    return {start, end, next, line.width(), false};
}

text_line line_breaker::fill(size_t start) const {
    piece_pen line{text_, start};
    size_t end = start;
    for (size_t word = start;;) {
        if (end == start && (limits_.options & KHAOZ_TEXT_BREAK_LONG_WORDS) != 0) {
            end = place_fitting(line, start);
            if (in_word(end))
                return {start, end, end, line.width(), false};
        } else {
            const size_t stop = word_end(word);
            piece_pen longer = line;
            longer.place_to(stop);
            if (longer.width() > limits_.max_width && end != start)
                return {start, end, word, line.width(), false};
            line = longer;
            end = stop;
        }
        word = skip_spaces(end);
        if (word == text_.units.size())
            return {start, end, text_line::no_next, line.width(), false};
        if (const size_t units = break_units(word); units != 0)
            return {start, end, word + units, line.width(), false};
    }
}

size_t line_breaker::place_fitting(piece_pen& line, size_t start) const {
    size_t end = start;
    while (in_word(end)) {
        piece_pen longer = line;
        const size_t next = longer.place();
        if (end != start && longer.width() > limits_.max_width)
            break;
        line = longer;
        end = next;
    }
    return end;
}

text_line line_breaker::shorten(const text_line& line, size_t limit) const {
    piece_pen open{text_, line.start};
    piece_pen closed = open;
    closed.place_ellipsis();
    text_line result{line.start, line.start, line.next, closed.width(), true};
    for (size_t at = line.start; at != limit;) {
        const bool space = text_.units[at] == u' ';
        at = open.place();
        if (open.width() > limits_.max_width)
            break;
        if (space)
            continue;
        closed = open;
        closed.place_ellipsis();
        if (closed.width() <= limits_.max_width) {
            result.end = at;
            result.width = closed.width();
        }
    }
    return result;
}

size_t line_breaker::skip_spaces(size_t at) const noexcept {
    while (at != text_.units.size() && text_.units[at] == u' ')
        ++at;
    return at;
}

size_t line_breaker::break_units(size_t at) const noexcept {
    if (text_.units[at] == u'\n')
        return 1;
    return text_.units[at] == u'\r' && at + 1 != text_.units.size() && text_.units[at + 1] == u'\n' ? 2 : 0;
}

bool line_breaker::in_word(size_t at) const noexcept {
    return at != text_.units.size() && text_.units[at] != u' ' && break_units(at) == 0;
}

size_t line_breaker::word_end(size_t at) const noexcept {
    while (in_word(at))
        ++at;
    return at;
}

size_t line_breaker::paragraph_end(size_t at) const noexcept {
    while (at != text_.units.size() && break_units(at) == 0)
        ++at;
    return at;
}

bool line_breaker::blank_from(size_t at) const noexcept {
    while (at != text_.units.size()) {
        const size_t units = text_.units[at] == u' ' ? 1 : break_units(at);
        if (units == 0)
            return false;
        at += units;
    }
    return true;
}

} // namespace khaoz::render::text
