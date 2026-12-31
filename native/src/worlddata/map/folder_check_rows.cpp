#include "folder_check_facts.hpp"
#include "folder_check_types.hpp"
#include "folder_check_values.hpp"

#include "building_intent.hpp"
#include "canonical_text.hpp"
#include "effective_attachments.hpp"
#include "map_expansion_input.hpp"
#include "map_tile_content.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"

#include <algorithm>
#include <array>
#include <optional>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::check {
namespace {

/// The members of a map that are compared as rows, and the one that no reader uses.
constexpr std::array<std::string_view, 12> own_facts{
    "$schema",  "placements",     "spawns",         "playerSpawns",
    "regions",  "prefabs",        "buildingIntent", "nativeResourceTransforms",
    "surfaces", "surfacePatches", "water",          "foliage"};

std::string_view digest_text(const digest256& digest) {
    const void* bytes = digest.data();
    return {static_cast<const char*>(bytes), digest.size()};
}

std::string patch_name(patch_key_view key) {
    return std::to_string(key.slot_x).append(",").append(std::to_string(key.slot_z));
}

template <typename Visit> void each_patch(const map_expansion_input& input, const Visit& visit) {
    if (input.patches)
        for (const auto& row : input.patches->rows)
            visit(*row.patch);
    else
        for (const auto& patch : input.lease.picture().root->patches())
            visit(patch);
}

template <typename Visit> void each_tile(const map_expansion_input& input, const Visit& visit) {
    if (input.whole)
        visit(*input.whole);
    for (const auto& tile : input.tiles)
        visit(tile->lists);
}

class row_reader {
  public:
    row_reader(fact_list& facts, const map_expansion_input& input, const fact_side& side, const fp::FpScope& scope)
        : facts_(facts), input_(input), root_(*input.lease.picture().root), side_(side),
          json_(scope, root_, side.converted) {
        const auto* poses = root_.resource_transforms();
        if (poses == nullptr || side.moves.empty())
            return;
        std::map<std::string_view, const standalone_transform*> record_poses;
        for (const auto& row : poses->rows())
            if (row.kind == "Record")
                record_poses.try_emplace(row.owner_id, &row);
        each_patch(input_, [&](const surface_patch& patch) {
            for (const auto& record : patch.data().records)
                if (const auto found = record_poses.find(record.id); found != record_poses.end())
                    add_pin(record, patch.data().key, *found->second);
        });
    }

    void read() {
        settings();
        buildings();
        intent();
        transforms();
        surfaces();
        water();
        plants();
        areas();
        each_tile(input_, [&](const map_tile_lists& lists) {
            tile_rows(lists, lists.placements, check_kind::placement);
            tile_rows(lists, lists.spawns, check_kind::spawn);
            tile_rows(lists, lists.player_spawns, check_kind::player_spawn);
            if (!lists.sculpt.empty())
                facts_.add(check_kind::settings, {"sculpt"}, fact_values{}.add(lists.sculpt.size()));
        });
        each_patch(input_, [&](const surface_patch& row) { patch(row.data()); });
    }

  private:
    /// Areas may share a name, and the first of two decides, so their order counts.
    void areas() {
        std::size_t order = 0;
        for (const auto& area : json_.rows({"regions", "name"}))
            facts_.add(check_kind::area, {area.name}, fact_values(area.values).add(order++));
    }

    void settings() {
        for (const auto& member : members_of(type_named("MapDocument")))
            if (!names_contain(own_facts, member.name))
                facts_.add(check_kind::settings, {member.name}, json_.member(member.name));
        facts_.add(check_kind::settings, {"sculptCellSize"}, fact_values{}.add(root_.sculpt_cell_size()));
    }
    /// That the map has a block, and in which version.
    void block(std::string_view name, bool there, std::initializer_list<std::int32_t> versions = {}) {
        fact_values values;
        values.add(there);
        for (const auto version : versions)
            values.add(version);
        facts_.add(check_kind::settings, {name}, values);
    }
    template <typename Rows> void list(const Rows& rows, check_kind kind) {
        for (const auto& row : rows)
            facts_.add(kind, {row.id}, values_of(row));
    }

