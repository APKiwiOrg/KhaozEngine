#include "common/fp_scope.hpp"
#include "ground_paint_source.hpp"
#include "ground_vertices.hpp"
#include "membership_byte_sizes.hpp"
#include "prefab_inventory_count.hpp"

#include "worlddata/tiles/vector_math.hpp"

#include <algorithm>
#include <bitset>
#include <cmath>
#include <cstdlib>
#include <limits>
#include <memory>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using enum refusal_reason;

constexpr std::size_t side = 64;
constexpr std::size_t corner_slots = (side + 1) * (side + 1);
constexpr std::size_t edge_slots = side * (side + 1);
constexpr std::uint32_t unused = std::numeric_limits<std::uint32_t>::max();

struct cell_at {
    std::int32_t x;
    std::int32_t z;
    std::int32_t slot;
    std::size_t index;
};

bool present(const surface_patch_view& patch, std::size_t index) noexcept {
    return (patch.presence[index / 64] & (std::uint64_t{1} << (index % 64))) != 0;
}

cell_at cell_of(const surface_patch_view& patch, std::int32_t x, std::int32_t z) noexcept {
    const auto& r = patch.rectangle;
    return {x, z, slot_cell(r.min_x + x, r.min_z + z), static_cast<std::size_t>(z * r.width + x)};
}

std::size_t describe(const surface_patch_view& patch, const cell_at& at, cell_triangles& parents) noexcept {
    const auto& cell = patch.cells[at.index];
    const auto split = split_sw_ne(heights_of(patch, at.x, at.z), {cell.cut, cell.rotation, cell.topology});
    const auto* diagonal = std::get_if<bool>(&split);
    const auto cut = cell.overlay == 0 ? std::uint8_t{0} : cell.cut;
    return triangulate(cut, cell.rotation, diagonal != nullptr && *diagonal, parents);
}

std::array<std::uint8_t, 4> cell_segments(const surface_patch_view& patch, const cell_at& at) noexcept {
    std::array<std::uint8_t, 4> segments{};
    for (const auto& item : patch.edge_subdivisions)
        if (item.x == at.x && item.z == at.z)
            segments[item.edge] = static_cast<std::uint8_t>(item.segments);
    return segments;
}

/// Corners first, then the middles of edges along x, then the middles of edges along z.
class patch_point_slots {
  public:
    explicit patch_point_slots(patch_rectangle rectangle) noexcept
        : width_(static_cast<std::size_t>(rectangle.width)), depth_(static_cast<std::size_t>(rectangle.depth)),
          corners_((width_ + 1) * (depth_ + 1)), x_edges_(width_ * (depth_ + 1)) {}

    [[nodiscard]] std::size_t size() const noexcept { return corners_ + x_edges_ + (width_ + 1) * depth_; }

    [[nodiscard]] std::size_t slot(const cell_at& at, lattice_point point) const noexcept {
        const auto x = static_cast<std::size_t>(at.x), z = static_cast<std::size_t>(at.z);
        const auto local = local_twice(point);
        const auto cx = x + static_cast<std::size_t>(local.x / 2), cz = z + static_cast<std::size_t>(local.z / 2);
        if (local.x != 1 && local.z != 1)
            return cz * (width_ + 1) + cx;
        if (local.x == 1)
            return corners_ + cz * width_ + x;
        return corners_ + x_edges_ + z * (width_ + 1) + cx;
    }

  private:
    std::size_t width_;
    std::size_t depth_;
    std::size_t corners_;
    std::size_t x_edges_;
};

struct tally {
    std::int64_t faces = 0;
    std::size_t inner_vertices = 0;
    std::size_t fallbacks = 0;
    std::bitset<corner_slots + 2 * edge_slots> points;

    [[nodiscard]] std::size_t vertices() const noexcept { return points.count() + inner_vertices; }
};

/// The segments of the four edges of each cell of a rectangle, by cell then edge.
class segment_table {
  public:
    explicit segment_table(const surface_patch_view& patch) noexcept {
        for (const auto& item : patch.edge_subdivisions)
            values_[4 * static_cast<std::size_t>(item.z * patch.rectangle.width + item.x) + item.edge] =
                static_cast<std::uint8_t>(item.segments);
    }

