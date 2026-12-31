#include "folder_check_facts.hpp"

#include "building_intent.hpp"
#include "canonical_text.hpp"
#include "effective_attachments.hpp"
#include "folder_convert_rows.hpp"
#include "folder_plant_geometry.hpp"
#include "foliage.hpp"
#include "map_expansion_input.hpp"
#include "map_tile_content.hpp"
#include "patch_storage.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"
#include "water_block.hpp"

#include <algorithm>
#include <array>
#include <optional>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::check {
namespace {

using texts = std::span<const std::string_view>;

/// The members of a map that are compared as rows, and the one that no reader uses.
constexpr std::array<std::string_view, 12> own_facts{
    "$schema",  "placements",     "spawns",         "playerSpawns",
    "regions",  "prefabs",        "buildingIntent", "nativeResourceTransforms",
    "surfaces", "surfacePatches", "water",          "foliage"};

std::string without(std::string_view row, texts names) {
    std::string text("{");
    const canonical_object object(row);
    for (const auto& member : object.members())
        if (!names_contain(names, member.name))
            text.append(member.name).append(":").append(member.value).append(",");
    return text;
}

digest256 value_of(patch_digest_result result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<digest256>(result);
}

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
        : facts_(facts), input_(input), root_(*input.lease.picture().root), side_(side), scope_(scope) {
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
        add_types(facts_, root_);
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
        const auto text = conversion::typed_member(scope_, root_, "regions");
        std::size_t order = 0;
        for (const auto row : canonical_items(text))
            facts_.add(check_kind::area, {canonical_decoded(conversion::field(row, "name"))},
                       fact_values{}.add(order++).add(row));
    }

    void setting(std::string_view name, std::string_view text) {
        facts_.add(check_kind::settings, {name}, fact_values{}.add(text));
    }

    void settings() {
        for (const auto& member : members_of(type_named("MapDocument")))
            if (!names_contain(own_facts, member.name))
                setting(member.name, conversion::typed_member(scope_, root_, member.name));
        facts_.add(check_kind::settings, {"sculptCellSize"}, fact_values{}.add(root_.sculpt_cell_size()));
    }

    [[nodiscard]] std::string block(const root_block* value) const {
        return value == nullptr ? std::string("{}")
                                : conversion::text_of(scope_, [&](form_writer& out) { value->write(out); });
    }

    /// Every row of one list under its id, as it is written.
    void list(const canonical_object& block, std::string_view name, check_kind kind) {
        for (const auto row : canonical_items(block.find(name).value_or("[]")))
            facts_.add(kind, {canonical_decoded(conversion::field(row, "id"))}, fact_values{}.add(row));
    }

    void buildings() {
        const auto text = block(root_.prefabs());
        const canonical_object set(text);
        setting("prefabs", without(text, std::array<std::string_view, 3>{"instances", "transfers", "attachments"}));
        list(set, "instances", check_kind::instance);
        for (const auto row : canonical_items(set.find("transfers").value_or("[]"))) {
            const auto binding = conversion::field(row, "binding"), child = conversion::field(binding, "child");
            facts_.add(check_kind::transfer,
                       {canonical_decoded(conversion::field(row, "instanceId")),
                        canonical_inside(conversion::field(child, "kind")),
                        canonical_decoded(conversion::field(child, "key"))},
                       fact_values{}.add(row));
        }
        for (const auto row : canonical_items(set.find("attachments").value_or("[]")))
            attachment(row);
    }

    void attachment(std::string_view row) {
        const canonical_object fields(row);
        fact_values values;
        values.add(without(row, std::array<std::string_view, 1>{"children"}));
        bool moved = false;
        for (const auto child : canonical_items(fields.at("children"))) {
            values.add(without(child, std::array<std::string_view, 2>{"anchor", "sourceDigest"}));
            const canonical_object captured(child);
            const auto* move =
                fields.is_true("retired")
                    ? nullptr
                    : move_of({conversion::field(captured.at("localChild"), "kind"), captured.at("worldId")});
            if (move == nullptr) {
                values.add(captured.find("anchor").value_or("null")).add(captured.at("sourceDigest"));
                continue;
            }
            const canonical_object anchor(captured.at("anchor"));
            const auto is = [&](const surface_page_key& key) {
                return canonical_decoded(anchor.at("surfaceId")) == key.surface_id &&
                       canonical_inside(anchor.at("slotX")) == std::to_string(key.slot_x) &&
                       canonical_inside(anchor.at("slotZ")) == std::to_string(key.slot_z);
            };
            const auto pin = canonical_decoded(captured.at("sourceDigest"));
            values.add(is(side_.converted ? move->to : move->from))
                .add(pin_of(canonical_decoded(captured.at("worldId"))).value_or(pin));
            moved = true;
        }
        facts_.add(check_kind::attachment,
                   {canonical_decoded(fields.at("placementId")), canonical_inside(fields.at("kind")),
                    canonical_decoded(fields.at("resourceId"))},
                   values, moved);
    }

