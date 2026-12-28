#pragma once

#include "ground_surface.hpp"

#include "khaoz/worlddata/tiles_read.hpp"

#include <memory_resource>

namespace khaoz::worlddata::map {

using float3 = tiles::vec3;

inline constexpr std::uint32_t max_faces_per_patch = 65'536;

/// Bit x of row z is slot cell z * 64 + x.
struct cell_mask {
    std::array<std::uint64_t, 64> rows{};

    [[nodiscard]] static constexpr cell_mask all() noexcept {
        cell_mask result;
        result.rows.fill(~std::uint64_t{0});
        return result;
    }
    /// False, with nothing added, for a cell outside 0 to 4095. The managed mask throws there.
    [[nodiscard]] constexpr bool add(std::int32_t cell) noexcept {
        if (!inside(cell))
            return false;
        row(cell) |= bit(cell);
        return true;
    }
    [[nodiscard]] constexpr bool contains(std::int32_t cell) const noexcept {
        return inside(cell) && (rows[static_cast<std::size_t>(cell) / 64] & bit(cell)) != 0;
    }

  private:
    static constexpr bool inside(std::int32_t cell) noexcept { return cell >= 0 && cell < 4096; }
    static constexpr std::uint64_t bit(std::int32_t cell) noexcept {
        return std::uint64_t{1} << (static_cast<unsigned>(cell) % 64U);
    }
    constexpr std::uint64_t& row(std::int32_t cell) noexcept { return rows[static_cast<std::size_t>(cell) / 64]; }
};

struct ground_face {
    std::uint32_t a;
    std::uint32_t b;
    std::uint32_t c;
    float3 normal;
    std::uint16_t slot_cell;
    std::uint16_t child;
    std::uint8_t parent;
};

struct paint_coverage {
    std::uint16_t underlay;
    std::uint16_t overlay;
    bool overlay_covers;
    bool feather;
};

struct fallback_cell {
    std::int32_t slot_cell;
    cell_corners heights;
};

struct submission_anchor {
    std::int64_t x;
    std::int64_t y;
    std::int64_t z;
};

/// MapCompiledPatch. Faces stand in face key order and paint runs beside them.
struct ground_shape_view {
    patch_key_view key;
    surface_role role;
    patch_rectangle rectangle;
    ground_frame frame;
    submission_anchor anchor;
    std::span<const lattice_address> addresses;
    std::span<const exact_point> exact;
    std::span<const float3> offsets;
    std::span<const ground_face> faces;
    std::span<const paint_coverage> paint;
    std::span<const fallback_cell> fallback;
    /// For each cell of the rectangle, row by row, its first face. One more entry holds the number of faces.
    std::span<const std::uint32_t> first_face;
};

/// One block of memory that nothing changes after the compile.
class ground_shape {
  public:
    ground_shape(ground_shape&& other) noexcept;
    ground_shape& operator=(ground_shape&& other) noexcept;
    ~ground_shape();
    [[nodiscard]] const ground_shape_view& data() const noexcept { return view_; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept { return size_; }

  private:
    friend class ground_shape_builder;
    ground_shape() = default;
    void release() noexcept;

    std::pmr::memory_resource* memory_ = nullptr;
    void* block_ = nullptr;
    std::size_t size_ = 0;
    ground_shape_view view_{};
};

struct ground_compile_storage {
    std::size_t limit;
    std::size_t requested = 0;
    std::size_t retained = 0;
};

struct ground_compile {
    cell_mask cells = cell_mask::all();
    std::uint32_t max_faces = max_faces_per_patch;
    /// Also gives faces to the cells that physical ground leaves to the old tile recipe.
    bool logical = false;
    ground_compile_storage* storage = nullptr;
};

using ground_shape_result = std::variant<ground_shape, refusal>;

/// MapSurfaceCompiler.Compile. The resource outlives the shape and also serves about 70 KB of scratch.
[[nodiscard]] ground_shape_result
compile_ground(const validated_ground& ground, const ground_compile& request = {},
               std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;
/// MapSurfaceCompiler.CountFaces over a mask.
[[nodiscard]] std::int64_t count_faces(const validated_ground& ground, const cell_mask& cells,
                                       bool logical = false) noexcept;
/// The physical faces of one slot cell, zero outside the patch.
[[nodiscard]] std::int64_t count_cell_faces(const validated_ground& ground, std::int32_t cell) noexcept;
/// Counts and checks only the requested cell of an acquired patch.
[[nodiscard]] std::variant<std::int64_t, refusal>
count_acquired_cell_faces(const ground_surface& surface, const surface_patch_view& patch, std::int32_t slot) noexcept;
/// The physical faces of the first `cells` cells of a patch that may be refused further on. Those must be valid.
[[nodiscard]] std::int64_t count_leading_faces(const ground_surface& surface, const surface_patch& patch,
                                               std::size_t cells) noexcept;
/// The fallback cells a physical compile of the mask lists. Writes what fits and returns their number.
std::size_t list_fallback_cells(const validated_ground& ground, const cell_mask& cells,
                                std::span<fallback_cell> into) noexcept;

} // namespace khaoz::worlddata::map
