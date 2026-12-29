#pragma once

#include "water_bound_source.hpp"
#include "water_occupied_geometry.hpp"

#include <map>
#include <memory>
#include <span>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_occupied_input {
    membership_rect area;
    std::optional<std::span<const space_footprint* const>> declared;
    water_exact_storage* limbs = nullptr;
};

struct water_occupied_storage {
    explicit water_occupied_storage(std::pmr::memory_resource& upstream, water_exact_storage* limbs = nullptr)
        : owned_(limbs ? nullptr : std::make_unique<water_exact_storage>(upstream)),
          exact_(limbs ? limbs : owned_.get()) {}

    [[nodiscard]] water_exact_storage& exact() noexcept { return *exact_; }

    std::map<std::pair<std::string_view, std::string_view>, std::string> digests;
    std::vector<water_occupied_part> parts;

  private:
    std::unique_ptr<water_exact_storage> owned_;
    water_exact_storage* exact_;
};

using water_occupied_result = std::variant<std::unique_ptr<const water_occupied_storage>, water_bound_gap>;

[[nodiscard]] water_occupied_result prepare_water_occupied(const fp::FpScope& scope, const map_effective_view& view,
                                                           const water_occupied_input& input,
                                                           const space_refinement_limits& limits,
                                                           water_work_meter& meter);

} // namespace khaoz::worlddata::map
