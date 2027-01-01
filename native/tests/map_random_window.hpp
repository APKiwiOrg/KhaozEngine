#pragma once

#include "map_random_counts.hpp"
#include "map_random_world.hpp"
#include "worlddata/map/scene_generation.hpp"

#include <cstdint>
#include <exception>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>

namespace map_random {

struct window_refusal : std::exception {
    window_refusal(std::string_view step, std::uint8_t state, std::optional<khaoz::worlddata::map::refusal> detail,
                   std::optional<square> place, std::optional<khaoz::worlddata::map::refusal> allowance = {}) noexcept
        : stage(step), status(state), reason(std::move(detail)), at(place), capacity(std::move(allowance)) {}

    [[nodiscard]] const char* what() const noexcept override { return "Format 9 window refused"; }

    std::string_view stage;
    std::uint8_t status;
    std::optional<khaoz::worlddata::map::refusal> reason;
    std::optional<square> at;
    std::optional<khaoz::worlddata::map::refusal> capacity;
};

class old_map {
  public:
    explicit old_map(std::string_view document, std::span<const asset_file> files = {},
                     std::shared_ptr<const khaoz::worlddata::map::verified_assets> models = {},
                     const khaoz::worlddata::map::space_query_limits& limits = {});
    ~old_map();

    [[nodiscard]] std::string window(square place, std::string* ground_chain = nullptr,
                                     std::string* roof_expansion = nullptr, counters* shown = nullptr) const;
    [[nodiscard]] std::string plant_window(square place, counters* shown = nullptr) const;
    [[nodiscard]] const khaoz::worlddata::map::open_map& map() const { return *map_; }
    [[nodiscard]] std::shared_ptr<const khaoz::worlddata::map::verified_assets> models() const { return models_; }
    [[nodiscard]] const std::optional<window_refusal>& refusal() const { return refusal_; }
    [[nodiscard]] std::shared_ptr<const khaoz::worlddata::map::scene_generation> generation() const {
        return generation_;
    }

  private:
    std::unique_ptr<khaoz::worlddata::map::open_map> map_;
    std::shared_ptr<const khaoz::worlddata::map::verified_assets> models_;
    std::shared_ptr<const khaoz::worlddata::map::scene_generation> generation_;
    std::optional<window_refusal> refusal_;
    khaoz::worlddata::map::space_query_limits limits_;
};

} // namespace map_random
