#include "canvas_copy.hpp"

#include <algorithm>
#include <bit>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

constexpr uint32_t additive_bit = 1u << 30u;
constexpr uint32_t straight_bit = 1u << 31u;
constexpr float point_guard = 1.0F / 64;
constexpr float linear_guard = 1.0F / 8192;
constexpr size_t separate_tile_limit = 16;

struct axis_part {
    float first;
    float last;
    float texel;
    uint32_t period;
};

struct axis_mapping {
    float start;
    float extent;
    float forward_scale;
    float forward_offset;
    float inverse_scale;
    float inverse_offset;
    float source_start;
    float source_width;
    uint32_t size;
    float guard;
};

bool close_to(float value, float nearest, float guard) noexcept {
    return std::isfinite(value) && std::abs(value - nearest) <= guard;
}

std::optional<axis_part> copy_axis(const axis_mapping& map, float begin, float end, point source, float repeat) {
    const auto first = std::nearbyint((map.start + begin) * map.forward_scale + map.forward_offset);
    const auto last = std::nearbyint((map.start + end) * map.forward_scale + map.forward_offset);
    const float first_source = (map.source_start + map.source_width * source[0]) * static_cast<float>(map.size);
    const float last_source = (map.source_start + map.source_width * source[1]) * static_cast<float>(map.size);
    const auto texel = std::nearbyint(first_source);
    const auto stop = std::nearbyint(last_source);
    const float span = stop - texel;
    if (first >= last || texel < 0 || stop > static_cast<float>(map.size) || span <= 0 ||
        !close_to(first_source, texel, map.guard) || !close_to(last_source, stop, map.guard))
        return std::nullopt;

    const float span_local = repeat > 0 ? repeat : end - begin;
    const float period = repeat > 0 ? std::nearbyint(repeat * map.forward_scale) : 0;
    const float local_first = first * map.inverse_scale + map.inverse_offset - map.start;
    const float local_last = last * map.inverse_scale + map.inverse_offset - map.start;
    const float scale = (last_source - first_source) * map.inverse_scale / span_local;
    const float device_span = repeat > 0 ? period : last - first;
    const bool one_to_one = device_span == span && close_to(scale * device_span, span, map.guard) &&
                            (repeat == 0 || close_to(repeat * map.forward_scale, period, map.guard));
    if (!close_to(local_first, begin, map.guard * map.inverse_scale) ||
        !close_to(local_last, end, map.guard * map.inverse_scale) || !one_to_one)
        return std::nullopt;

    return axis_part{first, last, texel, static_cast<uint32_t>(period)};
}

float precision(const copy_candidate& source) noexcept {
    const auto& item = source.item;
    if (source.texture.width() == 0 || source.texture.height() == 0 || item.mapping.x[0] <= 0 ||
        item.mapping.y[1] <= 0 || (item.meta[1] & KHAOZ_CANVAS_PICTURE_PAINT) != 0)
        return 0;
    if (source.sampler == KHAOZ_CANVAS_POINT)
        return point_guard;
    if (source.texture.normalized() && std::has_single_bit(source.texture.width()) &&
        std::has_single_bit(source.texture.height()) && item.inverse.x[0] == 1 && item.inverse.y[1] == 1 &&
        item.inverse.x[2] == std::nearbyint(item.inverse.x[2]) &&
        item.inverse.y[2] == std::nearbyint(item.inverse.y[2]))
        return linear_guard;
    return 0;
}

std::array<axis_mapping, 2> axes(const copy_candidate& source, float guard) noexcept {
    const auto& item = source.item;
    return {{{item.bounds[0], item.bounds[2] - item.bounds[0], item.mapping.x[0], item.mapping.x[2], item.inverse.x[0],
              item.inverse.x[2], item.parameters[0], item.parameters[2], source.texture.width(), guard},
             {item.bounds[1], item.bounds[3] - item.bounds[1], item.mapping.y[1], item.mapping.y[2], item.inverse.y[1],
              item.inverse.y[2], item.parameters[1], item.parameters[3], source.texture.height(), guard}}};
}

struct copy_part {
    axis_part x;
    axis_part y;

    [[nodiscard]] vector bounds() const noexcept { return {x.first, y.first, x.last, y.last}; }
};

