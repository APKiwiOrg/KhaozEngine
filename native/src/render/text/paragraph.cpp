#include "paragraph.hpp"

#include "font_refusal.hpp"

#include <algorithm>

namespace khaoz::render::text {
namespace {

class line_setter {
  public:
    line_setter(const paragraph_text& paragraph, const line_limits& limits, const paragraph_output& output)
        : paragraph_(&paragraph), limits_(limits), output_(output) {}

    void add(const text_line& line) {
        khaoz_text_paragraph_line& result = output_.lines[result_.line_count];
        result = {result_.run_count, 0, limits_.indent(line.width), line.width, 0, 0};
        if (line.end != line.start || line.shortened)
            add_runs(line, result.x);
        result.run_count = result_.run_count - result.first_run;

        const auto runs = output_.runs.subspan(result.first_run, result.run_count);
        piece_reach reach = runs.empty() ? reach_of_break(line.start) : paragraph_->reaches[runs.front().piece];
        for (const khaoz_text_run& run : runs) {
            const auto [above, below] = paragraph_->reaches[run.piece];
            reach = {std::max(reach.above, above), std::max(reach.below, below)};
        }
        result.baseline = result_.height + reach.above;
        result.height = reach.above + reach.below;
        for (khaoz_text_run& run : runs)
            run.y = result.baseline - (is_gap(run.piece) ? paragraph_->reaches[run.piece].above : 0);
        ++result_.line_count;
        result_.width = std::max(result_.width, line.width);
        result_.height += result.height;
    }

    [[nodiscard]] const khaoz_text_paragraph_result& result() const noexcept { return result_; }

  private:
    [[nodiscard]] bool is_gap(size_t piece) const noexcept { return paragraph_->text.pieces[piece].face == nullptr; }

    // A line without letters is as high as the piece that holds its line break.
    [[nodiscard]] piece_reach reach_of_break(size_t start) const noexcept {
        const size_t unit = start == paragraph_->text.units.size() ? start - 1 : start;
        return paragraph_->reaches[paragraph_->text.piece_at(unit)];
    }

    void add_runs(const text_line& line, float left) {
        const auto& [units, pieces] = paragraph_->text;
        const uint32_t first = result_.run_count;
        piece_pen pen{paragraph_->text, line.start};
        for (size_t at = line.start; at != line.end;) {
            const size_t stop = std::min(line.end, pieces[paragraph_->text.piece_at(at)].end);
            // The first of several spaces takes the room, also when it stands in the piece before.
            const bool swallows = at != line.start && units[at - 1] == u' ' && limits_.style_flags() != 0;
            while (swallows && at != stop && units[at] == u' ')
                ++at;
            pen.place_to(stop);
            if (at != stop)
                add_run(pen, left, {at, stop});
            at = stop;
        }
        if (!line.shortened)
            return;
        pen.place_ellipsis();
        if (is_gap(pen.piece()))
            return;
        if (result_.run_count == first || output_.runs[result_.run_count - 1].piece != pen.piece())
            add_run(pen, left, {line.end, line.end});
        khaoz_text_run& last = output_.runs[result_.run_count - 1];
        last.flags |= KHAOZ_TEXT_ELLIPSIS;
        last.width = pen.run_width();
    }

    struct units_of_run {
        size_t start;
        size_t end;
    };

    void add_run(const piece_pen& pen, float left, const units_of_run& part) {
        if (result_.run_count == output_.runs.size())
            throw refused{KHAOZ_TEXT_REASON_COUNT};
        const text_piece& piece = paragraph_->text.pieces[pen.piece()];
        output_.runs[result_.run_count++] = {.line = result_.line_count,
                                             .piece = static_cast<uint32_t>(pen.piece()),
                                             .start = static_cast<uint32_t>(part.start),
                                             .unit_count = static_cast<uint32_t>(part.end - part.start),
                                             .flags = piece.face == nullptr ? 0 : piece.style.flags,
                                             .x = left + pen.run_start(),
                                             .y = 0,
                                             .width = pen.run_width()};
    }

    const paragraph_text* paragraph_;
    line_limits limits_;
    paragraph_output output_;
    khaoz_text_paragraph_result result_{};
};

} // namespace

piece_reach reach_of_text(const khaoz_text_metrics& metrics, float line_height) noexcept {
    const float above = metrics.ascent + (line_height - (metrics.ascent + metrics.descent)) / 2;
    return {above, line_height - above};
}

khaoz_text_paragraph_result set_lines(const paragraph_text& paragraph, const line_limits& limits, size_t start,
                                      const paragraph_output& output) {
    const line_breaker breaker{paragraph.text, limits};
    line_setter lines{paragraph, limits, output};
    size_t next = start;
    for (size_t index = 0; index < output.lines.size() && next != text_line::no_next; ++index) {
        const auto line = breaker.read(next, index + 1 == output.lines.size());
        if (line)
            lines.add(*line);
        next = line ? line->next : text_line::no_next;
    }
    khaoz_text_paragraph_result result = lines.result();
    result.next = next == text_line::no_next ? KHAOZ_TEXT_END : static_cast<uint32_t>(next);
    return result;
}

} // namespace khaoz::render::text
