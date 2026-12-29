#pragma once

#include "water_bound_source.hpp"
#include "water_occupied_geometry.hpp"

#include <limits>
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
    explicit water_occupied_storage(std::pmr::memory_resource& upstream, water_exact_storage* limbs = nullptr,
                                    scene_acquisition_admission::workspace* work = nullptr)
        : owned_(limbs ? nullptr : std::make_unique<water_exact_storage>(upstream)),
          exact_(limbs ? limbs : owned_.get()) {
        if (work)
            work_.emplace(work->subscope());
    }

    [[nodiscard]] scene_acquisition_admission::workspace* workspace() noexcept { return work_ ? &*work_ : nullptr; }

    [[nodiscard]] water_exact_storage& exact() noexcept { return *exact_; }

    static constexpr auto unstored_digest = std::numeric_limits<std::size_t>::max();

    struct digest_row {
        std::string text;
        std::size_t offset = unstored_digest;
    };

    using digest_rows = std::map<std::pair<std::string_view, std::string_view>, digest_row>;
    std::unique_ptr<digest_rows> digests = std::make_unique<digest_rows>();
    std::vector<water_occupied_part> parts;
    void seal_digests();

  private:
    std::optional<scene_acquisition_admission::workspace> work_;
    std::vector<char> digest_text_;
    std::unique_ptr<water_exact_storage> owned_;
    water_exact_storage* exact_;
};

using water_occupied_result = std::variant<std::unique_ptr<const water_occupied_storage>, water_bound_gap>;

[[nodiscard]] water_occupied_result prepare_water_occupied(const fp::FpScope& scope, const map_effective_view& view,
                                                           const water_occupied_input& input,
                                                           const space_refinement_limits& limits,
                                                           water_work_meter& meter);

} // namespace khaoz::worlddata::map
