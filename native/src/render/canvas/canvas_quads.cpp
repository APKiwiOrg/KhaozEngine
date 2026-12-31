#include "canvas_quads.hpp"

#include "canvas_copy.hpp"
#include "canvas_quad_area.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

constexpr size_t frame_limit = 16;

struct axis_piece {
    float first;
    float last;
    float origin;
    float denominator;
    float safe_first;
    float safe_last;
};

struct frame_axis {
    float origin;
    float extent;
    float scale;
    float translation;
    float first;
    float last;
    float period;

    [[nodiscard]] std::optional<axis_piece> piece(uint32_t part, size_t tile, bool repeat) const noexcept {
        const float middle_end = std::max(first, extent - last);
        const float step = repeat && period > 0 ? period : std::max(middle_end - first, 0.000001F);
        const float offset = part == 0 ? 0 : (part == 2 ? middle_end : first + static_cast<float>(tile) * step);
        const float next = first + static_cast<float>(tile + 1) * step;
        const float end = part == 0 ? first : (part == 2 ? extent : std::min(middle_end, next));
        if (end <= offset)
            return std::nullopt;
        const float at = (origin + offset) * scale + translation;
        const float to = (origin + end) * scale + translation;
        const float denominator =
            part == 0 ? std::max(first, 0.000001F) : (part == 2 ? std::max(last, 0.000001F) : step);
        const float low = std::min(at, to);
        const float high = std::max(at, to);
        constexpr float guard = 0.03125F;
        return axis_piece{std::ceil(low - 0.5F), std::ceil(high - 0.5F),        part == 2 ? extent : offset,
                          denominator,           std::ceil(low - 0.5F + guard), std::ceil(high - 0.5F - guard)};
    }
};

template <typename Emit> void cut_ring(const vector& outer, const vector& hole, const Emit& emit) {
    for (const auto& bounds :
         {vector{outer[0], outer[1], outer[2], hole[1]}, vector{outer[0], hole[3], outer[2], outer[3]},
          vector{outer[0], hole[1], hole[0], hole[3]}, vector{hole[2], hole[1], outer[2], hole[3]}}) {
        if (has_area(bounds))
            emit(bounds);
    }
}

struct box_paint {
    quad_kind kind;
    vector color;
};

vector premultiplied(vector color, bool additive, bool clamp_alpha = false) noexcept {
    const float alpha = clamp_alpha ? std::clamp(color[3], 0.0F, 1.0F) : color[3];
    return {color[0] * alpha, color[1] * alpha, color[2] * alpha, additive ? 0.0F : alpha};
}

bool linear_on(const khaoz_canvas_fill& fill, const transform& inverse, const vector& bounds) noexcept {
    const auto* axis = fill.geometry;
    const float length_squared = axis[2] * axis[2] + axis[3] * axis[3];
    if (!(length_squared > 0))
        return false;
    const auto at = [&](point corner) {
        const auto p = inverse.apply(corner);
        return ((p[0] - axis[0]) * axis[2] + (p[1] - axis[1]) * axis[3]) / length_squared;
    };
    const auto corners = {at({bounds[0], bounds[1]}), at({bounds[2], bounds[1]}), at({bounds[0], bounds[3]}),
                          at({bounds[2], bounds[3]})};
    const auto [low, high] = std::minmax(corners);
    return (high <= fill.offsets[0]) || (low >= fill.offsets[1]) || (low >= fill.offsets[0] && high <= fill.offsets[1]);
}

