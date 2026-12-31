#include "line_breaker.hpp"

namespace khaoz::render::text {

line_breaker::line_breaker(const font& face, const khaoz_text_break_desc& desc)
    : face_(&face), style_(desc.style), text_(desc.text, desc.unit_count), max_width_(desc.max_width),
      options_(desc.options) {
    if ((options_ & KHAOZ_TEXT_BREAK_KEEP_SPACES) == 0)
        style_.flags |= KHAOZ_TEXT_COLLAPSE_SPACES;
}

std::optional<text_line> line_breaker::read(size_t from, bool last) const {
    std::optional<text_line> line = find(from);
    if (!line || (options_ & KHAOZ_TEXT_BREAK_ELLIPSIS) == 0)
        return line;
    const bool leaves_text = last && line->next != text_line::no_next && !blank_from(line->next);
    if (leaves_text || line->width > max_width_)
        return shorten(*line, last ? paragraph_end(line->start) : line->end);
    return line;
}

std::optional<text_line> line_breaker::find(size_t from) const {
    const size_t start = skip_spaces(from);
    if (start == text_.size()) {
        if (from == 0 || text_[from - 1] != u'\n')
            return {};
        return text_line{from, from, text_line::no_next, 0, style_.flags};
    }
    if (const size_t units = break_units(start); units != 0)
        return text_line{from, from, start + units, 0, style_.flags};
    return fill(start);
}

text_line line_breaker::fill(size_t start) const {
    pen line{*face_, style_};
    size_t end = start;
    for (size_t word = start;;) {
        const size_t stop = word_end(word);
        pen longer = line;
        longer.place(text_.subspan(end, stop - end));
        if (longer.width() > max_width_) {
            if (end != start)
                return {start, end, word, line.width(), style_.flags};
            if ((options_ & KHAOZ_TEXT_BREAK_LONG_WORDS) != 0) {
                if (const text_line part = cut_word(start); part.end != stop)
                    return part;
            }
        }
        line = longer;
        end = stop;
        word = skip_spaces(stop);
        if (word == text_.size())
            return {start, end, text_line::no_next, line.width(), style_.flags};
        if (const size_t units = break_units(word); units != 0)
            return {start, end, word + units, line.width(), style_.flags};
    }
}

text_line line_breaker::cut_word(size_t start) const {
    const size_t stop = word_end(start);
    pen part{*face_, style_};
    size_t end = start;
    while (end != stop) {
        const character next = read_character(text_, end);
        pen longer = part;
        longer.place(next.code);
        if (end != start && longer.width() > max_width_)
            break;
        part = longer;
        end += next.units;
    }
    return {start, end, end, part.width(), style_.flags};
}

text_line line_breaker::shorten(const text_line& line, size_t limit) const {
    pen open{*face_, style_};
    pen closed = open;
    closed.place_ellipsis();
    text_line result{line.start, line.start, line.next, closed.width(), style_.flags | KHAOZ_TEXT_ELLIPSIS};
    for (size_t at = line.start; at != limit;) {
        const character next = read_character(text_, at);
        open.place(next.code);
        if (open.width() > max_width_)
            break;
        at += next.units;
        if (next.code == U' ')
            continue;
        closed = open;
        closed.place_ellipsis();
        if (closed.width() <= max_width_) {
            result.end = at;
            result.width = closed.width();
        }
    }
    return result;
}

size_t line_breaker::skip_spaces(size_t at) const noexcept {
    while (at != text_.size() && text_[at] == u' ')
        ++at;
    return at;
}

size_t line_breaker::break_units(size_t at) const noexcept {
    if (text_[at] == u'\n')
        return 1;
    return text_[at] == u'\r' && at + 1 != text_.size() && text_[at + 1] == u'\n' ? 2 : 0;
}

size_t line_breaker::word_end(size_t at) const noexcept {
    while (at != text_.size() && text_[at] != u' ' && break_units(at) == 0)
        ++at;
    return at;
}

size_t line_breaker::paragraph_end(size_t at) const noexcept {
    while (at != text_.size() && break_units(at) == 0)
        ++at;
    return at;
}

bool line_breaker::blank_from(size_t at) const noexcept {
    while (at != text_.size()) {
        const size_t units = text_[at] == u' ' ? 1 : break_units(at);
        if (units == 0)
            return false;
        at += units;
    }
    return true;
}

} // namespace khaoz::render::text
