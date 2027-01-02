#include "canvas_rows.hpp"

#include "gpu/handles.hpp"

namespace khaoz::render::canvas {
namespace {

bool same(const khaoz_canvas_picture& left, const khaoz_canvas_picture& right) noexcept {
    return left.texture == right.texture && left.sampler == right.sampler;
}

} // namespace

row_list::row_list() {
    shown_.size = sizeof(shown_);
    shown_.version = KHAOZ_CANVAS_LIST_VERSION;
}

void row_list::reserve(const khaoz_canvas_list_room& room) {
    rows_.reserve(room.rows);
    fills_.reserve(room.fills);
    texts_.reserve(room.texts);
    units_.reserve(room.units);
}

// The room is a power of two and the table of numbers twice as large, so a free place always ends the search.
uint32_t& row_list::number_of(const khaoz_canvas_picture& wanted) noexcept {
    constexpr uint64_t spread = 0x9E3779B97F4A7C15u;
    const size_t last = numbers_.size() - 1;
    size_t place = static_cast<size_t>(((wanted.texture ^ wanted.sampler) * spread) >> 32u) & last;
    while (numbers_[place] != 0 && !same(pictures_[numbers_[place] - 1], wanted))
        place = (place + 1) & last;
    return numbers_[place];
}

uint32_t row_list::picture(const khaoz_canvas_picture& wanted) {
    const auto count = static_cast<uint32_t>(held_.size());
    if (shown_.picture_count != count)
        throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
    pictures_.reserve(count + 1);
    if (const size_t places = size_t{pictures_.room()} * 2; numbers_.size() != places) {
        held_.reserve(pictures_.room());
        numbers_.assign(places, 0);
        for (uint32_t index = 0; index < count; ++index)
            number_of(pictures_[index]) = index + 1;
    }

    auto& number = number_of(wanted);
    if (number == 0) {
        held_.emplace_back(wanted.texture);
        pictures_[count] = wanted;
        number = shown_.picture_count = count + 1;
    }
    return number;
}

display_list row_list::read() {
    const auto pictures = pictures_.written(KHAOZ_CANVAS_MAX_ROWS);
    if (pictures.size() != held_.size())
        throw input_failure{KHAOZ_CANVAS_REASON_COUNT};
    for (size_t index = 0; index < pictures.size(); ++index)
        pictures[index].texture = held_[index].handle();
    return {.rows = rows_.written(KHAOZ_CANVAS_MAX_ROWS),
            .fills = fills_.written(KHAOZ_CANVAS_MAX_ROWS),
            .pictures = pictures,
            .text = {texts_.written(KHAOZ_CANVAS_MAX_ROWS), units_.written(KHAOZ_TEXT_MAX_UNITS)}};
}

void row_list::clear() noexcept {
    shown_.row_count = shown_.fill_count = shown_.text_count = shown_.unit_count = shown_.picture_count = 0;
    held_.clear();
    std::ranges::fill(numbers_, 0u);
}

void row_list::abandon() noexcept {
    for (auto& texture : held_)
        texture.abandon();
}

} // namespace khaoz::render::canvas