    [[nodiscard]] edge_segments at(std::size_t cell) const noexcept {
        return edge_segments{values_.data() + 4 * cell, 4};
    }

  private:
    std::array<std::uint8_t, 4 * side * side> values_{};
};

std::int64_t cell_faces(const surface_patch_view& patch, const cell_at& at, edge_segments segments) noexcept {
    cell_triangles parents{};
    const auto parent_count = describe(patch, at, parents);
    std::int64_t faces = 0;
    for (std::size_t p = 0; p < parent_count; ++p)
        faces += static_cast<std::int64_t>(count_children(parents[p], segments));
    return faces;
}

void count(const validated_ground& ground, const cell_mask& mask, bool logical, const segment_table& segments,
           tally& result) noexcept {
    const auto& patch = ground.patch();
    const patch_point_slots slots(patch.rectangle);
    cell_triangles parents{};
    for (std::int32_t z = 0; z < patch.rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < patch.rectangle.width; ++x) {
            const auto at = cell_of(patch, x, z);
            if (!mask.contains(at.slot) || !present(patch, at.index))
                continue;
            if (!logical && ground.fallback(patch.cells[at.index])) {
                ++result.fallbacks;
                continue;
            }
            const auto parent_count = describe(patch, at, parents);
            for (std::size_t p = 0; p < parent_count; ++p) {
                const auto children = count_children(parents[p], segments.at(at.index));
                result.faces += static_cast<std::int64_t>(children);
                // A divided parent adds its inserted points and the centre of its fan.
                if (children > 1)
                    result.inner_vertices += children - 3 + 1;
                for (const auto point : {parents[p].a, parents[p].b, parents[p].c})
                    result.points[slots.slot(at, point)] = true;
            }
        }
    }
}

fallback_cell fallback_of(const surface_patch_view& patch, const cell_at& at) noexcept {
    return {at.slot, heights_of(patch, at.x, at.z)};
}

struct layout {
    std::size_t exact, addresses, faces, offsets, fallback, first_face, paint, text;

    /// Rounded to the largest alignment, because the buffer may be handed out from either end.
    [[nodiscard]] std::size_t bytes() const noexcept {
        const auto used = exact * sizeof(exact_point) + addresses * sizeof(lattice_address) +
                          faces * sizeof(ground_face) + offsets * sizeof(float3) + fallback * sizeof(fallback_cell) +
                          first_face * sizeof(std::uint32_t) + paint * sizeof(paint_coverage) + text;
        return (used + alignof(exact_point) - 1) / alignof(exact_point) * alignof(exact_point);
    }
};

std::size_t charged_shape_bytes(const layout& sizes) noexcept {
    namespace charge = membership_byte_sizes;
    static_assert(alignof(exact_point) <= charge::rank);
    static_assert(sizeof(fallback_cell) <= charge::fallback_cell);
    static_assert(sizeof(std::uint32_t) <= charge::face_offset);
    const auto used = sizes.exact * charge::exact_point + sizes.addresses * charge::lattice_address +
                      sizes.faces * charge::ground_face + sizes.offsets * charge::float3 +
                      sizes.fallback * charge::fallback_cell + sizes.first_face * charge::face_offset +
                      sizes.paint * charge::paint_coverage + sizes.text;
    return (used + charge::rank - 1) / charge::rank * charge::rank;
}

struct arrays {
    std::span<exact_point> exact;
    std::span<lattice_address> addresses;
    std::span<ground_face> faces;
    std::span<float3> offsets;
    std::span<fallback_cell> fallback;
    std::span<std::uint32_t> first_face;
    std::span<paint_coverage> paint;
    std::span<char> text;
};

template <typename T> std::span<T> carve(std::pmr::memory_resource& area, std::size_t count) {
    static_assert(std::is_trivially_destructible_v<T>);
    if (count == 0)
        return {};
    auto* first = std::pmr::polymorphic_allocator<T>(&area).allocate(count);
    std::uninitialized_value_construct_n(first, count);
    return {first, count};
}

