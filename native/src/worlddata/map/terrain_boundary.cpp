#include "terrain_boundary.hpp"

#include "int128.hpp"
#include "membership_patch_geometry.hpp"
#include "space_geometry.hpp"
#include "terrain_byte_sizes.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
namespace charge = terrain_byte_sizes;
static_assert(sizeof(terrain_boundary_vertices::value_type) <= charge::seam_vertex);

refusal unresolved(record_ref chain) {
    return refusal(reason::space_chain_unresolved).record_id(chain.id).patch(chain.anchor);
}

template <typename BeginRow, typename Add>
void walk_boundary(const fp::FpScope& scope, const ground_surface& surface, const surface_patch& patch,
                   BeginRow begin_row, Add add) {
    const auto error = [&] {
        return refusal(reason::geometry_not_representable).surface_id(surface.id).patch(patch.data().key);
    };
    const auto valid = terrain_value_or(validate_ground(surface, patch), error);
    const auto anchored = submission_anchor_of(valid);
    if (const auto* precision = std::get_if<exact_status>(&anchored))
        require(*precision);
    const membership_patch_geometry geometry(scope, valid, terrain_value_or(anchored, error));
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    for (int z = 0; z < patch.data().rectangle.depth; ++z) {
        begin_row(z);
        for (int x = 0; x < patch.data().rectangle.width; ++x) {
            for (const auto corner :
                 {patch_cell{x, z}, patch_cell{x + 1, z}, patch_cell{x, z + 1}, patch_cell{x + 1, z + 1}}) {
                ground_vertex vertex;
                if (!geometry.corner(corner, vertex))
                    throw not_exact(exact_status::overflow);
                add(geometry, vertex, true);
            }
            if (!patch_present(patch.data(), {x, z}))
                continue;
            std::size_t count = 0;
            if (!geometry.parents({x, z}, parents, count))
                throw not_exact(exact_status::overflow);
            for (const auto& parent : std::span{parents}.first(count)) {
                std::size_t vertices_in_parent = 0;
                if (!geometry.boundary({x, z}, parent, boundary, vertices_in_parent))
                    throw not_exact(exact_status::overflow);
                for (const auto& vertex : std::span{boundary}.first(vertices_in_parent))
                    add(geometry, vertex, false);
            }
        }
    }
}

struct requested_vertex {
    lattice_address address;
    std::optional<exact_point> point;
};

std::pmr::vector<requested_vertex> search_boundary(const fp::FpScope& scope, const ground_surface& surface,
                                                   const surface_patch& patch, std::span<const chain_vertex> chain,
                                                   scene_acquisition_admission::workspace& admission,
                                                   std::pmr::memory_resource& memory) {
    constexpr auto requested_bytes = charge::seam_vertex + charge::reference;
    static_assert(sizeof(requested_vertex) <= requested_bytes);
    admission.reserve(chain.size() * requested_bytes);
    std::pmr::vector<requested_vertex> requested(&memory);
    requested.reserve(chain.size());
    for (const auto& vertex : chain)
        requested.push_back({vertex.vertex.address, {}});
    std::ranges::sort(requested, terrain_address_less{}, &requested_vertex::address);
    auto scratch = admission.subscope();
    terrain_boundary_frontier frontier(scratch, memory);
    const auto& source = patch.data();
    const auto origin_x = signed_product(source.key.slot_x, slot_cells_per_side) + int128{source.rectangle.min_x};
    const auto origin_z = signed_product(source.key.slot_z, slot_cells_per_side) + int128{source.rectangle.min_z};
    walk_boundary(
        scope, surface, patch,
        [&](int row) {
            const auto z = origin_z + int128{row};
            if (!fits_int64(z))
                throw not_exact(exact_status::overflow);
            frontier.advance(low_int64(z));
        },
        [&](const membership_patch_geometry& geometry, const ground_vertex& vertex, bool stored) {
            if (vertex.address.denominator != 1) {
                frontier.observe(vertex, source.key);
            } else if (!stored) {
                const auto x = static_cast<std::int32_t>(low_int64(int128{vertex.address.x} - origin_x));
                const auto z = static_cast<std::int32_t>(low_int64(int128{vertex.address.z} - origin_z));
                ground_vertex corner;
                if (!geometry.corner({x, z}, corner))
                    throw not_exact(exact_status::overflow);
                if (auto failure = check_shared_vertex(corner.exact, vertex, source.key))
                    reject(*failure);
            }
            const auto match =
                std::ranges::lower_bound(requested, vertex.address, terrain_address_less{}, &requested_vertex::address);
            if (match != requested.end() && match->address == vertex.address)
                match->point = vertex.exact;
        });
    return requested;
}

