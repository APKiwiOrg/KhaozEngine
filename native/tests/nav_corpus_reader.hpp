#pragma once

#include "khaoz/khaoz_nav.h"

#include <filesystem>
#include <vector>

namespace nav_corpus {

enum class question_kind : uint8_t { point, footprint, walk, path };

struct question {
    question_kind kind;
    uint32_t exclusions;
    khaoz_nav_segment segment;
    bool allowed;
};

struct layer_rows {
    std::vector<uint16_t> clearance;
    std::vector<float> surface, resting;
    std::vector<uint8_t> accepted, exits;
};

struct corpus {
    khaoz_nav_body body{};
    khaoz_nav_columns capture{};
    std::vector<uint32_t> starts;
    std::vector<khaoz_nav_surface> surfaces;
    std::vector<khaoz_nav_layer> layers;
    std::vector<layer_rows> cells;
    std::vector<khaoz_nav_link> links;
    std::vector<question> segments;

    [[nodiscard]] khaoz_nav_map_desc descriptor();
};

[[nodiscard]] corpus read(const std::filesystem::path& path);

} // namespace nav_corpus