/// The parts stand in falling order of their alignment, so no padding lies between them.
arrays carve_all(void* block, const layout& sizes) {
    std::pmr::monotonic_buffer_resource area(block, sizes.bytes(), std::pmr::null_memory_resource());
    arrays result;
    result.exact = carve<exact_point>(area, sizes.exact);
    result.addresses = carve<lattice_address>(area, sizes.addresses);
    result.faces = carve<ground_face>(area, sizes.faces);
    result.offsets = carve<float3>(area, sizes.offsets);
    result.fallback = carve<fallback_cell>(area, sizes.fallback);
    result.first_face = carve<std::uint32_t>(area, sizes.first_face);
    result.paint = carve<paint_coverage>(area, sizes.paint);
    result.text = carve<char>(area, sizes.text);
    return result;
}

struct boundary_point {
    ground_vertex vertex;
    std::uint32_t* index;
    std::uint32_t own;
};

class emitter {
  public:
    emitter(const fp::FpScope& scope, const validated_ground& ground, submission_anchor anchor, const arrays& out,
            std::pmr::memory_resource& memory)
        : scope_(scope), ground_(ground), builder_(scope, ground, anchor), out_(out), slots_(ground.patch().rectangle),
          index_(slots_.size(), unused, &memory) {}

    std::optional<refusal> cell(const cell_at& at, edge_segments segments) noexcept;

    [[nodiscard]] std::uint32_t faces() const noexcept { return face_count_; }
    [[nodiscard]] std::size_t vertices() const noexcept { return vertex_count_; }

  private:
    struct face_place {
        const cell_at& at;
        std::uint8_t parent;
        bool overlay;
    };

    [[nodiscard]] refusal unrepresentable() const noexcept {
        const auto& key = ground_.patch().key;
        return refusal(geometry_not_representable).patch(key).surface_id(ground_.surface().id).operation("Compile");
    }

    [[nodiscard]] std::uint32_t* index_at(const cell_at& at, lattice_point point) noexcept {
        const auto slot = slots_.slot(at, point);
        return slot < index_.size() ? &index_[slot] : nullptr;
    }

    bool point(const cell_at& at, lattice_point which, boundary_point& out) noexcept;
    bool corner(const cell_at& at, lattice_point which, ground_vertex& out) noexcept;
    bool parent(const cell_at& at, const lattice_triangle& triangle, edge_segments segments,
                std::size_t& count) noexcept;
    std::optional<refusal> vertex(boundary_point& from, std::uint32_t& index) noexcept;
    std::optional<refusal> face(const face_place& place, std::uint16_t child,
                                const std::array<boundary_point*, 3>& points) noexcept;

    const fp::FpScope& scope_;
    const validated_ground& ground_;
    vertex_builder builder_;
    arrays out_;
    patch_point_slots slots_;
    std::pmr::vector<std::uint32_t> index_;
    std::array<boundary_point, max_parent_children> boundary_;
    std::array<std::optional<ground_vertex>, 4> corners_{};
    boundary_point centre_{};
    std::uint32_t face_count_ = 0;
    std::uint32_t vertex_count_ = 0;
};

bool emitter::corner(const cell_at& at, lattice_point which, ground_vertex& out) noexcept {
    const auto local = local_twice(which);
    auto& cached = corners_[static_cast<std::size_t>(std::int64_t{local.z} + local.x / 2)];
    if (!cached) {
        const auto* index = index_at(at, which);
        if (index == nullptr)
            return false;
        const auto seen = *index;
        if (seen != unused) {
            cached = ground_vertex{out_.addresses[seen], out_.exact[seen], out_.offsets[seen]};
        } else {
            ground_vertex built{};
            if (!builder_.corner({at.x + local.x / 2, at.z + local.z / 2}, built))
                return false;
            cached = built;
        }
    }
    out = *cached;
    return true;
}