std::pmr::vector<exact_point> resolve(const fp::FpScope& scope, const map_effective_view& view, record_ref reference,
                                      const boundary_chain& chain, scene_acquisition_admission::workspace& admission,
                                      std::pmr::memory_resource& memory) try {
    if (chain.kind > chain_kind::authored || chain.vertices.size() < 2 || chain.vertices.size() > 4097 ||
        (chain.kind == chain_kind::surface_edge) != chain.source_patch.has_value())
        reject(unresolved(reference).resolution_status(2));

    auto scratch = admission.subscope();
    std::pmr::vector<requested_vertex> vertices(&memory);
    if (chain.source_patch) {
        const auto* surface = view.surface(chain.source_patch->surface_id);
        const auto read = view.patch(*chain.source_patch);
        if (surface == nullptr || read.payload == nullptr || read.status != surface_patch_status::present)
            reject(unresolved(reference));
        vertices = search_boundary(scope, surface->ground, *read.payload, chain.vertices, scratch, memory);
    }
    std::pmr::vector<exact_point> points(&memory);
    admission.reserve(chain.vertices.size() * membership_byte_sizes::exact_point);
    points.reserve(chain.vertices.size());
    for (const auto& vertex : chain.vertices) {
        const auto* surface = view.surface(vertex.vertex.surface_id);
        if (surface == nullptr)
            reject(unresolved(reference));
        exact_point local;
        if (chain.source_patch) {
            const auto found = std::ranges::lower_bound(vertices, vertex.vertex.address, terrain_address_less{},
                                                        &requested_vertex::address);
            if (vertex.height_units || vertex.vertex.surface_id != chain.source_patch->surface_id ||
                found == vertices.end() || found->address != vertex.vertex.address)
                reject(unresolved(reference));
            if (const auto point = found->point)
                local = *point;
            else
                reject(unresolved(reference));
        } else {
            const auto height_units = vertex.height_units;
            if (!height_units)
                reject(unresolved(reference));
            exact_xz at;
            exact_value units;
            require(exact_value::make(*height_units, 1, units));
            require(frame_world(surface->ground.frame, vertex.vertex.address, at));
            require(frame_metres(surface->ground.frame, units, local.y));
            local.x = at.x;
            local.z = at.z;
        }
        points.push_back(terrain_value_or(placed_point(scope, *surface, local), [&] {
            return refusal(reason::geometry_not_representable).record_id(reference.id).operation("ResolveChain");
        }));
    }
    return points;
} catch (const not_exact&) {
    reject(refusal(reason::geometry_not_representable).record_id(reference.id).operation("ResolveChain"));
}

submission_anchor wall_anchor(std::span<const exact_point> lower, std::span<const exact_point> upper) {
    auto min_x = lower.front().x;
    auto min_y = lower.front().y;
    auto max_y = upper.front().y;
    auto min_z = lower.front().z;
    for (std::size_t i = 0; i < lower.size(); ++i) {
        min_x = std::min(min_x, lower[i].x);
        min_y = std::min(min_y, lower[i].y);
        max_y = std::max(max_y, upper[i].y);
        min_z = std::min(min_z, lower[i].z);
    }
    exact_value middle;
    require(max_y.subtract(min_y, middle));
    require(middle.divide_by_positive(2, middle));
    require(min_y.add(middle, middle));
    return {min_x.floor(), middle.floor(), min_z.floor()};
}

