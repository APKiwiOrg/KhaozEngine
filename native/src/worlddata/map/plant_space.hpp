#pragma once

#include "membership_cold_query.hpp"
#include "plant_chunk_view.hpp"

#include <memory>
#include <optional>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

/// The workspace of one worker, reused from point to point and from chunk to chunk.
struct plant_worker {
    membership_cold_scratch scratch;
    membership_cold_result result;
};

/// Where a point of a space binding stands. Without a patch it is outside the domain.
struct plant_space_choice {
    plant_status status = plant_status::complete;
    std::optional<patch_key_view> patch;
    std::uint16_t slot_cell = 0;
    std::optional<std::string_view> owner;
    std::optional<std::string_view> space;
};

struct plant_occupied_space {
    plant_status status = plant_status::complete;
    std::optional<std::string_view> space;
};

/// MapFoliageCandidateSupport: the support and occupied space of the points of one chunk over one bound context.
class plant_space {
  public:
    /// The rectangle is the chunk with its read reach, `faces` what the grids left of the face allowance.
    [[nodiscard]] static std::variant<plant_space, plant_status>
    prepare(const plant_chunk_view& chunk, exact_xz minimum, exact_xz maximum, std::size_t faces);

    /// The choice of a space binding.
    [[nodiscard]] plant_space_choice bound(const fp::FpScope& scope, exact_xz point, plant_worker& worker) const;
    /// The space a point of a surface binding occupies on its surface.
    [[nodiscard]] plant_occupied_space occupied(const fp::FpScope& scope, exact_xz point, float height,
                                                plant_worker& worker) const;
    /// Whether the space is one a room belongs to.
    [[nodiscard]] bool indoor(std::string_view space) const;

  private:
    struct state;
    explicit plant_space(std::shared_ptr<const state> prepared) noexcept : state_(std::move(prepared)) {}
    std::shared_ptr<const state> state_;
};

} // namespace khaoz::worlddata::map
