#pragma once

#include "foliage_pack.hpp"
#include "refusal.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map::foliage {

enum class density_read_status : std::uint8_t { found, absent, unavailable, invalid, capacity_exceeded, out_of_memory };

struct density_read {
    density_read_status status;
    std::optional<density_pack_row> chunk{};
    std::shared_ptr<const void> backing{};
    std::optional<refusal> detail{};
};

struct density_location {
    const layer* raster;
    const chunk* declared;
    const pack* stored;
};

/// Where a scene finds the plants of its map. Layers and chunks live as long as the source, and a density as long as
/// its backing.
class density_source {
  public:
    density_source() = default;
    density_source(const density_source&) = delete;
    density_source& operator=(const density_source&) = delete;
    virtual ~density_source() = default;

    [[nodiscard]] virtual const layer* find_layer(std::string_view layer_id) const = 0;
    /// What the map says about a chunk. Nothing when no plant grows there.
    [[nodiscard]] virtual std::optional<density_location> lookup(std::string_view layer_id, coord key) const = 0;
    [[nodiscard]] virtual density_read read(std::string_view layer_id, coord key, std::uint64_t& file_reads) const = 0;
};

} // namespace khaoz::worlddata::map::foliage