std::optional<box_paint> shaped_paint(const instance& item, const vector& middle,
                                      std::span<const khaoz_canvas_fill> fills) noexcept {
    const bool additive = (item.meta[1] & KHAOZ_CANVAS_ADDITIVE) != 0;
    if ((item.meta[1] & KHAOZ_CANVAS_BOX_MIX) != 0)
        return std::nullopt;
    if (item.meta[2] == 0)
        return box_paint{quad_kind::color, premultiplied(item.color, additive)};
    const auto& fill = fills[item.meta[2] - 1];
    if (fill.picture != 0)
        return std::nullopt;
    if (fill.kind == KHAOZ_CANVAS_FILL_SOLID)
        return box_paint{quad_kind::color,
                         premultiplied({fill.colors[0], fill.colors[1], fill.colors[2], fill.colors[3]}, additive)};
    if (fill.kind == KHAOZ_CANVAS_FILL_LINEAR && fill.stop_count == 2 && linear_on(fill, item.inverse, middle))
        return box_paint{quad_kind::gradient, {}};
    return std::nullopt;
}

void ring(std::vector<quad>& pieces, const quad& whole, const vector& middle) {
    cut_ring(whole.bounds, middle, [&](const vector& bounds) {
        auto strip = whole;
        strip.bounds = bounds;
        pieces.push_back(strip);
    });
}

} // namespace

void canvas_quads::append(const instance& item, source draw, quad_mode mode, tables lookups) {
    const auto [row, sampler] = draw;
    const quad whole{pixel_extent(item.geometry), row, quad_kind::exact};
    if (mode != quad_mode::whole && item.scope_meta[1] != 0) {
        auto plain = whole;
        plain.kind = quad_kind::plain;
        pieces_.push_back(plain);
        return;
    }
    if (mode != quad_mode::normal) {
        pieces_.push_back(whole);
        return;
    }
    if (reliable_device_mapping(item)) {
        const auto middle = clip_interior(item, lookups.clips);
        const auto kind = item.meta[0];
        const auto picture = item.meta[3];
        const auto extent = picture > 0 && picture <= lookups.extents.size() ? lookups.extents[picture - 1]
                                                                             : gpu::texture_sampling_extent{};
        if (kind == KHAOZ_CANVAS_FRAME) {
            const auto sampling = sampler == KHAOZ_CANVAS_POINT ? frame_mode::point : frame_mode::tiles;
            if (frame(item, whole, middle, sampling, extent) ||
                (sampling == frame_mode::tiles && frame(item, whole, middle, frame_mode::repeat, {})))
                return;
        }
        if (kind == KHAOZ_CANVAS_PICTURE && item.radii == vector{} && has_area(middle)) {
            ring(pieces_, whole, middle);
            if (copy_picture({item, extent, sampler}, {middle, row, quad_kind::copy}, pieces_))
                return;
            const auto way = sampler == KHAOZ_CANVAS_POINT ? quad_kind::picture_sample : quad_kind::picture;
            pieces_.push_back({middle, row, way});
            return;
        }
        if (kind == KHAOZ_CANVAS_TEXT && has_area(middle)) {
            ring(pieces_, whole, middle);
            pieces_.push_back({middle, row, quad_kind::plain});
            return;
        }
        if (kind == KHAOZ_CANVAS_BOX && box(item, whole, middle, lookups.fills))
            return;
        if (kind == KHAOZ_CANVAS_SHADOW && shadow(item, whole, middle))
            return;
    }
    pieces_.push_back(whole);
}

