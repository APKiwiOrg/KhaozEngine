#pragma once

#include "map_test_folder.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <filesystem>
#include <fstream>
#include <iterator>
#include <memory>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace map_trace {

inline std::string text_of(const fs::path& path) {
    const auto text = path.u8string();
    return {text.begin(), text.end()};
}

inline std::string bytes_of(const fs::path& path) {
    std::ifstream file(path, std::ios::binary);
    REQUIRE(file.is_open());
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}

inline void write_bytes(const fs::path& path, std::string_view bytes) {
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    file << bytes;
    REQUIRE(static_cast<bool>(file.flush()));
}

inline std::unique_ptr<khaoz::worlddata::map::open_map> opened(khaoz::worlddata::map::open_map_result result) {
    if (const auto* refused = std::get_if<khaoz::worlddata::map::refusal>(&result))
        FAIL("the map was refused for reason " << static_cast<int>(refused->reason) << " at "
                                               << std::string(refused->field_path().view()));
    return std::move(*std::get_if<std::unique_ptr<khaoz::worlddata::map::open_map>>(&result));
}

} // namespace map_trace
