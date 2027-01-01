#pragma once

#include "surface_pages.hpp"
#include "surface_patch.hpp"

#include <cstdint>
#include <functional>
#include <map>
#include <vector>

namespace khaoz::worlddata::map {

/// Finds records by their names. It sorts the names of a patch only when somebody asks for one.
class stored_records {
  public:
    /// None for a patch that is not here.
    using patch_lookup = std::function<const surface_patch_view*(patch_key_view)>;

    explicit stored_records(patch_lookup patches, std::function<void(std::uint64_t)> reserve = {})
        : patches_(std::move(patches)), reserve_(std::move(reserve)) {}

    [[nodiscard]] const topology_record* find(const record_ref& reference);

  private:
    patch_lookup patches_;
    std::function<void(std::uint64_t)> reserve_;
    std::map<patch_key_view, std::vector<const topology_record*>, surface_detail::key_less> names_;
};

} // namespace khaoz::worlddata::map
