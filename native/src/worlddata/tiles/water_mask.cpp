#include "water_mask.hpp"

#include <algorithm>
#include <cstddef>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using row_view = std::span<const std::uint8_t>;

/// Covered cells of one row from column first up to end, with a bare cell or the edge of the mask on either side.
struct mask_run {
    std::size_t first, end;
    std::int32_t z;
    /// The row before this one, or nothing for the first.
    row_view before;

    /// Whether the row before has the same run, so that this one extends its rectangle.
    [[nodiscard]] bool extends() const noexcept {
        if (before.empty() || (first > 0 && before[first - 1] != 0) || (end < before.size() && before[end] != 0))
            return false;
        return std::ranges::all_of(before.subspan(first, end - first), [](std::uint8_t cell) { return cell != 0; });
    }
};

/// Visits every run by z, then x.
template <class Visit> void for_each_run(const mask_view& mask, Visit visit) {
    const auto width = static_cast<std::size_t>(mask.width);
    row_view before;
    for (std::int32_t z = 0; z < mask.height; ++z) {
        const auto row = mask.cells.subspan(static_cast<std::size_t>(z) * width, width);
        for (std::size_t x = 0; x < width; ++x) {
            if (row[x] == 0)
                continue;
            const auto first = x;
            while (x < width && row[x] != 0)
                ++x;
            visit(mask_run{first, x, z, before});
        }
        before = row;
    }
}

/// Rectangles by the order they open in. Each names an earlier one of its body, and the first of a body itself.
using body_links = std::span<std::uint32_t>;

std::uint32_t first_of_body(body_links links, std::uint32_t rectangle) noexcept {
    while (links[rectangle] != rectangle) {
        links[rectangle] = links[links[rectangle]];
        rectangle = links[rectangle];
    }
    return rectangle;
}

void join(body_links links, std::uint32_t left, std::uint32_t right) noexcept {
    const auto [first, later] = std::minmax({first_of_body(links, left), first_of_body(links, right)});
    links[later] = first;
}

/// Finds the bodies and turns each link into the place of its rectangle among the grouped ones.
std::vector<water_body> group_by_body(const mask_view& mask, std::span<std::uint32_t> columns, body_links links) {
    std::uint32_t opened = 0;
    for_each_run(mask, [&](const mask_run& run) {
        if (run.extends())
            return;
        links[opened] = opened;
        for (auto x = run.first; x < run.end; ++x) {
            if (!run.before.empty() && run.before[x] != 0)
                join(links, columns[x], opened);
            columns[x] = opened;
        }
        ++opened;
    });

    std::uint32_t count = 0;
    for (std::uint32_t i = 0; i < opened; ++i)
        count += links[i] == i ? 1 : 0;
    std::vector<water_body> bodies;
    bodies.reserve(count);
    // Every link points back, so the rectangle it names already holds the number of the body.
    for (std::uint32_t i = 0; i < opened; ++i) {
        if (links[i] == i) {
            links[i] = static_cast<std::uint32_t>(bodies.size());
            bodies.push_back({});
        } else {
            links[i] = links[links[i]];
        }
        ++bodies[links[i]].rectangle_count;
    }
    std::uint32_t offset = 0;
    for (auto& body : bodies) {
        body.rectangle_offset = offset;
        offset += std::exchange(body.rectangle_count, 0);
    }
    for (auto& link : links) {
        auto& body = bodies[link];
        link = body.rectangle_offset + body.rectangle_count++;
    }
    return bodies;
}

} // namespace

water_product cover_water_mask(const mask_view& mask, mask_mode mode) {
    water_product product;
    if (mask.cells.empty())
        return product;
    std::size_t opened = 0;
    for_each_run(mask, [&](const mask_run& run) { opened += run.extends() ? 0 : 1; });
    product.rectangles.resize(opened);

    // Equal runs in neighbouring rows touch, so a rectangle never spans two bodies and grouping only reorders them.
    const bool grouped = mode == mask_mode::components;
    const auto width = static_cast<std::size_t>(mask.width);
    std::vector<std::uint32_t> scratch(width + (grouped ? opened : 0));
    const auto columns = std::span(scratch).first(width);
    const auto places = std::span(scratch).subspan(width);
    if (grouped)
        product.bodies = group_by_body(mask, columns, places);

    std::uint32_t next = 0;
    for_each_run(mask, [&](const mask_run& run) {
        auto& place = columns[run.first];
        if (run.extends()) {
            ++product.rectangles[place].height;
            return;
        }
        place = grouped ? places[next] : next;
        ++next;
        product.rectangles[place] = {static_cast<std::int32_t>(run.first), run.z,
                                     static_cast<std::int32_t>(run.end - run.first), 1};
    });
    return product;
}

} // namespace khaoz::worlddata::tiles