bool emitter::point(const cell_at& at, lattice_point which, boundary_point& out) noexcept {
    out.index = index_at(at, which);
    if (out.index == nullptr)
        return false;
    const auto [first, second] = ends(which);
    if (first == second)
        return corner(at, which, out.vertex);
    ground_vertex a{}, b{};
    return corner(at, first, a) && corner(at, second, b) && builder_.midpoint({at.x, at.z}, which, a, b, out.vertex);
}

bool emitter::parent(const cell_at& at, const lattice_triangle& triangle, edge_segments segments,
                     std::size_t& count) noexcept {
    boundary_point a{}, b{}, c{};
    if (!point(at, triangle.a, a) || !point(at, triangle.b, b) || !point(at, triangle.c, c))
        return false;
    count = 0;
    struct side_of {
        lattice_point from, to;
        const boundary_point& start;
        const boundary_point& end;
    };
    for (const auto& [from, to, start, end] :
         {side_of{triangle.a, triangle.b, a, b}, side_of{triangle.b, triangle.c, b, c},
          side_of{triangle.c, triangle.a, c, a}}) {
        boundary_[count++] = start;
        const auto run = edge_of(from, to);
        if (!run)
            continue;
        const std::int32_t k = segments[static_cast<std::size_t>(run->edge)];
        const bool ascending = run->start < run->end;
        for (std::int32_t j = 1; j < k; ++j) {
            const auto step = ascending ? j : k - j;
            if (!between(step, k, *run))
                continue;
            auto& inserted = boundary_[count++];
            if (!builder_.insert({{at.x, at.z}, *run, step, k}, start.vertex, end.vertex, inserted.vertex))
                return false;
            inserted.own = unused;
            inserted.index = &inserted.own;
        }
    }
    return true;
}

std::optional<refusal> emitter::vertex(boundary_point& from, std::uint32_t& index) noexcept {
    if (*from.index != unused) {
        index = *from.index;
        return check_shared_vertex(out_.exact[index], from.vertex, ground_.patch().key);
    }
    if (vertex_count_ >= out_.addresses.size())
        std::abort();
    index = vertex_count_++;
    *from.index = index;
    out_.addresses[index] = from.vertex.address;
    out_.exact[index] = from.vertex.exact;
    out_.offsets[index] = from.vertex.offset;
    return std::nullopt;
}

std::optional<refusal> emitter::face(const face_place& place, std::uint16_t child,
                                     const std::array<boundary_point*, 3>& points) noexcept {
    std::array<std::uint32_t, 3> at{};
    for (std::size_t i = 0; i < points.size(); ++i) {
        if (auto error = vertex(*points[i], at[i]))
            return error;
    }
    if (ground_.role() == surface_role::ceiling)
        std::swap(at[1], at[2]);
    const auto from = out_.offsets[at[0]];
    const auto towards = [&](std::uint32_t index) {
        const auto to = out_.offsets[index];
        return float3{to.x - from.x, to.y - from.y, to.z - from.z};
    };
    const auto normal = tiles::normalize(scope_, tiles::cross(scope_, towards(at[1]), towards(at[2])));
    if (!std::isfinite(normal.x) || !std::isfinite(normal.y) || !std::isfinite(normal.z))
        return unrepresentable().slot_cell(place.at.slot);
    if (face_count_ >= out_.faces.size())
        std::abort();
    const auto& cell = ground_.patch().cells[place.at.index];
    out_.faces[face_count_] = {at[0], at[1],       at[2], normal, static_cast<std::uint16_t>(place.at.slot),
                               child, place.parent};
    out_.paint[face_count_] = {cell.underlay, cell.overlay, place.overlay && cell.overlay != 0,
                               (cell.flags & cell_feather_overlay) != 0};
    ++face_count_;
    return std::nullopt;
}

