#pragma once

#include "foliage_pack.hpp"
#include "open_map.hpp"

namespace khaoz::worlddata::map::foliage {

enum class density_read_status : std::uint8_t { found, absent, unavailable, invalid, capacity_exceeded, out_of_memory };

struct density_read {
    density_read_status status;
    std::optional<density_pack_row> chunk{};
    std::shared_ptr<const void> backing{};
    std::optional<refusal> detail{};
};

class foliage_pack_source;
using foliage_pack_source_result = std::variant<std::shared_ptr<const foliage_pack_source>, refusal>;

struct density_location {
    const layer* raster;
    const chunk* declared;
    const pack* stored;
};

/// A pinned foliage index. A decoded pack stays live through every outstanding density view.
class foliage_pack_source {
  public:
    [[nodiscard]] static foliage_pack_source_result open(std::shared_ptr<const map_lease> lease) noexcept;
    ~foliage_pack_source();

    [[nodiscard]] std::optional<density_location> lookup(std::string_view layer_id, coord key) const noexcept;
    [[nodiscard]] const layer* find_layer(std::string_view layer_id) const noexcept;
    [[nodiscard]] density_read read(std::string_view layer_id, coord key, std::uint64_t& file_reads) const noexcept;

  private:
    struct storage;
    explicit foliage_pack_source(std::shared_ptr<const map_lease> lease);

    std::unique_ptr<storage> data_;
};

} // namespace khaoz::worlddata::map::foliage
