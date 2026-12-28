#pragma once

#include "membership_cells.hpp"
#include "space_lower_cell.hpp"

#include <cstddef>
#include <exception>
#include <optional>
#include <span>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_cold_failure final : std::exception {
    membership_cold_failure(membership_status status_value, std::optional<space_refusal> refusal_reason_value) noexcept
        : status(status_value), reason(std::move(refusal_reason_value)) {
        if (allocation_failed(reason))
            status = membership_status::capacity_exceeded;
    }
    // A refusal that finds no memory for its copy says so, it never throws.
    membership_cold_failure(const membership_cold_failure& other) noexcept
        : membership_cold_failure(other.status, other.reason) {}
    membership_cold_failure(membership_cold_failure&&) noexcept = default;
    membership_cold_failure& operator=(const membership_cold_failure& other) noexcept {
        if (this != &other)
            *this = membership_cold_failure(other);
        return *this;
    }
    membership_cold_failure& operator=(membership_cold_failure&&) noexcept = default;
    ~membership_cold_failure() override = default;

    membership_status status;
    std::optional<space_refusal> reason;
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

struct membership_context_limits {
    std::size_t patches;
    std::size_t faces;
};

using membership_patch_validation = std::vector<std::optional<validated_ground>>;

class membership_bound_context {
  public:
    [[nodiscard]] static std::variant<membership_bound_context, membership_cold_failure>
    prepare(const map_effective_view& view, std::span<const membership_bound_request> requests,
            membership_context_limits limits, membership_patch_validation validated = {});
    static void prepare(const map_effective_view&&, std::span<const membership_bound_request>,
                        membership_context_limits, membership_patch_validation = {}) = delete;

    [[nodiscard]] const map_effective_view& view() const noexcept { return *view_; }
    [[nodiscard]] const validated_ground* validated(std::size_t read) const noexcept;
    [[nodiscard]] const ground_shape_view* physical_patch(std::size_t read) const noexcept;
    [[nodiscard]] const ground_shape_view* local(membership_cell_demand cell) const noexcept;
    [[nodiscard]] const ground_shape_view* physical(membership_cell_demand cell) const noexcept;
    [[nodiscard]] const membership_prepared_triangles* opening(record_ref ref,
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

    const map_effective_view* view_ = nullptr;
    membership_patch_validation validated_;
    std::vector<patch> patches_;
    std::vector<opening_plane> openings_;
};

[[nodiscard]] std::variant<std::size_t, membership_cold_failure>
validate_membership_patch(const map_effective_view& view, patch_key_view key, membership_patch_validation& validated,
                          std::size_t limit, std::string_view operation);

/// The distinct demands of one point, kept by the caller so that counting them again takes no memory.
struct membership_face_tally {
    std::vector<membership_cell_demand> cells;
    std::vector<membership_bound_request> openings;
};

/// Counts the faces one point's own context would hold, checking only the requested cells of unheld patches.
[[nodiscard]] std::optional<membership_cold_failure>
count_membership_point_faces(const membership_bound_context& context, std::span<const membership_bound_request> demands,
                             std::size_t max_faces, membership_face_tally& tally);

[[nodiscard]] membership_cold_failure unprepared_membership(const map_effective_view& view, membership_cell_demand cell,
                                                            std::string_view operation,
                                                            std::optional<record_ref> opening = {}) noexcept;

} // namespace khaoz::worlddata::map
