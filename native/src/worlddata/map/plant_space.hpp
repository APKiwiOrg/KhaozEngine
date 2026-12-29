#pragma once

#include "membership_cold_query.hpp"
#include "plant_cell_cache.hpp"

#include <cstddef>
#include <memory>
#include <optional>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct plant_bounds {
    membership_bound_context context;
    std::size_t resolved_bands;
};

[[nodiscard]] std::variant<plant_bounds, plant_failure> prepare_plant_bounds(const fp::FpScope& scope,
                                                                             const membership_cold_view& input,
                                                                             plant_exact_rect bounds, std::size_t faces,
                                                                             std::size_t* compiled_faces = nullptr);

struct plant_material_work;

/// The workspace of one worker, reused from point to point and from chunk to chunk.
struct plant_worker {
    membership_cold_scratch scratch;
    membership_cold_result result;
    std::vector<std::size_t> door_hits;
    plant_cell_metrics* cell_metrics = nullptr;
    plant_material_work* material_work = nullptr;
};

/// Where a point of a space binding stands. Without a patch it is outside the domain.
struct plant_space_choice {
    plant_status status = plant_status::complete;
    std::optional<patch_key_view> patch;
    std::uint16_t slot_cell = 0;
    std::optional<std::string_view> owner;
    std::optional<std::string_view> space;
};

/// The surface a clearing mask aims at, empty where its binding has no support.
struct plant_target {
    plant_status status = plant_status::complete;
    std::optional<std::string_view> surface;
};

struct plant_occupied_space {
    plant_status status = plant_status::complete;
    std::optional<std::string_view> space;
};

/// MapFoliageCandidateSupport: the support and occupied space of the points of one chunk over one bound context.
class plant_space {
  public:
    /// The rectangle is the chunk with its read reach, `faces` what the grids left of the face allowance.
    [[nodiscard]] static std::variant<plant_space, plant_failure> prepare(const fp::FpScope& scope,
                                                                          const plant_chunk_view& chunk,
                                                                          exact_xz minimum, exact_xz maximum,
                                                                          std::size_t faces);

    [[nodiscard]] std::optional<plant_cell_proof> cell_proof(const fp::FpScope& scope, const effective_surface& surface,
                                                             const foliage::binding& binding,
                                                             plant_exact_rect window) const;

    /// The choice of a space binding.
    [[nodiscard]] plant_space_choice bound(const fp::FpScope& scope, exact_xz point, plant_worker& worker,
                                           plant_cell_probe probe) const;
    /// The space a point of a surface binding occupies on its surface.
    [[nodiscard]] plant_occupied_space occupied(const fp::FpScope& scope, exact_xz point, float height,
                                                plant_worker& worker, plant_cell_probe probe) const;
    /// MapFoliageSupportIdentity.ForClearance over the selection of a mask's binding.
    [[nodiscard]] plant_target target(const fp::FpScope& scope, const foliage::binding& of, exact_xz point) const;
    /// Whether the space is one a room belongs to.
    /// Or the status of a room that has no owner, met before one that matches.
    [[nodiscard]] std::variant<bool, plant_status> indoor(std::string_view space) const;
    /// The bands whose source cells the preparation worked out, by which a test tells a shared band from two.
    [[nodiscard]] std::size_t face_count() const noexcept;
    [[nodiscard]] std::size_t resolved_bands() const noexcept;

  private:
    struct state;
    explicit plant_space(std::shared_ptr<const state> prepared) noexcept : state_(std::move(prepared)) {}
    std::shared_ptr<const state> state_;
};

} // namespace khaoz::worlddata::map
