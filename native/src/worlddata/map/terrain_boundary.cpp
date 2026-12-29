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
#include <functional>
#include <span>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
namespace charge = terrain_byte_sizes;
thread_local std::size_t boundary_walks = 0;
thread_local std::size_t boundary_lookup_steps = 0;
static_assert(sizeof(terrain_boundary_vertices::value_type) <= charge::seam_vertex);

refusal unresolved(record_ref chain) {
    return refusal(reason::space_chain_unresolved).record_id(chain.id).patch(chain.anchor);
}

bool valid_wall_chain(const boundary_chain& chain) noexcept {
    return chain.kind <= chain_kind::authored && chain.vertices.size() >= 2 && chain.vertices.size() <= 4097 &&
           (chain.kind == chain_kind::surface_edge) == chain.source_patch.has_value();
}

template <typename BeginRow, typename Add>
void walk_geometry(const membership_patch_geometry& geometry, patch_rectangle cells, BeginRow begin_row, Add add) {
    const auto& patch = geometry.patch();
    std::array<membership_parent_vertices, max_cell_triangles> parents;
    std::array<ground_vertex, max_parent_children> boundary;
    for (int z = cells.min_z; z < cells.min_z + cells.depth; ++z) {
        begin_row(z);
        for (int x = cells.min_x; x < cells.min_x + cells.width; ++x) {
            for (const auto corner :
                 {patch_cell{x, z}, patch_cell{x + 1, z}, patch_cell{x, z + 1}, patch_cell{x + 1, z + 1}}) {
                ground_vertex vertex;
                if (!geometry.corner(corner, vertex))
                    throw not_exact(exact_status::overflow);
                add(geometry, vertex, true);
            }
            if (!patch_present(patch, {x, z}))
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
    const auto& rect = patch.data().rectangle;
    walk_geometry(geometry, {0, 0, rect.width, rect.depth}, begin_row, add);
}

std::pair<std::int32_t, std::int32_t> touching_cells(std::pair<exact_value, exact_value> interval, int128 origin,
                                                     std::int32_t size) {
    const auto [first, last] = interval;
    const auto low = std::max(int128{std::min(first, last).ceiling()} - int128{1}, origin);
    const auto high = std::min(int128{std::max(first, last).floor()}, origin + int128{size - 1});
    if (low > high)
        return {0, -1};
    return {static_cast<std::int32_t>(low_int64(low - origin)), static_cast<std::int32_t>(low_int64(high - origin))};
}

template <typename Record>
void search_boundary(const fp::FpScope& scope, const ground_surface& surface, const surface_patch& patch,
                     scene_acquisition_admission::workspace& admission, std::pmr::memory_resource& memory,
                     Record record) {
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
            record(vertex);
        });
}

