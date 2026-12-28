#pragma once

#include "worlddata/map/surface_storage_index.hpp"

#include <cstdint>
#include <string>

namespace map_page_trace {

struct random {
    [[nodiscard]] std::uint32_t next() noexcept;
    std::uint32_t state = 0x924fd613U;
};

[[nodiscard]] std::string hash(std::string_view bytes);
[[nodiscard]] std::string name(std::uint32_t value);
[[nodiscard]] std::string failure(const khaoz::worlddata::map::refusal& value);
[[nodiscard]] std::string page_groups();
[[nodiscard]] std::string question_groups();

} // namespace map_page_trace
