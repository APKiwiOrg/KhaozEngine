#pragma once

#include "scene_acquisition.hpp"
#include "water_body.hpp"
#include "water_cell_plan.hpp"

namespace khaoz::worlddata::map {

struct water_cell_source {
    const water_body_input& body;
    exact_value level;
    std::string_view transform_digest;
    std::span<const water_convex_part* const> parts;
};

class water_leaf_memory final : public std::pmr::memory_resource {
  public:
    [[nodiscard]] std::size_t peak() const noexcept { return peak_; }

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override;
    void do_deallocate(void* address, std::size_t bytes, std::size_t alignment) override;
    bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override { return this == &other; }

    std::size_t live_ = 0;
    std::size_t peak_ = 0;
};

struct water_cell_leaf {
    std::optional<scene_acquisition_admission::workspace> workspace;
    std::unique_ptr<water_leaf_memory> limbs;
    scene_acquisition_result dependency;
    bool selected = false;
    std::optional<water_body_result> compiled;
};

using water_dependency_provider = scene_acquisition_result (*)(const scoped_scene&, const scene_scope&);

[[nodiscard]] water_cell_leaf prepare_water_cell(const fp::FpScope& fp, const open_map& map, const scoped_scene& scene,
                                                 const water_cell_source& source, water_cell_grid grid,
                                                 water_cell_address address, const water_work_limits& limits,
                                                 scene_acquisition_admission& admission,
                                                 scene_dependency_store* dependencies = nullptr,
                                                 water_dependency_provider provider = nullptr);

} // namespace khaoz::worlddata::map