std::optional<refusal> emitter::cell(const cell_at& at, edge_segments segments) noexcept {
    corners_ = {};
    cell_triangles parents{};
    const auto parent_count = describe(ground_.patch(), at, parents);
    const bool turned = ground_.surface().frame.lattice.rows == row_direction::positive_z;
    for (std::size_t p = 0; p < parent_count; ++p) {
        auto triangle = parents[p];
        // The floor winding is set before the boundary is walked.
        if (turned)
            triangle = {triangle.a, triangle.c, triangle.b, triangle.overlay};
        std::size_t count = 0;
        if (!parent(at, triangle, segments, count))
            return unrepresentable();
        const face_place place{at, static_cast<std::uint8_t>(p), triangle.overlay};
        if (count == 3) {
            if (auto error = face(place, 0, {&boundary_[0], &boundary_[1], &boundary_[2]}))
                return error;
            continue;
        }
        std::array<boundary_point, 3> ends_of_parent{};
        if (!point(at, triangle.a, ends_of_parent[0]) || !point(at, triangle.b, ends_of_parent[1]) ||
            !point(at, triangle.c, ends_of_parent[2]) ||
            !builder_.centre({at.x, at.z}, triangle,
                             {&ends_of_parent[0].vertex, &ends_of_parent[1].vertex, &ends_of_parent[2].vertex},
                             centre_.vertex))
            return unrepresentable();
        centre_.own = unused;
        centre_.index = &centre_.own;
        for (std::size_t child = 0; child < count; ++child) {
            if (auto error = face(place, static_cast<std::uint16_t>(child),
                                  {&centre_, &boundary_[child], &boundary_[(child + 1) % count]}))
                return error;
        }
    }
    return std::nullopt;
}

} // namespace

class ground_shape_builder {
  public:
    static ground_shape_result compile(const fp::FpScope& scope, const validated_ground& ground,
                                       const ground_compile& request, std::pmr::memory_resource& memory,
                                       void* paint_owner = nullptr, ground_paint_reserve reserve = nullptr);
};

ground_shape_result ground_shape_builder::compile(const fp::FpScope& scope, const validated_ground& ground,
                                                  const ground_compile& request, std::pmr::memory_resource& memory,
                                                  void* paint_owner, ground_paint_reserve reserve) {
    const auto& patch = ground.patch();
    const auto& id = ground.surface().id;
    const segment_table segments(patch);
    tally counted;
    count(ground, request.cells, request.logical, segments, counted);
    if (counted.faces > static_cast<std::int64_t>(request.max_faces))
        return refusal(work_capacity_exceeded)
            .patch(patch.key)
            .surface_id(id)
            .budget("MaxFacesPerPatch")
            .actual_count(counted.faces)
            .limit(request.max_faces);
    if (ground.role() == surface_role::paint_override)
        return refusal(surface_paint_physical_compile_unsupported).patch(patch.key).surface_id(id);
    const auto anchored = submission_anchor_of(ground);
    if (const auto* error = std::get_if<refusal>(&anchored))
        return *error;
    const auto* anchor = std::get_if<submission_anchor>(&anchored);
    if (anchor == nullptr)
        return refusal(geometry_not_representable).patch(patch.key).surface_id(id).operation("Compile");

    const auto vertices = counted.vertices();
    const auto faces = static_cast<std::size_t>(counted.faces);
    layout sizes{.exact = vertices,
                 .addresses = vertices,
                 .faces = faces,
                 .offsets = vertices,
                 .fallback = counted.fallbacks,
                 .first_face = request.table ? patch.cells.size() + 1 : 0,
                 .paint = faces,
                 .text = request.table ? patch.key.surface_id.size() : 0};
    bool table = request.table;
    if (reserve != nullptr) {
        auto borrowed = sizes;
        borrowed.first_face = 0;
        borrowed.text = 0;
        if (reserve(paint_owner, faces != 0, charged_shape_bytes(borrowed))) {
            sizes = borrowed;
            table = false;
        }
    }
    const auto bytes = sizes.bytes();
    if (request.storage != nullptr) {
        static_assert(sizeof(boundary_point) <= membership_byte_sizes::ground_boundary_point);
        constexpr auto scratch = (corner_slots + 2 * edge_slots) * membership_byte_sizes::face_offset +
                                 max_parent_children * membership_byte_sizes::ground_boundary_point;
        request.storage->retained = charged_shape_bytes(sizes);
        request.storage->requested = request.storage->retained + scratch;
        if (request.storage->requested > request.storage->limit ||
            (request.storage->admit != nullptr &&
             !request.storage->admit(request.storage->owner, request.storage->requested)))
            return refusal(work_capacity_exceeded).patch(patch.key).surface_id(id).budget("MaxCompileBytes");
    }
    ground_shape shape;
    shape.memory_ = &memory;
    shape.size_ = bytes;
    shape.block_ = memory.allocate(shape.size_, alignof(exact_point));
    const auto out = carve_all(shape.block_, sizes);
    if (table)
        std::ranges::copy(patch.key.surface_id, out.text.begin());

    emitter emit(scope, ground, *anchor, out, memory);
    std::size_t fallbacks = 0;
    for (std::int32_t z = 0; z < patch.rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < patch.rectangle.width; ++x) {
            const auto at = cell_of(patch, x, z);
            if (table)
                out.first_face[at.index] = emit.faces();
            if (!request.cells.contains(at.slot) || !present(patch, at.index))
                continue;
            if (!request.logical && ground.fallback(patch.cells[at.index])) {
                out.fallback[fallbacks++] = fallback_of(patch, at);
                continue;
            }
            if (auto error = emit.cell(at, segments.at(at.index)))
                return *error;
        }
    }
    if (table)
        out.first_face[patch.cells.size()] = emit.faces();
    // The count and the emission follow one rule, so a difference is a fault of this file.
    if (emit.faces() != faces || emit.vertices() != vertices)
        std::abort();

    const auto name = table ? std::string_view{out.text.data(), out.text.size()} : patch.key.surface_id;
    shape.view_ = {.key = {name, patch.key.slot_x, patch.key.slot_z},
                   .role = ground.role(),
                   .rectangle = patch.rectangle,
                   .frame = ground.surface().frame,
                   .anchor = *anchor,
                   .addresses = out.addresses,
                   .exact = out.exact,
                   .offsets = out.offsets,
                   .faces = out.faces,
                   .paint = out.paint,
                   .fallback = out.fallback,
                   .first_face = out.first_face};
    return shape;
}

