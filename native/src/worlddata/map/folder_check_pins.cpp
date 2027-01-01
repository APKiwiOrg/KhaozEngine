#include "folder_check_facts.hpp"
#include "folder_check_input.hpp"

#include "asset_graph.hpp"
#include "building_intent.hpp"
#include "effective_attachments.hpp"
#include "map_tile_content.hpp"
#include "patch_storage.hpp"
#include "prefab_reference_edit.hpp"
#include "prefab_set.hpp"
#include "verified_assets.hpp"
#include "water_block.hpp"

#include <cstdint>
#include <map>
#include <span>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::check {
namespace {

/// More than a tree takes for one of its entries here, beside one place in a list.
constexpr std::uint64_t tree_node = 192;

/// Holds the digests of the transforms against the things of the map, each read as C# reads it for its digest.
class pin_reader {
  public:
    pin_reader(const map_expansion_input& input, folder_budget& budget)
        : input_(input), root_(*input.lease.picture().root), room_(budget) {
        if (const auto* transforms = root_.resource_transforms())
            for (const auto& row : transforms->rows()) {
                room_.charge(tree_node);
                open_.try_emplace({row.kind, row.owner_id}, &row);
            }
    }

    pin_count count() {
        if (open_.empty())
            return {};
        each_tile(input_, [&](const map_tile_lists& lists) {
            if (const auto& rows = lists.placements)
                for (const auto& row : *rows)
                    if (row)
                        if (const auto object = effective_placement(lists, *row); wanted("Placement", object.id))
                            hold("Placement", object.id, object);
        });
        ground();
        if (const auto* block = root_.building_intent()) {
            const auto& rows = block->data();
            for (const auto& storey : rows.storeys)
                hold("Storey", storey.id, storey.name);
            each("Light", rows.lights);
            each("Marker", rows.markers);
            each("RoofLink", rows.roof_links);
            each("RoofGroup", rows.roof_groups);
        }
        if (const auto* water = root_.water()) {
            for (const auto& medium : water->media())
                if (wanted("WaterMedium", medium.key))
                    hold("WaterMedium", medium.key,
                         prefab_medium_child{water_block::retain_views(std::span(&medium, 1), {})});
            for (const auto& body : water->bodies())
                if (wanted("WaterBody", body.id))
                    hold("WaterBody", body.id, prefab_water_child{water_block::retain_views({}, std::span(&body, 1))});
        }
        count_.unknown += open_.size();
        return count_;
    }

  private:
    [[nodiscard]] bool wanted(std::string_view kind, std::string_view id) const { return open_.contains({kind, id}); }

    template <typename Rows> void each(std::string_view kind, const Rows& rows) {
        for (const auto& row : rows)
            if (wanted(kind, row.id))
                hold(kind, row.id, row);
    }

    void ground() {
        std::map<std::string_view, std::vector<const surface_patch*>> floors;
        each_patch(input_, [&](const surface_patch& patch) {
            const auto& data = patch.data();
            if (wanted("Surface", data.key.surface_id)) {
                room_.charge(tree_node);
                floors[data.key.surface_id].push_back(&patch);
            }
            for (const auto& record : data.records)
                if (wanted("Record", record.id))
                    hold("Record", record.id, prefab_record_child{retain_remapped_record(record), data.key});
        });
        for (const auto& surface : root_.surfaces()) {
            const auto id = surface.id ? std::string_view(*surface.id) : std::string_view();
            if (!wanted("Surface", id))
                continue;
            prefab_surface_child floor{effective_prefab_surface(surface), {}};
            for (const auto* patch : floors[id]) {
                auto view = patch->data();
                view.records = {};
                floor.patches.push_back(patch_storage::retain_view(view));
            }
            hold("Surface", id, std::move(floor));
        }
    }

    void hold(std::string_view kind, std::string_view id, prefab_child_value value) {
        const auto found = open_.find({kind, id});
        if (found == open_.end())
            return;
        const auto& row = *found->second;
        const bool right = captured_descriptor_digest({{kind, id}, std::move(value), {{0, 0, 0}, 0, 1}, {}, kind},
                                                      row.pose) == row.source_digest;
        ++(right ? count_.right : count_.wrong);
        open_.erase(found);
    }

    const map_expansion_input& input_;
    const map_root& root_;
    growing_room room_;
    std::map<std::pair<std::string_view, std::string_view>, const standalone_transform*> open_;
    pin_count count_;
};

} // namespace

pin_count count_transform_pins(const map_expansion_input& input, folder_budget& budget) {
    return pin_reader(input, budget).count();
}

pin_count count_attachment_pins(const map_root& root, const verified_assets& models) {
    pin_count count;
    const auto* buildings = root.prefabs();
    if (buildings == nullptr)
        return count;
    for (const auto& row : buildings->data().attachments) {
        if (row.retired)
            continue;
        const auto* file = models.graph().find_resource(row.resource_id);
        ++(file == nullptr                                               ? count.unknown
           : file->declaration().reference.sha256 == row.resource_sha256 ? count.right
                                                                         : count.wrong);
    }
    return count;
}

} // namespace khaoz::worlddata::map::check
