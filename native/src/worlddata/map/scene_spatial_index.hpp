#pragma once

#include "scene_owners.hpp"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct scene_row_filter {
    const void* context;
    bool (*accepts)(const void*, const scene_resource&);
};

struct scene_row_bounds {
    const void* context = nullptr;
    std::optional<scene_box> (*get)(const void*, const scene_resource&) = nullptr;
};

[[nodiscard]] bool touches(scene_box left, scene_box right) noexcept;

class scene_spatial_index {
  public:
    void build(std::span<const scene_resource* const> rows, scene_row_bounds supplemental = {});
    [[nodiscard]] std::vector<scene_dependency_key> query(scene_box box, scene_row_filter filter, std::size_t maximum,
                                                          std::uint64_t& visits, scene_row_bounds candidate = {}) const;

  private:
    struct node {
        scene_box bounds;
        std::size_t start;
        std::size_t count;
        std::size_t right;
    };

    class builder;
    void visit(std::size_t index, scene_box box, scene_row_filter filter, std::size_t maximum,
               std::vector<scene_dependency_key>& matches, std::uint64_t& visits, scene_row_bounds candidate) const;

    std::vector<node> nodes_;
    std::vector<const scene_resource*> rows_;
};

} // namespace khaoz::worlddata::map
