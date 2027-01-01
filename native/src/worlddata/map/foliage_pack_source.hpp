#pragma once

#include "foliage_density_source.hpp"
#include "open_map.hpp"

namespace khaoz::worlddata::map::foliage {

class foliage_pack_source;
using foliage_pack_source_result = std::variant<std::shared_ptr<const foliage_pack_source>, refusal>;

/// A pinned foliage index. A decoded pack stays live through every outstanding density view.
class foliage_pack_source final : public density_source {
  public:
    [[nodiscard]] static foliage_pack_source_result open(std::shared_ptr<const map_lease> lease) noexcept;
    ~foliage_pack_source() override;

    [[nodiscard]] std::optional<density_location> lookup(std::string_view layer_id, coord key) const noexcept override;
    [[nodiscard]] const layer* find_layer(std::string_view layer_id) const noexcept override;
    [[nodiscard]] density_read read(std::string_view layer_id, coord key,
                                    std::uint64_t& file_reads) const noexcept override;

  private:
    struct storage;
    explicit foliage_pack_source(std::shared_ptr<const map_lease> lease);

    std::unique_ptr<storage> data_;
};

} // namespace khaoz::worlddata::map::foliage
