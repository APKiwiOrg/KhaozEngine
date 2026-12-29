#pragma once

#include "arrival_groups.hpp"
#include "ground_vertices.hpp"
#include "membership_cells.hpp"
#include "space_lower_cell.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <optional>
#include <span>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_cold_failure final : std::exception, refused_status<membership_status> {
    using refused_status::refused_status;
};

inline membership_cold_failure membership_allocation_failure() noexcept {
    return {membership_status::capacity_exceeded, space_refusal{refusal_reason::out_of_memory}};
}

struct membership_bound_request {
    membership_cell_demand cell;
    std::optional<record_ref> opening;
};

struct membership_context_bound {
    std::optional<membership_bound_request> request;
    std::optional<space_legacy_tag> legacy;
};

struct membership_compilation_cost {
    std::size_t faces;
    std::size_t bytes;
};

struct membership_context_preparation {
    void* workspace = nullptr;
    void (*compile)(void*, membership_compilation_cost) = nullptr;
    explicit operator bool() const noexcept { return compile != nullptr; }
};

struct membership_context_progress {
    void* state = nullptr;
    void (*patch)(void*, const validated_ground&, const cell_mask&) = nullptr;
    void (*opening)(void*, std::size_t) = nullptr;
};

struct membership_context_limits {
    std::size_t patches;
    std::size_t faces;
    std::size_t* compiled_faces = nullptr;
    bool admit_only = false;
    membership_context_preparation preparation{};
    membership_context_progress progress{};
};

/// The patches one plan has validated, with their number carried along.
class membership_patch_validation {
  public:
    /// Forgets every patch and makes room for the reads of one view.
    void reset(std::size_t reads) {
        rows_.clear();
        held_.clear();
        visits_ = 0;
        grow(reads);
    }
    void grow(std::size_t reads) { rows_.resize(reads); }

    [[nodiscard]] const validated_ground* find(std::size_t read) const noexcept {
        if (read >= rows_.size())
            return nullptr;
        const auto& row = rows_[read];
        return row ? &*row : nullptr;
    }
    /// Looks at one read for a plan and counts the look, by which a test tells the carried number from a recount.
    [[nodiscard]] const validated_ground* visit(std::size_t read) noexcept {
        ++visits_;
        return find(read);
    }
    void keep(std::size_t read, const validated_ground& ground) {
        held_.push_back(read);
        rows_[read] = ground;
    }
    [[nodiscard]] std::size_t count() const noexcept { return held_.size(); }
    [[nodiscard]] std::size_t visits() const noexcept { return visits_; }

  private:
    std::vector<std::optional<validated_ground>> rows_;
    std::vector<std::size_t> held_;
    std::size_t visits_ = 0;
};

enum class membership_opening_mode : std::uint8_t { point_kernel, exact_triangles };

class membership_bound_context {
  public:
    [[nodiscard]] static std::variant<membership_bound_context, membership_cold_failure>
    prepare(const map_effective_view& view, std::span<const membership_bound_request> requests,
            membership_context_limits limits, membership_patch_validation validated = {},
            membership_opening_mode openings = membership_opening_mode::point_kernel);
    static void prepare(const map_effective_view&&, std::span<const membership_bound_request>,
                        membership_context_limits, membership_patch_validation = {},
                        membership_opening_mode = membership_opening_mode::point_kernel) = delete;

    [[nodiscard]] std::size_t face_count() const noexcept { return face_count_; }
    [[nodiscard]] const map_effective_view& view() const noexcept { return *view_; }
    [[nodiscard]] const effective_surface* surface(std::string_view id) const noexcept;
    [[nodiscard]] const membership_patch_validation& validation() const noexcept { return validated_; }
    [[nodiscard]] const validated_ground* validated(std::size_t read) const noexcept;
    [[nodiscard]] const ground_shape_view* physical_patch(std::size_t read) const noexcept;
    [[nodiscard]] const ground_shape_view* local(membership_cell_demand cell) const noexcept;
    [[nodiscard]] const ground_shape_view* physical(membership_cell_demand cell) const noexcept;
    [[nodiscard]] const membership_prepared_triangles* opening(record_ref ref,
                                                               membership_cell_demand cell) const noexcept;

    [[nodiscard]] std::span<const surface_triangle> opening_faces(record_ref ref,
                                                                  membership_cell_demand cell) const noexcept;

  private:
    struct patch {
        cell_mask mask;
        std::optional<ground_shape> shape;
        std::optional<posed_patch> world;
    };

    struct opening_plane {
        record_ref ref;
        membership_cell_demand cell;
        membership_prepared_triangles triangles;
    };

    struct exact_opening_plane {
        record_ref ref;
        membership_cell_demand cell;
        std::array<surface_triangle, max_cell_triangles> triangles;
        std::size_t count;
    };

    const map_effective_view* view_ = nullptr;
    std::size_t face_count_ = 0;
    std::vector<std::size_t> surfaces_by_id_;
    membership_patch_validation validated_;
    std::vector<patch> patches_;
    std::vector<opening_plane> openings_;
    std::vector<exact_opening_plane> exact_openings_;
};

[[nodiscard]] std::variant<std::size_t, membership_cold_failure>
validate_membership_patch(const map_effective_view& view, patch_key_view key, membership_patch_validation& validated,
                          std::size_t limit, std::string_view operation);

/// The cell of a slot that an opening may name, which is absent from its patch.
[[nodiscard]] std::variant<patch_cell, membership_cold_failure> find_opening_cell(const surface_patch_view& patch,
                                                                                  std::int32_t slot) noexcept;

struct opening_surface_faces {
    std::array<surface_triangle, max_cell_triangles> triangles;
    std::size_t count = 0;
};

[[nodiscard]] std::variant<std::size_t, membership_cold_failure>
count_opening_surface_faces(const surface_patch_view& patch, std::int32_t slot) noexcept;

[[nodiscard]] std::variant<opening_surface_faces, membership_cold_failure>
opening_surface_geometry(const fp::FpScope& fp, const validated_ground& input, std::int32_t slot,
                         const resource_pose* pose);

/// The distinct demands of one point, kept by the caller so that counting them again takes no memory.
struct membership_face_tally {
    arrival_groups cells;
    arrival_groups openings;
};

/// Counts the faces one point's own context would hold, checking only the requested cells of unheld patches.
[[nodiscard]] std::optional<membership_cold_failure>
count_membership_point_faces(const membership_bound_context& context, std::span<const membership_bound_request> demands,
                             std::size_t max_faces, membership_face_tally& tally);

[[nodiscard]] membership_cold_failure unprepared_membership(const map_effective_view& view, membership_cell_demand cell,
                                                            std::string_view operation,
                                                            std::optional<record_ref> opening = {}) noexcept;
/// The same mistake for a read of a whole patch, which has no slot to name.
[[nodiscard]] membership_cold_failure unprepared_patch(const map_effective_view& view, std::size_t read,
                                                       std::string_view operation) noexcept;

} // namespace khaoz::worlddata::map
