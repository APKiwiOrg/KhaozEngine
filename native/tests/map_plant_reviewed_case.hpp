#pragma once

#include "worlddata/map/plant_clearance.hpp"

#include <array>
#include <cstdint>
#include <optional>
#include <string_view>
#include <utility>
#include <vector>

namespace map_plant_tests {

inline constexpr std::array<std::string_view, 29> reviewed_scenes{"plain",
                                                                  "tiny-footprint",
                                                                  "high-pose",
                                                                  "room-without-alias",
                                                                  "bound-after-budget",
                                                                  "bound-alias-after-budget",
                                                                  "opening-elsewhere",
                                                                  "opening-after-budget",
                                                                  "patch-fault-after-budget",
                                                                  "paint-over-face-limit",
                                                                  "edge-of-fade",
                                                                  "world-paint",
                                                                  "posed-paint",
                                                                  "index-level",
                                                                  "far-mask",
                                                                  "tag-ignore-case",
                                                                  "rule-limit",
                                                                  "posed-participant",
                                                                  "posed-floor",
                                                                  "band-no-candidates",
                                                                  "band-missing-density",
                                                                  "band-ordinary",
                                                                  "height-below-limit",
                                                                  "height-rounds-over-limit",
                                                                  "view-incomplete",
                                                                  "view-capacity",
                                                                  "view-not-representable",
                                                                  "cardinal-height-outside",
                                                                  "centre-outside"};

/// One small chunk built by hand, as MapPlantReviewedSceneTests builds it.
class reviewed_case {
  public:
    explicit reviewed_case(std::string_view scene);
    reviewed_case(const reviewed_case&) = delete;

    khaoz::worlddata::map::map_effective_view effective{};
    khaoz::worlddata::map::plant_chunk_view view{{.blockers = 1, .masks = 0}};
    std::vector<std::pair<float, float>> points;

  private:
    void add_patch(std::string_view id, int across, std::string_view scene, std::uint16_t underlay);

    khaoz::worlddata::map::foliage::layer layer_{};
    khaoz::worlddata::map::foliage::density full_{};
    std::vector<const khaoz::worlddata::map::foliage::density*> resident_;
    std::vector<khaoz::worlddata::map::effective_surface> surfaces_;
    std::vector<khaoz::worlddata::map::surface_patch> patches_;
    std::vector<khaoz::worlddata::map::space_patch_read> reads_;
    std::vector<khaoz::worlddata::map::space_record_read> records_;
    std::vector<khaoz::worlddata::map::plant_blocker> blockers_;
    std::vector<std::optional<khaoz::worlddata::map::plant_owner>> mask_owners_;
    std::vector<std::string_view> declared_{"floor", "z-floor"};
};

} // namespace map_plant_tests
