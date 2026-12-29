#pragma once

#include "worlddata/nav/search.hpp"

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

struct path_answer {
    khaoz::worlddata::nav::search_status status;
    uint64_t price_bits;
    uint32_t expanded;
    bool certified;
    struct waypoint {
        uint32_t x_bits, z_bits;
        int32_t layer;
        uint8_t kind;
    };
    std::vector<waypoint> raw;
    struct slice {
        uint32_t quota;
        khaoz::worlddata::nav::search_work work;
    };
    std::vector<slice> slices;
};

struct path_question {
    khaoz::worlddata::nav::search_request request;
    uint32_t exclusions;
    path_answer answer;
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
    std::vector<path_question> paths;

    [[nodiscard]] khaoz_nav_map_desc descriptor();
};

[[nodiscard]] corpus read(const std::filesystem::path& path);

} // namespace nav_corpus
