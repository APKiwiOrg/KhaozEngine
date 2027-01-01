#pragma once

#include "ground_surface.hpp"
#include "surface_patch.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

/// The patches of a map, or of the part that is read, in the order of their keys, with every record and surface to be
/// looked up.
class resident_records {
  public:
    struct row {
        const topology_record* record;
        /// The place of its patch.
        std::uint32_t patch;
    };

    /// The surfaces are in the ordinal order of their names.
    resident_records(std::span<const surface_patch> patches, std::vector<ground_surface> surfaces);
    resident_records(std::vector<const surface_patch*> patches, std::vector<ground_surface> surfaces);

    [[nodiscard]] std::span<const surface_patch* const> patches() const noexcept { return patches_; }
    /// The records patch by patch, each patch in its own order.
    [[nodiscard]] std::span<const row> rows() const noexcept { return rows_; }
    [[nodiscard]] std::span<const row> rows_of(std::size_t patch) const noexcept;
    /// The place of a record in rows. The first one of a patch wins, as in MapSurfaceSet.TryGetRecord.
    [[nodiscard]] std::optional<std::size_t> find(const record_ref& reference) const noexcept;
    /// Throws a refusal for a surface that the map does not have.
    [[nodiscard]] const ground_frame& frame(std::string_view surface) const;

  private:
    std::vector<ground_surface> surfaces_;
    std::vector<const surface_patch*> patches_;
    std::vector<row> rows_;
    std::vector<std::size_t> starts_;
    std::vector<std::uint32_t> by_id_;
};

} // namespace khaoz::worlddata::map