void check_offsets(std::span<const exact_point> points, submission_anchor anchor) {
    exact_value origin_x, origin_y, origin_z;
    require(exact_value::make(anchor.x, 1, origin_x));
    require(exact_value::make(anchor.y, 1, origin_y));
    require(exact_value::make(anchor.z, 1, origin_z));
    for (const auto point : points) {
        exact_value local;
        require(point.x.subtract(origin_x, local));
        require(point.y.subtract(origin_y, local));
        require(point.z.subtract(origin_z, local));
    }
}

} // namespace

bool terrain_address_less::operator()(lattice_address first, lattice_address second) const noexcept {
    if (first.z != second.z)
        return first.z < second.z;
    if (first.x != second.x)
        return first.x < second.x;
    return first.denominator < second.denominator;
}

bool terrain_boundary_row_less::operator()(const lattice_address& first, const lattice_address& last) const noexcept {
    const auto z = signed_product(first.z, last.denominator) <=> signed_product(last.z, first.denominator);
    return z == 0 ? terrain_address_less{}(first, last) : z < 0;
}

std::pmr::memory_resource* terrain_boundary_frontier::reserve_header(scene_acquisition_admission::workspace& scratch,
                                                                     std::pmr::memory_resource& memory) {
    scratch.reserve(charge::seam_vertex + charge::tree_links);
    return &memory;
}

terrain_boundary_frontier::terrain_boundary_frontier(scene_acquisition_admission::workspace& scratch,
                                                     std::pmr::memory_resource& memory)
    : scratch_(scratch), vertices_(reserve_header(scratch, memory)) {}

void terrain_boundary_frontier::advance(std::int64_t z) noexcept {
    while (!vertices_.empty()) {
        const auto first = vertices_.begin();
        if (int128{first->first.z} >= signed_product(z, first->first.denominator))
            break;
        vertices_.erase(first);
        scratch_.release(charge::seam_vertex + charge::tree_links);
    }
}

void terrain_boundary_frontier::observe(const ground_vertex& vertex, patch_key_view patch) {
    const auto first = vertices_.lower_bound(vertex.address);
    if (first != vertices_.end() && first->first == vertex.address) {
        if (auto failure = check_shared_vertex(first->second, vertex, patch))
            reject(*failure);
        return;
    }
    scratch_.reserve(charge::seam_vertex + charge::tree_links);
    vertices_.emplace_hint(first, vertex.address, vertex.exact);
}

std::uint64_t terrain_boundary_bytes(const surface_patch_view& patch) noexcept {
    const auto width = static_cast<std::uint64_t>(patch.rectangle.width);
    const auto depth = static_cast<std::uint64_t>(patch.rectangle.depth);
    auto rows = (width + 1) * (depth + 1) + 1;
    for (const auto word : patch.presence)
        rows += 4ULL * static_cast<std::uint64_t>(std::popcount(word));
    for (const auto& edge : patch.edge_subdivisions)
        rows += static_cast<std::uint64_t>(edge.segments - 1);
    return rows * (charge::seam_vertex + charge::tree_links);
}

terrain_boundary_vertices terrain_boundary(const fp::FpScope& scope, const ground_surface& surface,
                                           const surface_patch& patch, std::pmr::memory_resource& memory) {
    terrain_boundary_vertices vertices(&memory);
    walk_boundary(
        scope, surface, patch, [](int) {},
        [&](const membership_patch_geometry&, const ground_vertex& vertex, bool) {
            const auto [position, inserted] = vertices.try_emplace(vertex.address, vertex.exact);
            if (!inserted)
                if (auto failure = check_shared_vertex(position->second, vertex, patch.data().key))
                    reject(*failure);
        });
    return vertices;
}