ground_shape::ground_shape(ground_shape&& other) noexcept
    : memory_(other.memory_), block_(std::exchange(other.block_, nullptr)), size_(other.size_), view_(other.view_) {}

ground_shape& ground_shape::operator=(ground_shape&& other) noexcept {
    if (this != &other) {
        release();
        memory_ = other.memory_;
        block_ = std::exchange(other.block_, nullptr);
        size_ = other.size_;
        view_ = other.view_;
    }
    return *this;
}

ground_shape::~ground_shape() { release(); }

void ground_shape::release() noexcept {
    if (block_ != nullptr)
        memory_->deallocate(block_, size_, alignof(exact_point));
    block_ = nullptr;
}

ground_shape_result compile_ground(const validated_ground& ground, const ground_compile& request,
                                   std::pmr::memory_resource& memory) noexcept {
    try {
        const fp::FpScope scope;
        return ground_shape_builder::compile(scope, ground, request, memory);
    } catch (...) {
        // Only an allocation can throw here, the length check of a vector included.
        return refusal(out_of_memory);
    }
}

ground_shape_result compile_ground_paint_source(const validated_ground& ground, void* owner,
                                                ground_paint_reserve reserve) noexcept try {
    const fp::FpScope scope;
    return ground_shape_builder::compile(scope, ground, {}, *std::pmr::get_default_resource(), owner, reserve);
} catch (...) {
    return refusal(out_of_memory);
}

std::int64_t count_faces(const validated_ground& ground, const cell_mask& cells, bool logical) noexcept {
    const auto& patch = ground.patch();
    const segment_table segments(patch);
    std::int64_t faces = 0;
    for (std::int32_t z = 0; z < patch.rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < patch.rectangle.width; ++x) {
            const auto at = cell_of(patch, x, z);
            if (!cells.contains(at.slot) || !present(patch, at.index) ||
                (!logical && ground.fallback(patch.cells[at.index])))
                continue;
            faces += cell_faces(patch, at, segments.at(at.index));
        }
    }
    return faces;
}

