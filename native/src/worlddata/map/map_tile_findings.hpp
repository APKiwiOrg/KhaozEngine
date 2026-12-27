#pragma once

#include "map_tile_content.hpp"

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

enum class map_tile_list : std::uint8_t { placement, spawn, player_spawn, sculpt };
enum class map_tile_issue : std::uint8_t {
    required_id = 1,
    duplicate_id = 2,
    required_text = 4,
    scale_range = 8,
    scale_nonfinite = 16,
    duplicate_sculpt = 32,
    wrong_owner = 64,
};

struct map_tile_finding_row {
    static constexpr std::uint16_t no_id = 0xffff;
    std::size_t first = 0;
    std::size_t id_start = 0;
    map_tile_coord sculpt;
    std::int32_t index;
    float x = 0;
    float z = 0;
    float scale = 0;
    std::uint16_t id_size = no_id;
    map_tile_list list;
    std::uint8_t issues = 0;

    void add(map_tile_issue issue) noexcept { issues |= static_cast<std::uint8_t>(issue); }
};

/// The names a finding carries for its tile.
struct map_tile_origin {
    std::string_view source;
    std::string_view path;
};

class map_tile_findings {
  public:
    map_tile_findings() = default;
    map_tile_findings(map_tile_coord coord, map_tile_origin origin, std::vector<map_tile_finding_row> entries,
                      std::string ids, std::size_t count) noexcept;

    [[nodiscard]] bool empty() const noexcept { return entries_.empty(); }
    [[nodiscard]] std::size_t size() const noexcept { return count_; }
    [[nodiscard]] refusal front() const noexcept { return (*this)[0]; }
    [[nodiscard]] refusal operator[](std::size_t index) const noexcept;

  private:
    std::vector<map_tile_finding_row> entries_;
    std::size_t count_ = 0;
    std::string ids_;
    map_tile_coord coord_;
    refusal_text source_;
    refusal_text path_;
};

struct map_tile_failure {
    explicit map_tile_failure(refusal error, map_tile_findings details = {}) noexcept
        : first(std::move(error)), findings(std::move(details)) {}

    refusal first;
    map_tile_findings findings;
};

} // namespace khaoz::worlddata::map