void capture_terrain_wall(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                          const wall_strip& strip, const boundary_chain& low, const boundary_chain& high,
                          scene_acquisition_admission::workspace& admission,
                          std::pmr::vector<terrain_canonical_face>& rows, std::pmr::memory_resource& memory) {
    auto scratch = admission.subscope();
    const auto lower = resolve(scope, view, strip.lower_chain, low, scratch, memory);
    const auto upper = resolve(scope, view, strip.upper_chain, high, scratch, memory);
    const auto error = [&](reason kind) { return refusal(kind).record_id(id); };
    if (strip.facing > strip_facing::two_sided)
        reject(error(reason::schema_enum_unsupported)
                   .field_path("Facing")
                   .enum_type("MapStripFacing")
                   .actual_integer(static_cast<std::uint8_t>(strip.facing)));
    const auto count = static_cast<std::uint32_t>(lower.size());
    if (count != upper.size())
        reject(error(reason::schema_array_length_mismatch)
                   .field_path("Upper.Points")
                   .actual_count(static_cast<std::int64_t>(upper.size()))
                   .expected_count(count));

    const auto maximum = 4ULL * (count - 1);
    scratch.reserve_compilation(maximum, charge::wall_face * maximum);
    const auto vertex = [&](std::uint32_t index) { return index < count ? lower[index] : upper[index - count]; };
    struct wall_face {
        std::uint32_t segment;
        std::uint8_t parent;
        std::uint32_t b;
        std::uint32_t c;
        float3 normal;
        boundary_side side;
    };
    static_assert(sizeof(wall_face) <= charge::wall_face);
    std::pmr::vector<wall_face> faces(&memory);
    faces.reserve(static_cast<std::size_t>(maximum));
    submission_anchor anchor{};
    try {
        for (std::uint32_t i = 0; i < count; ++i) {
            if (lower[i].x != upper[i].x || lower[i].z != upper[i].z)
                reject(error(reason::geometry_vertex_sequence_invalid).index(static_cast<std::int32_t>(i)));
            if (lower[i].y > upper[i].y)
                reject(error(reason::surface_wall_height_inverted).index(static_cast<std::int32_t>(i)));
        }
        anchor = wall_anchor(lower, upper);
        check_offsets(lower, anchor);
        check_offsets(upper, anchor);
        for (std::uint32_t i = 0; i + 1 < count; ++i) {
            exact_value dx, dz;
            require(lower[i + 1].x.subtract(lower[i].x, dx));
            require(lower[i + 1].z.subtract(lower[i].z, dz));
            if (dx.sign() == 0 && dz.sign() == 0)
                continue;
            const auto x = dz.to_double(scope), z = -dx.to_double(scope);
            const auto scale = std::max(std::abs(x), std::abs(z));
            const auto nx = static_cast<float>(x / scale), nz = static_cast<float>(z / scale);
            const auto length = std::sqrt(nx * nx + nz * nz);
            const float3 normal{nx / length, 0, nz / length};
            if (!std::isfinite(normal.x) || !std::isfinite(normal.z))
                reject(error(reason::geometry_not_representable)
                           .index(static_cast<std::int32_t>(i))
                           .operation("wall strip normal"));
            const auto triangle = [&](std::uint8_t parent, std::uint32_t b, std::uint32_t c) {
                if (strip.facing != strip_facing::back)
                    faces.push_back({i, parent, c, b, normal, boundary_side::front});
                if (strip.facing != strip_facing::front)
                    faces.push_back({i, parent, b, c, {-normal.x, -normal.y, -normal.z}, boundary_side::back});
            };
            if (lower[i + 1].y != upper[i + 1].y)
                triangle(0, i + 1, count + i + 1);
            if (lower[i].y != upper[i].y)
                triangle(1, i + 1 + count, i + count);
        }
    } catch (const not_exact&) {
        reject(error(reason::geometry_not_representable).operation("wall strip geometry"));
    }
    admission.reserve(charge::canonical * faces.size());
    rows.reserve(faces.size());
    for (const auto& face : faces) {
        const terrain_face_key key{id, std::nullopt, static_cast<std::int32_t>(face.segment), face.parent,
                                   0,  face.side};
        rows.push_back({key,
                        terrain_face_role::wall,
                        face.segment,
                        face.b,
                        face.c,
                        face.normal,
                        {vertex(face.segment), vertex(face.b), vertex(face.c)},
                        {strip.material_id, 0, false, false},
                        anchor});
    }
}

} // namespace khaoz::worlddata::map