std::int64_t count_cell_faces(const validated_ground& ground, std::int32_t cell) noexcept {
    const auto& patch = ground.patch();
    const auto& [min_x, min_z, width, depth] = patch.rectangle;
    const auto x = cell % 64 - min_x, z = cell / 64 - min_z;
    if (cell < 0 || cell >= 4096 || x < 0 || x >= width || z < 0 || z >= depth)
        return 0;
    const auto at = cell_of(patch, x, z);
    if (!present(patch, at.index) || ground.fallback(patch.cells[at.index]))
        return 0;
    return cell_faces(patch, at, cell_segments(patch, at));
}

std::variant<std::int64_t, refusal>
count_acquired_cell_faces(const ground_surface& surface, const surface_patch_view& patch, std::int32_t slot) noexcept {
    const auto& [min_x, min_z, width, depth] = patch.rectangle;
    const auto x = slot % 64 - min_x, z = slot / 64 - min_z;
    if (slot < 0 || slot >= 4096 || x < 0 || x >= width || z < 0 || z >= depth)
        return std::int64_t{0};
    const auto at = cell_of(patch, x, z);
    const auto& cell = patch.cells[at.index];
    const bool legacy = surface.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world);
    if (!present(patch, at.index) || (legacy && (cell.underlay == 0 || (cell.flags & cell_no_draw) != 0)))
        return std::int64_t{0};
    const auto split = split_sw_ne(heights_of(patch, x, z), {cell.cut, cell.rotation, cell.topology});
    if (const auto* error = std::get_if<refusal>(&split))
        return *error;
    return cell_faces(patch, at, cell_segments(patch, at));
}

std::int64_t inventory::count_inventory_faces(const surface_patch& patch, bool legacy) noexcept {
    const auto& data = patch.data();
    const segment_table segments(data);
    std::int64_t faces = 0;
    for (std::int32_t z = 0; z < data.rectangle.depth; ++z)
        for (std::int32_t x = 0; x < data.rectangle.width; ++x) {
            const auto at = cell_of(data, x, z);
            const auto& cell = data.cells[at.index];
            if (present(data, at.index) && !(legacy && (cell.underlay == 0 || (cell.flags & cell_no_draw) != 0)))
                faces += cell_faces(data, at, segments.at(at.index));
        }
    return faces;
}

std::variant<validated_ground, refusal> validated_ground::for_membership(const ground_surface& surface,
                                                                         const surface_patch& patch,
                                                                         std::int64_t& faces) noexcept {
    faces = 0;
    const auto& data = patch.data();
    if (const auto error = check_surface(surface, data.key))
        return *error;
    const segment_table segments(data);
    const validated_ground ground{surface, data};
    for (std::int32_t z = 0; z < data.rectangle.depth; ++z)
        for (std::int32_t x = 0; x < data.rectangle.width; ++x) {
            const auto at = cell_of(data, x, z);
            if (const auto error = check_cell(surface, data, at.index))
                return *error;
            if (!present(data, at.index) || ground.fallback(data.cells[at.index]))
                continue;
            faces += cell_faces(data, at, segments.at(at.index));
            if (faces > max_faces_per_patch)
                return refusal(work_capacity_exceeded);
        }
    return ground;
}

std::size_t list_fallback_cells(const validated_ground& ground, const cell_mask& cells,
                                std::span<fallback_cell> into) noexcept {
    const auto& patch = ground.patch();
    std::size_t listed = 0;
    for (std::int32_t z = 0; z < patch.rectangle.depth; ++z) {
        for (std::int32_t x = 0; x < patch.rectangle.width; ++x) {
            const auto at = cell_of(patch, x, z);
            if (!cells.contains(at.slot) || !present(patch, at.index) || !ground.fallback(patch.cells[at.index]))
                continue;
            if (listed < into.size())
                into[listed] = fallback_of(patch, at);
            ++listed;
        }
    }
    return listed;
}

} // namespace khaoz::worlddata::map