    void buildings() {
        const auto* prefabs = root_.prefabs();
        if (prefabs == nullptr)
            return block("prefabs", false);
        const auto& set = prefabs->data();
        block("prefabs", true, {set.payload_version, set.expansion_version});
        list(set.instances, check_kind::instance);
        for (const auto& row : set.transfers)
            facts_.add(check_kind::transfer, {row.instance_id, row.binding.child.kind, row.binding.child.key},
                       values_of(row));
        for (const auto& row : set.attachments)
            attachment(row);
    }

    void attachment(const prefab_attachment_transfer& row) {
        const auto& [placement, resource, sha256, kind, children, retired] = row;
        bool moved = false;
        fact_values values;
        values.add(sha256).add(retired);
        add_unordered(values, children, [&](const prefab_attachment_child& child) {
            const auto& [local, world_id, anchor, pose, source_digest] = child;
            fact_values brought;
            brought.add(local.kind).add(local.key).add(world_id).add(values_of(pose).digest());
            const auto* move = retired ? nullptr : move_of({local.kind, world_id});
            if (move == nullptr)
                return brought.add(anchor).add(source_digest);
            moved = true;
            return brought.add(anchor == (side_.converted ? move->to : move->from).view())
                .add(pin_of(world_id).value_or(std::string(source_digest)));
        });
        facts_.add(check_kind::attachment, {placement, kind, resource}, values, moved);
    }

    void intent() {
        const auto* intent = root_.building_intent();
        if (intent == nullptr)
            return block("buildingIntent", false);
        const auto& set = intent->data();
        block("buildingIntent", true, {set.payload_version});
        list(set.roof_links, check_kind::roof_link);
        list(set.roof_groups, check_kind::roof_group);
        list(set.lights, check_kind::light);
        list(set.markers, check_kind::marker);
        list(set.roofs, check_kind::roof);
        list(set.storeys, check_kind::storey);
    }

    void transforms() {
        const auto* transforms = root_.resource_transforms();
        if (transforms == nullptr)
            return;
        for (const auto& [kind, owner, pose, source_digest] : transforms->rows()) {
            const bool moved = move_of({kind, owner}) != nullptr;
            const std::string pin(source_digest);
            facts_.add(check_kind::transform, {owner, kind},
                       values_of(pose).add(moved ? pin_of(owner).value_or(pin) : pin), moved);
        }
    }

    /// The digest over all patches stands in no file of the new map.
    void surfaces() {
        for (const auto& floor : json_.rows({"surfaces", "id", "semanticSha256"}))
            facts_.add(check_kind::surface, {floor.name}, floor.values, floor.had_left_out);
    }

    void water() {
        const auto* water = root_.water();
        block("water", water != nullptr);
        if (water == nullptr)
            return;
        for (const auto& medium : water->media())
            facts_.add(check_kind::medium, {medium.key}, values_of(medium));
        list(water->bodies(), check_kind::water);
    }

    void plants() {
        const auto* foliage = root_.foliage();
        block("foliage", foliage != nullptr);
        if (foliage == nullptr)
            return;
        std::size_t order = 0;
        for (const auto& layer : foliage->layers) {
            facts_.add(check_kind::plant_layer, {layer.id}, values_of(layer).add(order++));
            for (const auto& mask : layer.masks)
                facts_.add(check_kind::plant_mask, {mask.id, layer.id}, values_of(mask));
            for (const auto& owner : layer.owners)
                facts_.add(check_kind::plant_owner,
                           {owner.owner.id, foliage::child_names.at(static_cast<std::size_t>(owner.owner.kind)),
                            owner.owner.scope == foliage::reference_scope::world ? "World" : "Local", layer.id},
                           values_of(owner));
        }
    }