    void intent() {
        const auto text = block(root_.building_intent());
        const canonical_object set(text);
        setting("buildingIntent", without(text, std::array<std::string_view, 6>{"roofLinks", "roofGroups", "lights",
                                                                                "markers", "roofs", "storeys"}));
        list(set, "roofLinks", check_kind::roof_link);
        list(set, "roofGroups", check_kind::roof_group);
        list(set, "lights", check_kind::light);
        list(set, "markers", check_kind::marker);
        list(set, "roofs", check_kind::roof);
        list(set, "storeys", check_kind::storey);
    }

    void transforms() {
        const auto* poses = root_.resource_transforms();
        const auto text = poses == nullptr ? std::string("[]") : block(poses);
        for (const auto row : canonical_items(text)) {
            const canonical_object fields(row);
            const auto kind = fields.at("kind"), owner = fields.at("ownerId");
            const bool moved = move_of({kind, owner}) != nullptr;
            const auto id = canonical_decoded(owner), pin = canonical_decoded(fields.at("sourceDigest"));
            facts_.add(check_kind::transform, {id, canonical_inside(kind)},
                       fact_values{}
                           .add(without(row, std::array<std::string_view, 1>{"sourceDigest"}))
                           .add(moved ? pin_of(id).value_or(pin) : pin),
                       moved);
        }
    }

    void surfaces() {
        const auto text = conversion::typed_member(scope_, root_, "surfaces");
        for (const auto row : canonical_items(text))
            facts_.add(check_kind::surface, {canonical_decoded(conversion::field(row, "id"))},
                       fact_values{}.add(without(row, std::array<std::string_view, 1>{"semanticSha256"})),
                       canonical_object(row).find("semanticSha256").value_or(R"("")") != R"("")");
    }

    void water() {
        const auto text = block(root_.water());
        const canonical_object set(text);
        setting("water", without(text, std::array<std::string_view, 2>{"media", "bodies"}));
        for (const auto row : canonical_items(set.find("media").value_or("[]")))
            facts_.add(check_kind::medium, {canonical_decoded(conversion::field(row, "key"))}, fact_values{}.add(row));
        list(set, "bodies", check_kind::water);
    }

    void plants() {
        const auto* foliage = root_.foliage();
        const auto text = block(foliage);
        setting("foliage", without(text, std::array<std::string_view, 2>{"layers", "packs"}));
        std::size_t order = 0;
        for (const auto row : canonical_items(canonical_object(text).find("layers").value_or("[]"))) {
            const canonical_object fields(row);
            const auto layer = canonical_decoded(fields.at("id"));
            facts_.add(check_kind::plant_layer, {layer},
                       fact_values{}.add(order++).add(
                           without(row, std::array<std::string_view, 3>{"exceptionMasks", "ownerSupports", "chunks"})));
            for (const auto mask : canonical_items(fields.at("exceptionMasks")))
                facts_.add(check_kind::plant_mask, {canonical_decoded(conversion::field(mask, "id")), layer},
                           fact_values{}.add(mask));
            for (const auto owner : canonical_items(fields.at("ownerSupports"))) {
                const canonical_object name(conversion::field(owner, "owner"));
                facts_.add(check_kind::plant_owner,
                           {canonical_decoded(name.at("id")), canonical_inside(name.at("kind")),
                            canonical_inside(name.at("scope")), layer},
                           fact_values{}.add(owner));
            }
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
        facts_.add(check_kind::patch, {data.key.surface_id, patch_name(data.key)},
                   fact_values{}.add(digest_text(value_of(surface_patch_digest(patch_storage::retain_view(ground))))));
        for (const auto& record : data.records) {
            const auto move = side_.moves.find(record.id);
            const bool moved = move != side_.moves.end();
            const auto anchor = moved && !side_.converted ? move->second.to.view() : data.key;
            facts_.add(check_kind::record, {record.id},
                       fact_values{}.add(digest_text(value_of(surface_record_digest(anchor, record)))), moved);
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

    [[nodiscard]] const outline_move* move_of(const conversion::named& row) const {
        if (side_.moves.empty() || row.kind != R"("Record")")
            return nullptr;
        const auto found = side_.moves.find(canonical_decoded(row.name));
        return found == side_.moves.end() ? nullptr : &found->second;
    }

    fact_list& facts_;
    const map_expansion_input& input_;
    const map_root& root_;
    const fact_side& side_;
    const fp::FpScope& scope_;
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
