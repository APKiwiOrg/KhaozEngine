#pragma once

#include "foliage_density_source.hpp"

#include <cstdint>

namespace khaoz::worlddata::map {

class folder_scene_loads;

/// The plants of a map folder for one window. It reads a plant file when somebody asks for a chunk in it.
class folder_density final : public foliage::density_source {
  public:
    /// Outlives this.
    explicit folder_density(folder_scene_loads& loads) noexcept : loads_(loads) {}

    [[nodiscard]] const foliage::layer* find_layer(std::string_view layer_id) const override;
    [[nodiscard]] std::optional<foliage::density_location> lookup(std::string_view layer_id,
                                                                  foliage::coord key) const override;
    [[nodiscard]] foliage::density_read read(std::string_view layer_id, foliage::coord key,
                                             std::uint64_t& file_reads) const override;

  private:
    folder_scene_loads& loads_;
    /// The plant files that no answer has counted yet start here.
    mutable std::uint64_t counted_ = 0;
};

} // namespace khaoz::worlddata::map
