#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_foliage_cases {

struct recipe {
    std::string name;
    std::string form;
    std::uint32_t places;
    std::vector<std::string> edits;
};

struct corpus {
    std::string model;
    std::string layer;
    std::vector<recipe> recipes;
};

[[nodiscard]] corpus load();
[[nodiscard]] std::string make(const corpus& input, const recipe& row, std::uint32_t seed, bool stored);
[[nodiscard]] std::string whole_root(std::string_view foliage, bool stored);

} // namespace map_foliage_cases