    template <typename Rows> void tile_rows(const map_tile_lists& lists, const Rows& rows, check_kind kind) {
        if (!rows)
            return;
        for (const auto& row : *rows) {
            if (!row)
                reject(refusal(refusal_reason::prefab_state_unreadable));
            facts_.add(kind, {lists.view(row->id).value_or("")}, tile_values(lists, *row));
        }
    }
    template <typename Row> static fact_values tile_values(const map_tile_lists& lists, const Row& row) {
        fact_values values;
        values.add(row.x).add(row.z).add(row.tags.has_value());
        if (const auto& tags = row.tags)
            for (const auto tag : *tags)
                values.add(lists.view(tag));
        own_values(values, lists, row);
        return values;
    }
    /// The types themselves are compared, because both maps have the same writer.
    static void own_values(fact_values& values, const map_tile_lists& lists, const map_tile_placement& row) {
        values.add(lists.view(row.kind)).add(row.y).add(row.yaw).add(row.scale).add(row.numeric_id);
        values.add(lists.view(row.asset_id)).add(lists.view(row.display_name)).add(row.support_binding.has_value());
        if (const auto& binding = row.support_binding)
            values.add(binding->kind)
                .add(lists.view(binding->surface_id))
                .add(lists.view(binding->space_id))
                .add(binding->reference_y)
                .add(binding->search_below)
                .add(binding->search_above);
    }
    static void own_values(fact_values& values, const map_tile_lists& lists, const map_tile_spawn& row) {
        values.add(lists.view(row.archetype_id)).add(row.enabled);
    }
    static void own_values(fact_values& values, const map_tile_lists&, const map_tile_player_spawn& row) {
        values.add(row.yaw).add(row.enabled);
    }

    void patch(const surface_patch_view& data) {
        auto ground = data;
        ground.records = {};
        facts_.add(check_kind::patch, {data.key.surface_id, patch_name(data.key)}, values_of(ground));
        for (const auto& record : data.records) {
            const auto move = side_.moves.find(record.id);
            const bool moved = move != side_.moves.end();
            const auto anchor = moved && !side_.converted ? move->second.to.view() : data.key;
            facts_.add(check_kind::record, {record.id}, values_of(record).add(anchor), moved);
        }
    }

    /// What the digest of a moved outline has to be in the new map: made again when it fits in the old one.
    void add_pin(const topology_record& record, patch_key_view anchor, const standalone_transform& transform) {
        const auto move = side_.moves.find(record.id);
        if (!side_.converted && move != side_.moves.end() &&
            captured_record_digest(record, anchor, transform.pose) == transform.source_digest)
            pins_.emplace(record.id, captured_record_digest(record, move->second.to.view(), transform.pose));
    }
    [[nodiscard]] std::optional<std::string> pin_of(std::string_view record) const {
        const auto found = pins_.find(record);
        return found == pins_.end() ? std::nullopt : std::optional(found->second);
    }

    struct owner_name {
        std::string_view kind;
        std::string_view id;
    };
    [[nodiscard]] const outline_move* move_of(const owner_name& row) const {
        if (row.kind != "Record")
            return nullptr;
        const auto found = side_.moves.find(row.id);
        return found == side_.moves.end() ? nullptr : &found->second;
    }

    fact_list& facts_;
    const map_expansion_input& input_;
    const map_root& root_;
    const fact_side& side_;
    json_values json_;
    std::map<std::string, std::string, std::less<>> pins_;
};

} // namespace

outline_moves moves_of(const map_expansion_input& input) {
    outline_moves moves;
    const auto owned = [](patch_key_view key) {
        return surface_page_key{std::string(key.surface_id), key.slot_x, key.slot_z};
    };
    each_patch(input, [&](const surface_patch& patch) {
        for (const auto& record : patch.data().records)
            if (const auto* outline = std::get_if<space_footprint>(&record.value);
                outline != nullptr && outline->lattice != patch.data().key)
                moves.try_emplace(std::string(record.id), owned(patch.data().key), owned(outline->lattice));
    });
    return moves;
}

void add_rows(fact_list& facts, const map_expansion_input& input, const fact_side& side, const fp::FpScope& scope) {
    row_reader(facts, input, side, scope).read();
}

void add_old_rows(fact_list& facts, const map_expansion_input& input) {
    if (const auto* plants = input.lease.picture().root->foliage())
        for (const auto& layer : plants->layers)
            for (const auto& chunk : layer.chunks)
                facts.add(check_kind::plant_chunk,
                          {layer.id, std::to_string(chunk.key.x).append(",").append(std::to_string(chunk.key.z))},
                          fact_values{}.add(digest_text(chunk.sha256)));
}

} // namespace khaoz::worlddata::map::check
