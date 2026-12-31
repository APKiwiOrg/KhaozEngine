#include "piece_pen.hpp"

#include <algorithm>

namespace khaoz::render::text {
namespace {

pen open(const text_piece& piece, bool after_space) {
    return piece.face == nullptr ? pen{} : pen{*piece.face, piece.style, after_space};
}

} // namespace

size_t pieced_text::piece_at(size_t unit) const noexcept {
    return static_cast<size_t>(std::ranges::upper_bound(pieces, unit, {}, &text_piece::end) - pieces.begin());
}

size_t pieced_text::text_beside(size_t piece) const noexcept {
    const auto holds_text = [&](size_t index) { return pieces[index].face != nullptr; };
    for (size_t before = piece + 1; before-- != 0;)
        if (holds_text(before))
            return before;
    for (size_t behind = piece + 1; behind < pieces.size(); ++behind)
        if (holds_text(behind))
            return behind;
    return no_piece;
}

piece_pen::piece_pen(const pieced_text& text, size_t start)
    : text_(&text), at_(start), piece_(text.piece_at(start)), pen_(open(text.pieces[piece_], false)) {}

void piece_pen::enter(size_t piece) {
    run_start_ = width() + pen_.spacing_behind();
    pen_ = open(text_->pieces[piece], pen_.after_space());
    gap_ = 0;
    piece_ = piece;
}

size_t piece_pen::place() {
    while (at_ == text_->pieces[piece_].end)
        enter(piece_ + 1);
    const text_piece& here = text_->pieces[piece_];
    if (here.face == nullptr) {
        gap_ = here.gap;
        return ++at_;
    }
    const character next = read_character(text_->units.first(here.end), at_);
    pen_.place(next.code);
    return at_ += next.units;
}

void piece_pen::place_to(size_t end) {
    while (at_ != end) {
        const text_piece& here = text_->pieces[piece_];
        const size_t stop = std::min(end, here.end);
        if (at_ == stop) {
            enter(piece_ + 1);
        } else if (here.face == nullptr) {
            gap_ = here.gap;
            at_ = stop;
        } else {
            pen_.place(text_->units.subspan(at_, stop - at_));
            at_ = stop;
        }
    }
}

void piece_pen::place_ellipsis() {
    const size_t piece = text_->text_beside(piece_);
    if (piece == pieced_text::no_piece)
        return;
    if (piece != piece_)
        enter(piece);
    pen_.place_ellipsis();
}

} // namespace khaoz::render::text
