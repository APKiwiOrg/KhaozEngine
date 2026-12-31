#pragma once

#include "window_plants.hpp"

#include <mutex>

namespace khaoz::worlddata::map {

/// Owns a whole window. Its rows no longer change, but its chunks go one by one, also while others still share them.
class window_owner {
  public:
    explicit window_owner(std::unique_ptr<window_plant_rows> plants) noexcept : plants_(std::move(plants)) {}

    /// The ids of all models of the window in ordinal order.
    [[nodiscard]] std::span<const std::string> models() const noexcept { return plants_->models; }
    [[nodiscard]] std::size_t chunk_count() const noexcept { return plants_->chunks.size(); }
    [[nodiscard]] khaoz_status share(std::uint32_t chunk,
                                     std::shared_ptr<const worlddata::plant_chunk_view>& view) noexcept;
    /// Ends the window's own share of a chunk.
    [[nodiscard]] khaoz_status drop(std::uint32_t chunk) noexcept;

  private:
    std::mutex mutex_;
    std::unique_ptr<window_plant_rows> plants_;
};

} // namespace khaoz::worlddata::map