bool canvas_quads::frame(const instance& item, const quad& whole, const vector& inside_clip, frame_mode mode,
                         gpu::texture_sampling_extent extent) {
    const auto middle = intersect({inside_clip, whole_pixels(flat_interior(item.mapping, {item.bounds, item.radii}))});
    if (!has_area(middle))
        return false;
    if (extent.packed != 0) {
        const auto first = pieces_.size();
        const auto sampler =
            static_cast<uint32_t>(mode == frame_mode::point ? KHAOZ_CANVAS_POINT : KHAOZ_CANVAS_LINEAR);
        if (copy_frame({item, extent, sampler}, {middle, whole.row, quad_kind::copy}, pieces_)) {
            if (middle != whole.bounds)
                ring(pieces_, whole, middle);
            return true;
        }
        pieces_.resize(first);
    }
    const bool tiles = mode == frame_mode::tiles;
    const auto& dst = item.extra[1];
    const auto& tile = item.extra[2];
    const auto& [x, y] = item.mapping;
    const frame_axis horizontal{item.bounds[0], item.bounds[2] - item.bounds[0], x[0], x[2], dst[0], dst[2], tile[0]};
    const frame_axis vertical{item.bounds[1], item.bounds[3] - item.bounds[1], y[1], y[2], dst[1], dst[3], tile[1]};

    struct frame_part {
        quad short_quad;
        vector raster;
    };
    std::array<frame_part, frame_limit> packed;
    size_t count = 0;
    for (uint32_t column = 0; column < 3; ++column) {
        for (uint32_t line = 0; line < 3; ++line) {
            const auto flags = item.meta[1];
            const bool repeat_x =
                column == 1 && (flags & (line == 1 ? KHAOZ_CANVAS_REPEAT_CENTER : KHAOZ_CANVAS_REPEAT_EDGES));
            const bool repeat_y =
                line == 1 && (flags & (column == 1 ? KHAOZ_CANVAS_REPEAT_CENTER : KHAOZ_CANVAS_REPEAT_EDGES));
            const bool split_x = repeat_x && tiles && tile[0] > 0;
            const bool split_y = repeat_y && tiles && tile[1] > 0;
            for (size_t ix = 0; const auto across = horizontal.piece(column, ix, split_x); ++ix) {
                for (size_t iy = 0; const auto down = vertical.piece(line, iy, split_y); ++iy) {
                    if (ix == frame_limit || iy == frame_limit)
                        return false;
                    const auto bounds = intersect({middle, {across->first, down->first, across->last, down->last}});
                    if (has_area(bounds)) {
                        if (count == packed.size())
                            return false;
                        const auto safe = intersect(
                            {bounds, {across->safe_first, down->safe_first, across->safe_last, down->safe_last}});
                        const bool sample_x = !tiles && repeat_x && tile[0] > 0;
                        const bool sample_y = !tiles && repeat_y && tile[1] > 0;
                        const auto kind = sample_x || sample_y || mode == frame_mode::point ? quad_kind::frame_sample
                                                                                            : quad_kind::frame;
                        const uint32_t part = column | (line << 2u) | (sample_x ? 16u : 0u) | (sample_y ? 32u : 0u);
                        packed[count++] = {
                            {.bounds = safe,
                             .row = whole.row,
                             .kind = kind,
                             .part = part,
                             .data = {across->origin, down->origin, sample_x ? tile[0] : across->denominator,
                                      sample_y ? tile[1] : down->denominator}},
                            bounds};
                    }
                    if (!split_y)
                        break;
                }
                if (!split_x)
                    break;
            }
        }
    }
    ring(pieces_, whole, middle);
    for (const auto& part : std::span{packed}.first(count)) {
        auto exact = whole;
        exact.bounds = part.raster;
        if (has_area(part.short_quad.bounds)) {
            ring(pieces_, exact, part.short_quad.bounds);
            pieces_.push_back(part.short_quad);
        } else {
            pieces_.push_back(exact);
        }
    }
    return true;
}

