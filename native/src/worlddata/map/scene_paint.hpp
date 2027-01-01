#pragma once

#include "prefab_reference_edit.hpp"
#include "root_surfaces.hpp"
#include "scene_native.hpp"

namespace khaoz::worlddata::map {

class scene_generation;
class scene_scan;
class scene_surface_admission;
struct scene_demand_result;
struct scene_scope;

class scene_paint_catalog {
  public:
    struct floor {
        root_surface surface;
        standalone_transform transform;
        std::string_view owner;
        std::vector<surface_patch> patches;
        bool has_patches;
    };

    void add(std::string_view owner, const prefab_surface_child& floor, const effective_transform& pose,
             scene_scan& scan);

    [[nodiscard]] const auto& floors() const noexcept { return floors_; }

  private:
    std::optional<prefab_remap_storage> storage_;
    std::map<std::string_view, floor, ordinal_less> floors_;
};

struct scene_paint_input {
    std::vector<const root_surface*> descriptors;
    std::vector<standalone_transform> transforms;
    std::vector<scene_native_patch> patches;
    std::uint64_t retained_payload_bytes = 0;
    bool opened_native = false;
    [[nodiscard]] bool empty() const noexcept { return patches.empty(); }
};

[[nodiscard]] scene_paint_input find_scene_paint(const std::shared_ptr<const scene_generation>& source,
                                                 const scene_demand_result& demand, const scene_scope& scope,
                                                 const scene_native_input& native, scene_surface_admission& admission,
                                                 scene_acquisition_admission::workspace* workspace);

} // namespace khaoz::worlddata::map