std::pmr::vector<exact_point> resolve(const fp::FpScope& scope, const map_effective_view& view, record_ref reference,
                                      const boundary_chain& chain, terrain_wall_sources& sources,
                                      scene_acquisition_admission::workspace& admission,
                                      std::pmr::memory_resource& memory) try {
    if (!valid_wall_chain(chain))
        reject(unresolved(reference).resolution_status(2));

    const auto source = chain.source_patch;
    const surface_patch* source_patch = nullptr;
    if (source) {
        const auto* surface = view.surface(source->surface_id);
        const auto read = view.patch(*source);
        if (surface == nullptr || read.payload == nullptr || read.status != surface_patch_status::present)
            reject(unresolved(reference));
        source_patch = read.payload;
        sources.prepare(scope, surface->ground, *source_patch);
    }
    std::pmr::vector<exact_point> points(&memory);
    admission.reserve(chain.vertices.size() * membership_byte_sizes::exact_point);
    points.reserve(chain.vertices.size());
    for (const auto& vertex : chain.vertices) {
        const auto* surface = view.surface(vertex.vertex.surface_id);
        if (surface == nullptr)
            reject(unresolved(reference));
        exact_point local;
        if (source_patch != nullptr) {
            if (vertex.height_units || vertex.vertex.surface_id != source_patch->data().key.surface_id)
                reject(unresolved(reference));
            if (const auto point = sources.point(surface->ground, source_patch->data(), vertex.vertex.address))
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
    if (source)
        sources.consume(*source);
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

std::size_t terrain_boundary_walks() noexcept { return boundary_walks; }

std::size_t terrain_boundary_lookup_steps() noexcept { return boundary_lookup_steps; }

void check_terrain_boundary(const membership_patch_geometry& geometry, std::pmr::memory_resource& memory) {
    ++boundary_walks;
    terrain_boundary_vertices vertices(&memory);
    const auto& patch = geometry.patch();
    walk_geometry(
        geometry, {0, 0, patch.rectangle.width, patch.rectangle.depth}, [](int) {},
        [&](const membership_patch_geometry&, const ground_vertex& vertex, bool) {
            const auto [position, inserted] = vertices.try_emplace(vertex.address, vertex.exact);
            if (!inserted)
                if (auto failure = check_shared_vertex(position->second, vertex, patch.key))
                    reject(*failure);
        });
}

namespace {

struct terrain_lattice_range {
    std::pair<exact_value, exact_value> x;
    std::pair<exact_value, exact_value> z;
};

exact_xz lattice_coordinates(lattice_address address) {
    exact_xz result;
    require(exact_value::make(address.x, address.denominator, result.x));
    require(exact_value::make(address.z, address.denominator, result.z));
    return result;
}

terrain_lattice_range lattice_range(lattice_address first, lattice_address last) {
    const auto from = lattice_coordinates(first), to = lattice_coordinates(last);
    return {{from.x, to.x}, {from.z, to.z}};
}

patch_rectangle cells_for(const surface_patch_view& patch, const terrain_lattice_range& range) {
    const auto& rect = patch.rectangle;
    const auto origin_x = signed_product(patch.key.slot_x, slot_cells_per_side) + int128{rect.min_x};
    const auto origin_z = signed_product(patch.key.slot_z, slot_cells_per_side) + int128{rect.min_z};
    const auto [x0, x1] = touching_cells(range.x, origin_x, rect.width);
    const auto [z0, z1] = touching_cells(range.z, origin_z, rect.depth);
    return {x0, z0, x1 - x0 + 1, z1 - z0 + 1};
}

bool contains_address(std::pair<exact_value, exact_value> ends, exact_value value) noexcept {
    return std::min(ends.first, ends.second) <= value && value <= std::max(ends.first, ends.second);
}

} // namespace

terrain_boundary_addresses terrain_edge_addresses(const membership_patch_geometry& geometry, lattice_address first,
                                                  lattice_address last, std::pmr::memory_resource& memory) {
    terrain_boundary_addresses result(&memory);
    const auto range = lattice_range(first, last);
    const auto cells = cells_for(geometry.patch(), range);
    const auto add = [&](lattice_address address) {
        const auto point = lattice_coordinates(address);
        if (contains_address(range.x, point.x) && contains_address(range.z, point.z))
            result.insert(address);
    };
    for (auto z = cells.min_z; z < cells.min_z + cells.depth; ++z)
        for (auto x = cells.min_x; x < cells.min_x + cells.width; ++x)
            if (!geometry.visit_addresses({x, z}, add))
                throw not_exact(exact_status::overflow);
    return result;
}

std::optional<exact_point> terrain_boundary_point(const membership_patch_geometry& geometry, lattice_address address) {
    const auto denominator = address.denominator;
    if (denominator < 1 || denominator > 64)
        return std::nullopt;
    const auto& patch = geometry.patch();
    const auto& rect = patch.rectangle;
    const auto span = std::int64_t{slot_cells_per_side} * denominator;
    const auto across =
        int128{address.x} - signed_product(patch.key.slot_x, span) - signed_product(rect.min_x, denominator);
    const auto along =
        int128{address.z} - signed_product(patch.key.slot_z, span) - signed_product(rect.min_z, denominator);
    if (across.negative() || along.negative() || across > signed_product(rect.width, denominator) ||
        along > signed_product(rect.depth, denominator))
        return std::nullopt;

    const auto x = low_int64(across), z = low_int64(along);
    const auto column = static_cast<std::int32_t>(x / denominator);
    const auto row = static_cast<std::int32_t>(z / denominator);
    if (denominator == 1) {
        ++boundary_lookup_steps;
        ground_vertex corner{};
        if (!geometry.corner({column, row}, corner))
            throw not_exact(exact_status::overflow);
        return corner.exact;
    }
    const auto fraction_x = static_cast<std::int32_t>(x % denominator);
    const auto fraction_z = static_cast<std::int32_t>(z % denominator);
    if (fraction_x != 0 && fraction_z == 0) {
        if (row > 0)
            if (auto point = geometry.edge_point({{column, row - 1}, cell_edge::north, fraction_x, denominator},
                                                 boundary_lookup_steps))
                return point;
        if (row < rect.depth)
            return geometry.edge_point({{column, row}, cell_edge::south, fraction_x, denominator},
                                       boundary_lookup_steps);
    }
    if (fraction_z != 0 && fraction_x == 0) {
        if (column > 0)
            if (auto point = geometry.edge_point({{column - 1, row}, cell_edge::east, fraction_z, denominator},
                                                 boundary_lookup_steps))
                return point;
        if (column < rect.width)
            return geometry.edge_point({{column, row}, cell_edge::west, fraction_z, denominator},
                                       boundary_lookup_steps);
    }
    return std::nullopt;
}

namespace {

constexpr auto requested_row_bytes = charge::seam_vertex + charge::reference + charge::tree_links;

struct patch_before {
    bool operator()(patch_key_view first, patch_key_view last) const noexcept { return key_compare(first, last) < 0; }
};

patch_key_view source_patch_of(const boundary_chain* chain) noexcept {
    return chain->source_patch.value_or(patch_key_view{});
}

std::pmr::memory_resource* admit_requested_header(scene_acquisition_admission::workspace& ledger,
                                                  std::pmr::memory_resource& memory) {
    ledger.reserve(requested_row_bytes);
    return &memory;
}

} // namespace

terrain_wall_sources::prepared_source::prepared_source(scene_acquisition_admission::workspace& admission,
                                                       std::pmr::memory_resource& memory)
    : ledger(admission.subscope()), points(admit_requested_header(ledger, memory)) {}

terrain_wall_sources::terrain_wall_sources(scene_acquisition_admission::workspace& admission,
                                           std::pmr::memory_resource& memory, std::size_t strip_count)
    : admission_(admission), memory_(memory), chains_(&memory), sources_(&memory) {
    admission_.reserve(2U * strip_count * charge::reference);
    chains_.reserve(2U * strip_count);
}

void terrain_wall_sources::add(const boundary_chain* chain) {
    if (chain != nullptr && chain->source_patch && valid_wall_chain(*chain))
        chains_.push_back(chain);
}

void terrain_wall_sources::index() {
    std::ranges::sort(chains_, [](const auto* first, const auto* last) {
        if (const auto comparison = key_compare(source_patch_of(first), source_patch_of(last)); comparison != 0)
            return comparison < 0;
        return std::less<const boundary_chain*>{}(first, last);
    });
    const auto runs = [&](auto visit) {
        auto remaining = std::span<const boundary_chain* const>(chains_);
        while (!remaining.empty()) {
            const auto key = source_patch_of(remaining.front());
            const auto end = std::ranges::upper_bound(remaining, key, patch_before{}, source_patch_of);
            const auto count = static_cast<std::size_t>(end - remaining.begin());
            visit(key, remaining.first(count));
            remaining = remaining.subspan(count);
        }
    };
    std::size_t count = 0;
    runs([&](auto, auto) { ++count; });
    constexpr auto source_bytes = 176U;
    static_assert(!membership_byte_sizes::release_container_layout || sizeof(source) <= source_bytes);
    admission_.reserve(count * source_bytes);
    sources_.reserve(count);
    runs([&](auto key, auto chains) { sources_.push_back({key, chains, chains.size(), {}}); });
}

std::span<terrain_wall_sources::source>::iterator terrain_wall_sources::find(patch_key_view patch) {
    return std::ranges::lower_bound(std::span(sources_), patch, patch_before{}, &source::key);
}

std::span<const terrain_wall_sources::source>::iterator terrain_wall_sources::find(patch_key_view patch) const {
    return std::ranges::lower_bound(std::span(sources_), patch, patch_before{}, &source::key);
}

void terrain_wall_sources::prepare(const fp::FpScope& scope, const ground_surface& surface,
                                   const surface_patch& patch) {
    const auto found = find(patch.data().key);
    if (found->prepared)
        return;
    auto& prepared = found->prepared.emplace(admission_, memory_);
    static_assert(sizeof(requested_points::value_type) <= requested_row_bytes - charge::tree_links);
    const boundary_chain* previous = nullptr;
    for (const auto* chain : found->chains) {
        if (chain == previous)
            continue;
        previous = chain;
        for (const auto& vertex : chain->vertices) {
            const auto address = vertex.vertex.address;
            if (address.denominator == 1)
                continue;
            const auto match = prepared.points.lower_bound(address);
            if (match == prepared.points.end() || match->first != address) {
                prepared.ledger.reserve(requested_row_bytes);
                prepared.points.emplace_hint(match, address, std::nullopt);
            }
        }
    }
    search_boundary(scope, surface, patch, prepared.ledger, memory_, [&](const ground_vertex& vertex) {
        if (vertex.address.denominator != 1) {
            const auto row = prepared.points.find(vertex.address);
            if (row != prepared.points.end())
                row->second = vertex.exact;
        }
    });
    ++walks_;
}

std::optional<exact_point> terrain_wall_sources::point(const ground_surface& surface, const surface_patch_view& patch,
                                                       lattice_address address) const {
    if (address.denominator == 1) {
        // The walk already validated every stored corner, including corners beside holes.
        const auto x =
            int128{address.x} - signed_product(patch.key.slot_x, slot_cells_per_side) - int128{patch.rectangle.min_x};
        const auto z =
            int128{address.z} - signed_product(patch.key.slot_z, slot_cells_per_side) - int128{patch.rectangle.min_z};
        if (!fits_int64(x) || !fits_int64(z))
            return std::nullopt;
        const auto column = low_int64(x);
        const auto row = low_int64(z);
        if (column < 0 || column > patch.rectangle.width || row < 0 || row > patch.rectangle.depth)
            return std::nullopt;
        const auto height = corner_height(patch, static_cast<std::int32_t>(column), static_cast<std::int32_t>(row));
        exact_value units, y;
        exact_xz xz;
        require(exact_value::make(height, 1, units));
        require(frame_metres(surface.frame, units, y));
        require(frame_world(surface.frame, address, xz));
        return exact_point{xz.x, y, xz.z};
    }

    const auto row = find(patch.key);
    if (const auto& prepared = row->prepared) {
        const auto entry = prepared->points.find(address);
        if (entry != prepared->points.end())
            return entry->second;
    }
    return std::nullopt;
}

void terrain_wall_sources::consume(patch_key_view patch) {
    const auto row = find(patch);
    if (--row->remaining == 0)
        row->prepared.reset();
}

void capture_terrain_wall(const fp::FpScope& scope, const map_effective_view& view, std::string_view id,
                          const wall_strip& strip, const boundary_chain& low, const boundary_chain& high,
                          terrain_wall_sources& sources, scene_acquisition_admission::workspace& admission,
                          std::pmr::vector<terrain_canonical_face>& rows, std::pmr::memory_resource& memory) {
    auto scratch = admission.subscope();
    const auto lower = resolve(scope, view, strip.lower_chain, low, sources, scratch, memory);
    const auto upper = resolve(scope, view, strip.upper_chain, high, sources, scratch, memory);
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