bool canvas_quads::box(const instance& item, const quad& whole, const vector& inside_clip,
                       std::span<const khaoz_canvas_fill> fills) {
    const auto outer = intersect({inside_clip, whole_pixels(flat_interior(item.mapping, {item.bounds, item.radii}))});
    if (!has_area(outer))
        return false;
    const auto& [left, top, right, bottom] = item.bounds;
    const float dx = item.parameters[0];
    const float dy = (item.meta[1] & KHAOZ_CANVAS_SNAP) != 0 ? item.parameters[1] : dx;
    const vector inner{left + dx, top + dy, right - dx, bottom - dy};
    auto radii = item.radii;
    for (auto& radius : radii)
        radius = std::max(0.0F, radius - std::max(dx, dy));

    if (dx == 0) {
        const auto paint = shaped_paint(item, outer, fills);
        if (!paint)
            return false;
        ring(pieces_, whole, outer);
        pieces_.push_back({outer, whole.row, paint->kind, {}, 0, 0, paint->color});
        return true;
    }

    const bool additive = (item.meta[1] & KHAOZ_CANVAS_ADDITIVE) != 0;
    const auto stroke = premultiplied(item.extra[0], additive, true);
    ring(pieces_, whole, outer);
    if (!has_area(inner)) {
        pieces_.push_back({outer, whole.row, quad_kind::color, {}, 0, 0, stroke});
        return true;
    }
    const auto edge = intersect({outer, pixel_extent(item.mapping.enclosing(inner))});
    if (!has_area(edge)) {
        pieces_.push_back({outer, whole.row, quad_kind::color, {}, 0, 0, stroke});
        return true;
    }
    cut_ring(outer, edge,
             [&](const vector& bounds) { pieces_.push_back({bounds, whole.row, quad_kind::color, {}, 0, 0, stroke}); });
    auto middle = whole;
    middle.bounds = edge;
    const auto fill = intersect({edge, whole_pixels(flat_interior(item.mapping, {inner, radii}))});
    if (has_area(fill)) {
        if (const auto paint = shaped_paint(item, fill, fills)) {
            ring(pieces_, middle, fill);
            pieces_.push_back({fill, whole.row, paint->kind, {}, 0, 0, paint->color});
            return true;
        }
    }
    pieces_.push_back(middle);
    return true;
}

bool canvas_quads::shadow(const instance& item, const quad& whole, const vector& inside_clip) {
    if ((item.meta[1] & KHAOZ_CANVAS_SHADOW_INSIDE) != 0)
        return false;

    const auto& source = item.extra[0];
    const auto& radius = item.extra[1];
    const float sigma = item.parameters[3];
    const bool knockout = (item.meta[1] & KHAOZ_CANVAS_SHADOW_KNOCKOUT) != 0;
    const auto original = item.mapping.enclosing(item.bounds);
    const auto inner = flat_interior(item.mapping, {item.bounds, item.radii});
    constexpr float guard = 0.03125F;
    const auto hole = intersect(
        {whole.bounds, whole_pixels({inner[0] + guard, inner[1] + guard, inner[2] - guard, inner[3] - guard})});
    const auto straight = item.mapping.enclosing({source[0] + std::max(radius[0], radius[3]) + 4 * sigma, source[1],
                                                  source[2] - std::max(radius[1], radius[2]) - 4 * sigma, source[3]});
    const bool short_side =
        sigma >= 0.6F && item.scope_meta[0] == 0 && has_area(source) &&
        source[2] - source[0] > std::max(radius[0], radius[3]) + std::max(radius[1], radius[2]) + 8 * sigma;
    if (!short_side && (!knockout || !has_area(hole)))
        return false;

    const float inverse_y = std::abs(item.inverse.y[1]);
    const float pad = 0.5F * std::hypot(item.inverse.x[0], inverse_y) / inverse_y + guard;
    const auto emit = [&](const vector& bounds) {
        auto exact = whole;
        exact.bounds = bounds;
        if (!short_side) {
            pieces_.push_back(exact);
            return;
        }
        auto middle = intersect({bounds, inside_clip});
        middle[0] = std::max(middle[0], std::ceil(straight[0] + guard));
        middle[2] = std::min(middle[2], std::floor(straight[2] - guard));
        if (knockout) {
            if (bounds[3] <= hole[1])
                middle[3] = std::min(middle[3], std::floor(original[1] - pad));
            else if (bounds[1] >= hole[3])
                middle[1] = std::max(middle[1], std::ceil(original[3] + pad));
            else
                middle = {};
        }
        if (!has_area(middle)) {
            pieces_.push_back(exact);
            return;
        }
        ring(pieces_, exact, middle);
        pieces_.push_back({middle, whole.row, quad_kind::shadow_y});
    };

    if (knockout && has_area(hole))
        cut_ring(whole.bounds, hole, emit);
    else
        emit(whole.bounds);
    return true;
}

} // namespace khaoz::render::canvas
