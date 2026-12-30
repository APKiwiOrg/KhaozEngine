#include "water_region_triangles.hpp"

#include "paint_clip.hpp"

#include <algorithm>
#include <cstddef>
#include <memory_resource>
#include <set>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct ring_node {
    std::size_t previous;
    std::size_t next;
    bool active = true;
};

exact_point lift(const fp::FpScope& scope, const wide_xz& point, exact_value level, bool effective) {
    exact_xz drawing;
    if (effective)
        drawing = water_drawing_point(scope, point);
    else if (point.try_narrow(drawing) != exact_status::ok)
        throw paint::precision_error{};
    return {drawing.x, level, drawing.z};
}

} // namespace

std::vector<wide_xz> clean_water_ring(std::span<const wide_xz> ring) {
    if (ring.size() < 3)
        return {ring.begin(), ring.end()};
    std::vector<ring_node> nodes;
    nodes.reserve(ring.size());
    std::set<std::pair<std::size_t, std::size_t>> scheduled;
    for (std::size_t i = 0; i < ring.size(); ++i) {
        nodes.push_back({i == 0 ? ring.size() - 1 : i - 1, (i + 1) % ring.size()});
        scheduled.emplace_hint(scheduled.end(), 0, i);
    }

    auto remaining = ring.size();
    while (remaining >= 3 && !scheduled.empty()) {
        const auto [pass, index] = *scheduled.begin();
        scheduled.erase(scheduled.begin());
        auto& current = nodes[index];
        if (!current.active)
            continue;
        const auto before = current.previous;
        const auto after = current.next;
        paint::arithmetic math(*std::pmr::new_delete_resource());
        if (math.cross(ring[before], ring[index], ring[after]).sign() != 0)
            continue;

        nodes[before].next = after;
        nodes[after].previous = before;
        current.active = false;
        --remaining;
        scheduled.emplace(pass + (before < index ? 1 : 0), before);
        scheduled.emplace(pass + (after < index ? 1 : 0), after);
    }

    std::vector<wide_xz> result;
    result.reserve(remaining);
    for (std::size_t i = 0; i < ring.size(); ++i)
        if (nodes[i].active)
            result.push_back(ring[i]);
    return result;
}

std::vector<surface_triangle> water_region_fan(const fp::FpScope& scope, std::span<const wide_xz> cleaned,
                                               exact_value level, bool effective, water_work_meter& meter) {
    if (cleaned.size() < 3)
        return {};
    const auto count = cleaned.size() - 2;
    meter.charge_triangles(static_cast<std::int32_t>(count));
    std::vector<surface_triangle> triangles;
    triangles.reserve(count);
    const auto first = lift(scope, cleaned.front(), level, effective);
    auto previous = lift(scope, cleaned[2], level, effective);
    triangles.push_back({first, previous, lift(scope, cleaned[1], level, effective)});
    for (const auto& vertex : cleaned.subspan(3)) {
        const auto current = lift(scope, vertex, level, effective);
        triangles.push_back({first, current, previous});
        previous = current;
    }
    return triangles;
}

} // namespace khaoz::worlddata::map
