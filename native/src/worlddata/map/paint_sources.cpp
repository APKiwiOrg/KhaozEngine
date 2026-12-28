#include "paint_sources.hpp"

#include "map_text.hpp"

#include <algorithm>
#include <map>
#include <set>

namespace khaoz::worlddata::map::paint {
namespace {

struct edge {
    exact_xz a;
    exact_xz b;

    auto operator<=>(const edge&) const noexcept = default;
};

using material_key = std::tuple<std::uint16_t, std::uint16_t, bool, bool>;

struct boundary {
    paint_coverage material;
    std::pmr::set<edge> edges;
};

struct degree {
    std::size_t incoming{};
    std::size_t outgoing{};
    edge before;
    edge after;
};

using vertex_degrees = std::pmr::map<exact_xz, degree>;

bool collinear(arithmetic& math, const edge& first, const edge& second) {
    return math.cross(wide_xz::from(first.a), wide_xz::from(first.b), wide_xz::from(second.b)).sign() == 0;
}

void simplify(boundary& item, const std::pmr::map<exact_xz, std::size_t>& appearances, arithmetic& math,
              std::pmr::memory_resource& memory) {
    vertex_degrees degrees(&memory);
    for (const auto& value : item.edges) {
        auto& start = degrees[value.a];
        auto& end = degrees[value.b];
        ++start.outgoing;
        start.after = value;
        ++end.incoming;
        end.before = value;
    }
    for (const auto& [vertex, legs] : degrees) {
        if (legs.outgoing != 1 || legs.incoming != 1 || appearances.find(vertex)->second > 1 ||
            !collinear(math, legs.before, legs.after))
            continue;
        const edge combined{legs.before.a, legs.after.b};
        item.edges.erase(legs.before);
        item.edges.erase(legs.after);
        item.edges.insert(combined);
        auto& start = degrees.find(combined.a)->second;
        auto& end = degrees.find(combined.b)->second;
        if (start.outgoing == 1)
            start.after = combined;
        if (end.incoming == 1)
            end.before = combined;
    }
}

struct frozen_edge {
    wide_xz a;
    wide_xz b;
};

wide_rational at_height(arithmetic& math, const frozen_edge& edge, const wide_rational& z) {
    const auto fraction = math.divide(math.subtract(z, edge.a.z), math.subtract(edge.b.z, edge.a.z));
    return math.add(edge.a.x, math.multiply(math.subtract(edge.b.x, edge.a.x), fraction));
}

std::pmr::vector<frozen_edge> freeze_edges(const fp::FpScope& scope, const boundary& item,
                                           const std::optional<resource_pose>& pose,
                                           std::pmr::memory_resource& memory) {
    std::pmr::vector<frozen_edge> result(&memory);
    result.reserve(item.edges.size());
    std::pmr::map<exact_xz, wide_xz> points(&memory);
    const auto freeze = [&](exact_xz local) {
        auto [where, fresh] = points.try_emplace(local);
        if (fresh)
            where->second = wide_xz::from(pose ? take(pose->xz(scope, local)) : local);
        return where->second;
    };
    for (const auto& value : item.edges)
        result.push_back({freeze(value.a), freeze(value.b)});
    return result;
}

struct slab_edge {
    wide_rational low;
    wide_rational high;
    std::size_t index;
};

struct crossing {
    wide_rational x;
    std::size_t edge;
};

void publish_slabs(std::pmr::vector<source>& result, const effective_surface& surface, paint_coverage material,
                   std::span<const frozen_edge> edges, arithmetic& math, work& charges, preparation_bytes& bytes,
                   std::pmr::memory_resource& memory) {
    std::pmr::vector<wide_rational> levels(&memory);
    std::pmr::vector<slab_edge> starts(&memory), ends(&memory);
    const auto before = [&](const auto& a, const auto& b) { return math.compare(a, b) < 0; };
    for (std::size_t i = 0; i < edges.size(); ++i) {
        auto low = edges[i].a.z;
        auto high = edges[i].b.z;
        if (before(high, low))
            std::swap(low, high);
        levels.push_back(low);
        levels.push_back(high);
        if (low != high)
            starts.push_back({low, high, i});
    }
    ends = starts;
    std::ranges::sort(levels, before);
    levels.erase(std::unique(levels.begin(), levels.end()), levels.end());
    std::ranges::sort(starts, before, &slab_edge::low);
    std::ranges::sort(ends, before, &slab_edge::high);

    const auto start = result.size();
    polygon_count current;
    std::pmr::set<std::size_t> active(&memory);
    std::pmr::vector<crossing> crossings(&memory);
    std::size_t entered = 0, retired = 0;
    for (std::size_t i = 1; i < levels.size(); ++i) {
        charges.pair(static_cast<std::int64_t>(edges.size()));
        const auto low = levels[i - 1];
        const auto high = levels[i];
        const auto middle = math.divide(math.add(low, high), wide_rational::from(2));
        while (entered < starts.size() && !before(low, starts[entered].low))
            active.insert(starts[entered++].index);
        while (retired < ends.size() && !before(low, ends[retired].high))
            active.erase(ends[retired++].index);
        crossings.clear();
        for (const auto id : active)
            crossings.push_back({at_height(math, edges[id], middle), id});
        std::ranges::sort(crossings, [&](const auto& a, const auto& b) {
            const auto order = math.compare(a.x, b.x);
            return order == 0 ? a.edge < b.edge : order < 0;
        });
        if (crossings.size() % 2 != 0)
            reject(refusal(refusal_reason::surface_paint_boundary_invalid).surface_id(surface.ground.id));
        for (std::size_t j = 0; j < crossings.size(); j += 2) {
            const auto& left = edges[crossings[j].edge];
            const auto& right = edges[crossings[j + 1].edge];
            bytes.reserve(preparation_bytes::source_polygon_workspace);
            polygon points({{at_height(math, left, low), low},
                            {at_height(math, right, low), low},
                            {at_height(math, right, high), high},
                            {at_height(math, left, high), high}},
                           &memory);
            normalize(math, points);
            if (area_sign(math, points) == 0) {
                bytes.release(preparation_bytes::source_polygon_workspace);
                continue;
            }
            current.add(points.size());
            charges.polygons(current);
            const auto box = polygon_bounds(math, points);
            result.push_back({surface.ground.id, surface.ground.paint_priority, material, std::move(points), box});
        }
    }
    for (const auto& row : std::span(result).subspan(start)) {
        charges.source(row.points.size());
        bytes.release(preparation_bytes::source_polygon_workspace -
                      preparation_bytes::source_polygon(row.points.size()));
    }
}

struct compiled_source {
    const effective_surface* surface;
    ground_shape shape;
};

void boundaries_for(std::pmr::vector<source>& result, const fp::FpScope& scope,
                    std::span<const compiled_source> patches, arithmetic& math, work& charges, preparation_bytes& bytes,
                    std::pmr::memory_resource& memory) {
    std::size_t faces = 0;
    for (const auto& patch : patches)
        faces += patch.shape.data().faces.size();
    const auto workspace = 512U + 4096U * faces;
    bytes.reserve(workspace);
    const auto& surface = *patches.front().surface;
    std::pmr::map<material_key, std::size_t> material_index(&memory);
    std::pmr::vector<boundary> boundaries(&memory);
    for (const auto& patch : patches) {
        const auto& shape = patch.shape.data();
        for (std::size_t i = 0; i < shape.faces.size(); ++i) {
            const auto& material = shape.paint[i];
            auto [entry, fresh] = material_index.try_emplace(
                {material.underlay, material.overlay, material.overlay_covers, material.feather}, boundaries.size());
            if (fresh)
                boundaries.push_back({material, std::pmr::set<edge>(&memory)});
            auto& edges = boundaries[entry->second].edges;
            const auto triangle = triangle_of(shape, shape.faces[i]);
            std::array<exact_xz, 3> points{};
            std::ranges::transform(triangle, points.begin(), [](const exact_point& p) { return exact_xz{p.x, p.z}; });
            if (math.cross(wide_xz::from(points[0]), wide_xz::from(points[1]), wide_xz::from(points[2])).sign() < 0)
                std::ranges::reverse(points);
            for (std::size_t j = 0; j < points.size(); ++j) {
                const edge value{points[j], points[(j + 1) % points.size()]};
                if (edges.erase({value.b, value.a}) == 0 && !edges.insert(value).second)
                    reject(refusal(refusal_reason::surface_paint_boundary_invalid).surface_id(surface.ground.id));
            }
        }
    }
    std::pmr::map<exact_xz, std::size_t> appearances(&memory);
    std::pmr::set<exact_xz> vertices(&memory);
    for (const auto& item : boundaries) {
        for (const auto& value : item.edges) {
            vertices.insert(value.a);
            vertices.insert(value.b);
        }
        for (const auto& point : vertices)
            ++appearances[point];
        vertices.clear();
    }
    const auto pose = pose_of(surface);
    for (auto& item : boundaries) {
        simplify(item, appearances, math, memory);
        const auto frozen = freeze_edges(scope, item, pose, memory);
        publish_slabs(result, surface, item.material, frozen, math, charges, bytes, memory);
    }
    bytes.release(workspace);
}

} // namespace

std::optional<resource_pose> pose_of(const effective_surface& surface) noexcept {
    if (const auto& pose = surface.pose)
        return resource_pose(effective_transform{pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale});
    return std::nullopt;
}

surface_triangle triangle_of(const ground_shape_view& shape, const ground_face& face) noexcept {
    return {shape.exact[face.a], shape.exact[face.b], shape.exact[face.c]};
}

const surface_patch& acquired(const space_patch_read& read) {
    if (read.payload != nullptr && read.status == surface_patch_status::present)
        return *read.payload;
    reject(refusal(refusal_reason::patch_unavailable)
               .surface_id(read.key.surface_id)
               .patch(read.key)
               .patch_status(static_cast<std::uint8_t>(read.status)));
}

std::pmr::vector<source> capture_sources(const fp::FpScope& scope, std::span<const source_input> inputs,
                                         arithmetic& math, work& charges, preparation_bytes& bytes,
                                         std::pmr::memory_resource& memory) {
    const auto prior = bytes.current();
    std::pmr::vector<compiled_source> compiled(&memory);
    compiled.reserve(inputs.size());
    for (const auto& input : inputs) {
        auto adapter = input.surface->ground;
        adapter.role = static_cast<std::uint8_t>(surface_role::support_floor);
        adapter.paint_priority = 0;
        const auto check = take(validate_ground(adapter, *input.patch));
        const auto start = bytes.current();
        bytes.before_compile(check, cell_mask::all(), preparation_bytes::subdivisions(*input.patch));
        auto shape = take(compile_ground(check, {}, memory));
        bytes.complete({.start = start, .retained = preparation_bytes::compiled(shape.data())});
        compiled.push_back({input.surface, std::move(shape)});
    }
    std::pmr::vector<source> result(&memory);
    const auto rows = std::span(compiled);
    for (std::size_t start = 0; start < rows.size();) {
        std::size_t end = start + 1;
        while (end < rows.size() && rows[end].surface == rows[start].surface)
            ++end;
        boundaries_for(result, scope, rows.subspan(start, end - start), math, charges, bytes, memory);
        start = end;
    }
    std::pmr::vector<std::size_t> order(result.size(), &memory);
    for (std::size_t i = 0; i < order.size(); ++i)
        order[i] = i;
    std::ranges::sort(order, [&](const auto a, const auto b) {
        if (result[a].priority != result[b].priority)
            return result[a].priority > result[b].priority;
        const auto id = ordinal_compare(result[a].id, result[b].id);
        return id == 0 ? a < b : id < 0;
    });
    std::pmr::vector<source> ordered(&memory);
    ordered.reserve(result.size());
    for (const auto index : order)
        ordered.push_back(std::move(result[index]));
    std::size_t retained = 0;
    for (const auto& row : ordered)
        retained += preparation_bytes::source_polygon(row.points.size());
    bytes.complete({.start = prior, .retained = retained});
    return ordered;
}

} // namespace khaoz::worlddata::map::paint
