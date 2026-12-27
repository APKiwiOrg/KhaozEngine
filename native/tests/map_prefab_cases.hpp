#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_prefab_cases {

struct sample {
    std::string name;
    std::string bytes;
};

[[nodiscard]] std::vector<sample> bases();
[[nodiscard]] std::string input(const sample& base, std::string_view kind, std::uint32_t index);

} // namespace map_prefab_cases
