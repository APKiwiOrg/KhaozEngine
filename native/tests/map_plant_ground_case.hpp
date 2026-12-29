#pragma once

#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/plant_ground.hpp"

#include <array>
#include <memory>
#include <optional>
#include <string_view>
#include <vector>

namespace map_plant_tests {

namespace map = khaoz::worlddata::map;

enum class ground_theme : std::uint8_t { plain, legacy, paint, layered, limits, spaces, budget };

inline constexpr std::array<std::string_view, 7> ground_theme_names{"plain",  "legacy", "paint", "layered",
                                                                    "limits", "spaces", "budget"};

/// Where a pose first leaves the range that it can hold.
enum class plant_freeze : std::uint8_t { none, grid, halo, shared };

inline constexpr std::array<std::string_view, 4> freeze_names{"", "freeze-y", "freeze-halo", "freeze-bound"};

/// One chunk with its floors, as the managed driver makes it from the same seed.
class ground_case {
  public:
    ground_case(ground_theme of, int index, bool posed = false, plant_freeze freeze = plant_freeze::none);
    ground_case(const ground_case&) = delete;

    map::map_effective_view effective{};
    map::plant_chunk_view view{{.blockers = 0, .masks = 0}};
    /// The layer the view borrows, which the clearance scenes add to.
    [[nodiscard]] map::foliage::layer& layer() noexcept { return layer_; }
    /// Every resident density sample at its highest.
    void fill_raster() noexcept {
        for (auto& samples : samples_)
            samples.fill(std::byte{255});
    }

  private:
    struct maker;

    map::foliage::layer layer_{};
    std::unique_ptr<map_space_tests::prepared_fixture> fixture_;
    std::vector<map::foliage::density> samples_;
    std::vector<const map::foliage::density*> resident_;
    std::vector<map::effective_surface> surfaces_;
    std::vector<map::surface_patch> patches_;
    std::vector<map::space_patch_read> reads_;
    std::vector<std::string_view> declared_;
    std::vector<map::plant_paint_region> regions_;
    std::vector<std::array<map::exact_xz, 3>> polygons_;
};

} // namespace map_plant_tests
