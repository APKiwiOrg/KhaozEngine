#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_random {

struct asset_file {
    std::string path;
    std::string text;
};

struct prefab_variant {
    std::string id;
    std::string digest;
    std::string manifest_digest;
    std::vector<asset_file> files;
    std::string suppressed_support_digest;
    bool map_floor_beam = false;
};

class linked_prefabs {
  public:
    linked_prefabs();
    [[nodiscard]] const prefab_variant* for_seed(std::uint64_t seed) const;

  private:
    prefab_variant chain_;
    prefab_variant strip_;
    prefab_variant overlap_;
    prefab_variant beam_;
};

[[nodiscard]] std::vector<asset_file> renamed_resource_files(std::string_view old_name, std::string_view new_name);

} // namespace map_random
