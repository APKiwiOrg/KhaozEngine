#pragma once

#include "paint_window_search.hpp"
#include "root_surfaces.hpp"
#include "scene_native.hpp"
#include "scene_spatial_index.hpp"

namespace khaoz::worlddata::map {

class scene_generation;
class scene_scan;
class scene_surface_admission;
class verified_assets;
struct effective_child;
struct prefab_asset;
struct prefab_instance;
struct scene_demand_result;
struct scene_scope;
struct support_payload;

class scene_paint_catalog {
  public:
    struct patch {
        const surface_patch* geometry;
        paint_search_box bounds;
    };
    struct floor {
        const scene_resource* row;
        const prefab_surface* original;
        std::string_view target;
        std::vector<patch> patches;
        bool retained = false;
    };
    struct native_patch {
        const map_surface* surface;
        const surface_index_entry* entry;
        paint_search_box bounds;
    };

    void add(const scene_resource& row, const prefab_surface_child& world, const effective_child& child,
             const scene_owner& owner, const verified_assets& assets, scene_owners& names, scene_scan& scan);
    void finish(const scene_generation& source, scene_scan& scan);
    [[nodiscard]] const auto& floors() const noexcept { return floors_; }
    [[nodiscard]] const auto& native() const noexcept { return native_; }
    [[nodiscard]] bool turned() const noexcept { return turned_; }
    [[nodiscard]] bool empty() const noexcept { return !has_paint_; }
    [[nodiscard]] scene_row_bounds bounds() const noexcept;

  private:
    using definitions = std::map<std::string_view, const prefab_surface_child*, ordinal_less>;
    using slots = std::map<std::pair<std::int64_t, std::int64_t>, const surface_patch*>;
    struct support_origin {
        std::map<const void*, const surface_patch*> patches;
        std::map<std::string_view, const prefab_surface*, ordinal_less> surfaces;
    };
    [[nodiscard]] const prefab_surface_child* local_surface(const effective_child& child, const scene_owner& owner,
                                                            const verified_assets& assets);

    std::map<const prefab_asset*, definitions> base_sources_;
    std::map<const prefab_instance*, definitions> overrides_;
    std::map<const prefab_surface_child*, slots> local_patches_;
    std::map<const support_payload*, support_origin> supports_;
    std::map<std::string_view, floor, ordinal_less> floors_;
    std::map<scene_dependency_key, native_patch, scene_key_less> native_;
    std::uint64_t working_bytes_ = 0;
    bool turned_ = false;
    bool has_paint_ = false;
};

using scene_paint_descriptor = std::variant<const root_surface*, root_surface>;

struct scene_paint_input {
    std::vector<scene_paint_descriptor> descriptors;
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