void emit_copy(const instance& item, quad middle, const copy_part& part, std::vector<quad>& pieces) {
    middle.bounds = intersect({middle.bounds, part.bounds()});
    if (!has_area(middle.bounds))
        return;
    const auto flags = item.meta[1];
    const bool additive = (flags & KHAOZ_CANVAS_ADDITIVE) != 0;
    const bool straight = (flags & KHAOZ_CANVAS_PICTURE_PREMULTIPLIED) == 0;
    middle.kind = !additive && !straight && item.color == vector{1, 1, 1, 1} ? quad_kind::copy : quad_kind::copy_tint;
    middle.part =
        part.x.period | (part.y.period << 15u) | (additive ? additive_bit : 0u) | (straight ? straight_bit : 0u);
    if (part.x.period == 0 && part.y.period == 0)
        middle.data = {part.x.texel - part.x.first, part.y.texel - part.y.first, 0, 0};
    else
        middle.data = {part.x.first, part.y.first, part.x.texel, part.y.texel};
    pieces.push_back(middle);
}

struct frame_anchors {
    std::array<float, 4> device;
    std::array<float, 4> texture;
    float period;
};

frame_anchors anchors(const instance& item, size_t axis, float extent) noexcept {
    const auto& dst = item.extra[1];
    const auto& src = item.extra[0];
    return {{0, dst[axis], extent - dst[axis + 2], extent}, {0, src[axis], 1 - src[axis + 2], 1}, item.extra[2][axis]};
}

std::optional<axis_part> frame_axis(const axis_mapping& map, const frame_anchors& cuts, uint32_t part, bool repeat) {
    return copy_axis(map, cuts.device[part], cuts.device[part + 1], {cuts.texture[part], cuts.texture[part + 1]},
                     repeat ? cuts.period : 0);
}

size_t tiles(const axis_part& part) noexcept {
    return part.period == 0
               ? size_t{1}
               : static_cast<size_t>(std::ceil((part.last - part.first) / static_cast<float>(part.period)));
}

axis_part tile_at(axis_part part, size_t index) noexcept {
    if (part.period != 0) {
        const float width = static_cast<float>(part.period);
        part.first += static_cast<float>(index) * width;
        part.last = std::min(part.last, part.first + width);
        part.period = 0;
    }
    return part;
}

} // namespace

bool copy_picture(const copy_candidate& source, quad middle, std::vector<quad>& pieces) {
    const float guard = precision(source);
    if (guard == 0)
        return false;
    const auto [x, y] = axes(source, guard);
    const auto across = copy_axis(x, 0, x.extent, {0, 1}, 0);
    const auto down = copy_axis(y, 0, y.extent, {0, 1}, 0);
    if (!across || !down || intersect({middle.bounds, copy_part{*across, *down}.bounds()}) != middle.bounds)
        return false;
    emit_copy(source.item, middle, {*across, *down}, pieces);
    return true;
}

bool copy_frame(const copy_candidate& source, quad middle, std::vector<quad>& pieces) {
    const float guard = precision(source);
    if (guard == 0)
        return false;
    const auto [x, y] = axes(source, guard);
    const auto across = anchors(source.item, 0, x.extent);
    const auto down = anchors(source.item, 1, y.extent);
    std::array<copy_part, 9> parts;
    size_t count = 0;
    size_t total_tiles = 0;
    for (uint32_t column = 0; column < 3; ++column) {
        if (across.device[column + 1] == across.device[column])
            continue;
        for (uint32_t line = 0; line < 3; ++line) {
            if (down.device[line + 1] == down.device[line])
                continue;
            const auto flags = source.item.meta[1];
            const auto repeat_x =
                column == 1 && (flags & (line == 1 ? KHAOZ_CANVAS_REPEAT_CENTER : KHAOZ_CANVAS_REPEAT_EDGES));
            const auto repeat_y =
                line == 1 && (flags & (column == 1 ? KHAOZ_CANVAS_REPEAT_CENTER : KHAOZ_CANVAS_REPEAT_EDGES));
            const auto a = frame_axis(x, across, column, repeat_x);
            const auto b = frame_axis(y, down, line, repeat_y);
            if (!a || !b)
                return false;
            parts[count++] = {*a, *b};
            total_tiles += tiles(*a) * tiles(*b);
        }
    }
    for (const auto& part : std::span{parts}.first(count)) {
        if (total_tiles > separate_tile_limit) {
            emit_copy(source.item, middle, part, pieces);
            continue;
        }
        for (size_t column = 0; column < tiles(part.x); ++column)
            for (size_t line = 0; line < tiles(part.y); ++line)
                emit_copy(source.item, middle, {tile_at(part.x, column), tile_at(part.y, line)}, pieces);
    }
    return count != 0;
}

} // namespace khaoz::render::canvas
