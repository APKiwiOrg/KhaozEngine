#include "effective_children.hpp"
#include "prefab_implicit_children.hpp"

#include "effective_attachments.hpp"
#include "map_tile_content.hpp"
#include "map_write.hpp"
#include "prefab_digest.hpp"
#include "prefab_document_values.hpp"
#include "prefab_reconcile.hpp"
#include "prefab_reference_edit.hpp"
#include "prefab_slots.hpp"
#include "resource_pose.hpp"
#include "root_surfaces.hpp"
#include "support_children.hpp"
#include "verified_assets.hpp"

#include "common/fp_scope.hpp"

#include <map>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using key_pair = std::pair<std::string_view, std::string_view>;
using reason = refusal_reason;
using prefab_document::child_pair;
using prefab_document::reconciled_prefab;
constexpr prefab_transform identity_pose{{0, 0, 0}, 0, 1};

template <typename T, typename... Other> T admitted(std::variant<T, refusal, Other...> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<T>(std::move(result));
}

effective_transform frame(prefab_transform pose) noexcept {
    return {pose.position.x, pose.position.y, pose.position.z, pose.yaw_radians, pose.scale};
}

prefab_transform authored_pose(const prefab_placement& value) noexcept {
    return {{value.x, value.y.value_or(0), value.z}, value.yaw, value.scale};
}

struct binding_table {
    std::map<key_pair, const prefab_binding*> rows;
    bool standalone = false;

    static std::optional<std::string_view> lookup(const void* context, prefab_child_key key) noexcept {
        const auto& table = *static_cast<const binding_table*>(context);
        if (table.standalone)
            return key.key;
        const auto row = table.rows.find(child_pair(key));
        return row == table.rows.end() ? std::nullopt : std::optional(row->second->world_id);
    }

    [[nodiscard]] std::string_view id(prefab_child_key key) const {
        const auto value = lookup(this, key);
        if (!value || blank(*value)) {
            auto error = refusal(value ? reason::schema_value_required : reason::reference_missing);
            prefab_document::child_entity(error, key).subject_kind("prefab binding");
            if (value)
                error.world_id(*value).field_path("$.bindings.worldId");
            reject(error);
        }
        return *value;
    }

    [[nodiscard]] prefab_reference reference(prefab_reference value) const {
        return {"World", value.kind, value.scope == "World" ? value.id : id({value.kind, value.id})};
    }
};

struct child_definition {
    const prefab_child* child;
    const prefab_child* implicit_owner = nullptr;
    const support_payload* support = nullptr;
    const prefab_local_materialization* capture = nullptr;
    const prefab_local_materialized_child* captured_child = nullptr;
    std::string_view digest;
    std::unique_ptr<const prefab_child> owned{};
};

struct definition_layout {
    prefab_remap_storage memory;
    std::shared_ptr<const reconciled_prefab> reconciled;
    std::vector<child_definition> children;
    std::vector<std::shared_ptr<const prefab_child_product>> split;
    std::map<key_pair, std::size_t> positions;
    std::map<std::string_view, const prefab_local_materialization*> frames;

    void append(child_definition item) {
        const auto key = item.child->key;
        if (!positions.try_emplace(child_pair(key), children.size()).second) {
            auto error = refusal(reason::identity_duplicate).subject_kind("implicit child");
            reject(prefab_document::child_entity(error, key));
        }
        children.push_back(std::move(item));
    }
};

struct effective_projection {
    const child_definition* definition;
    const binding_table* bindings;
    const prefab_instance* instance;
};

using suppression_key = std::tuple<std::string_view, std::string_view, std::string_view>;
using suppressions = std::set<suppression_key>;

bool same_asset_order(const prefab_asset& authored, const prefab_asset& checked) {
    const auto child_key = [](const prefab_child& row) { return child_pair(row.key); };
    const auto reference = [](const prefab_reference& row) { return std::tuple(row.scope, row.kind, row.id); };
    return std::ranges::equal(authored.children, checked.children, {}, child_key, child_key) &&
           std::ranges::equal(authored.roofs, checked.roofs, {}, reference, reference) &&
           std::ranges::equal(authored.materialized_attachments, checked.materialized_attachments,
                              [&](const auto& left, const auto& right) {
                                  const auto edge = [](const auto& row) {
                                      return std::tuple(row.placement.id, row.kind, row.resource_id);
                                  };
                                  const auto child = [&](const auto& row) { return reference(row.child); };
                                  return edge(left) == edge(right) &&
                                         std::ranges::equal(left.children, right.children, {}, child, child);
                              });
}

[[noreturn]] void missing_leaf(const verified_assets& assets, std::string_view resource, bool support) {
    reject(typed_attachment_refusal(assets.graph(), resource,
                                    support ? asset_resource_kind::surface : asset_resource_kind::light));
}

} // namespace

struct effective_layout_cache {
    std::shared_ptr<const verified_assets> assets;
    std::map<const prefab_asset*, std::shared_ptr<const definition_layout>> definitions;
};

struct effective_roof_capture {
    struct instance_rows {
        std::shared_ptr<const reconciled_prefab> layout;
        std::shared_ptr<const binding_table> bindings;
    };

    std::shared_ptr<const void> selection;
    std::span<const prefab_reference> authored;
    std::vector<instance_rows> instances;
    std::size_t count = 0;
};

std::size_t captured_roof_count(const effective_roof_capture& capture) noexcept { return capture.count; }

std::uint64_t roof_capture_workspace(const effective_roof_capture& capture) noexcept {
    std::uint64_t bytes = 128;
    for (const auto& instance : capture.instances)
        bytes += 96U + 448U * instance.layout->effective.children.size() + 96U * instance.bindings->rows.size();
    return bytes;
}

std::vector<prefab_reference> materialize_effective_roofs(const effective_roof_capture& capture) {
    std::vector<prefab_reference> result;
    result.reserve(capture.count);
    result.insert(result.end(), capture.authored.begin(), capture.authored.end());
    for (const auto& instance : capture.instances)
        for (const auto& roof : instance.layout->effective.roofs)
            if (roof.scope == "World" || !instance.layout->removed.contains({roof.kind, roof.id}))
                result.push_back(instance.bindings->reference(roof));
    return result;
}

struct effective_geometry_payloads {
    std::shared_ptr<const map_root> root;
    std::shared_ptr<const verified_assets> assets;
    std::shared_ptr<const void> authored_geometry;
    prefab_remap_storage memory;
    std::vector<std::shared_ptr<const prefab_child_product>> supports;
    std::vector<std::vector<prefab_child>> rows;
};

std::uint64_t retained_geometry_bytes(const effective_geometry_payloads& payloads) noexcept {
    auto bytes = payloads.memory.retained_bytes() +
                 sizeof(std::shared_ptr<const prefab_child_product>) * payloads.supports.capacity() +
                 sizeof(std::vector<prefab_child>) * payloads.rows.capacity();
    for (const auto& support : payloads.supports)
        bytes += support->retained_bytes();
    for (const auto& row : payloads.rows)
        bytes += retained_children_bytes(row);
    return bytes;
}

struct effective_enumeration_storage {
    explicit effective_enumeration_storage(std::shared_ptr<effective_geometry_payloads> kept)
        : geometry(std::move(kept)) {}

    std::shared_ptr<effective_geometry_payloads> geometry;
    prefab_remap_storage construction;
    std::set<const prefab_child_product*> retained_supports;
    std::vector<std::unique_ptr<definition_layout>> layouts;
    std::vector<std::shared_ptr<const definition_layout>> shared_layouts;
    std::vector<prefab_child> standalone;
    std::vector<std::vector<prefab_child>> world;
};

namespace {

class enumeration {
  public:
    enumeration(const fp::FpScope& scope, effective_enumeration& output, effective_enumeration_storage& memory,
                effective_roof_capture& roofs)
        : scope_(scope), output_(output), storage_(memory), assets_(*output.assets), roofs_(roofs),
          parts_(scope, digest_buffer_, member_order::written, output.digest_prefix) {
        output_.digest_prefix = digest_stream({"kemap/effective-resources/1\0", 28});
        storage_.geometry->memory.borrow_geometry = true;
        storage_.construction.borrow_geometry = true;
    }

    void seed(const effective_enumeration_options& options) {
        parts_.array([&] { enumerate(options); });
        parts_.flush();
        storage_.geometry->memory.seal();
    }

  private:
    void part(std::string_view value) {
        parts_.text(value);
        parts_.flush();
    }

    void enumerate(const effective_enumeration_options& options) {
        observer_ = options.metadata_observer;
        if (options.shared_layouts && options.shared_layouts->assets == output_.assets)
            shared_layouts_ = options.shared_layouts.get();
        if (options.checked_bases && options.checked_bases->assets == output_.assets)
            checked_bases_ = options.checked_bases.get();
        const auto& authored = output_.authored;
        if (!authored.transforms || !authored.roofs || !authored.attachments || !authored.instances)
            reject(refusal(reason::prefab_state_unreadable));
        output_.transforms.reserve(authored.transforms->size());
        for (const auto& row : *authored.transforms)
            add_transform({own(row.kind), own(row.owner_id)}, row.pose, own(row.source_digest));
        roofs_.selection = authored.backing;
        roofs_.authored = *authored.roofs;
        roofs_.count = roofs_.authored.size();
        part("kemap/effective-resources/1");
        part("2");
        part(assets_.graph().hash());
        part(options.root_digest);
        if (options.native_source) {
            part(options.native_source->root_sha256);
            part(options.native_source->snapshot_id);
        }
        read_placements(authored.placements);
        if (!output_.metadata_only)
            check_effective_attachments(*output_.root, authored);
        const auto instances = static_cast<std::size_t>(std::ranges::count_if(
            *authored.instances, [](const prefab_instance& instance) { return !instance.removed; }));
        roofs_.instances.reserve(instances);
        storage_.layouts.reserve(instances + 1);
        if (!output_.metadata_only) {
            storage_.world.reserve(instances + 1);
            storage_.geometry->rows.reserve(instances + 1);
        }
        auto& standalone = *storage_.layouts.emplace_back(std::make_unique<definition_layout>());
        standalone.children.reserve(storage_.standalone.size());
        suppressions suppressed;
        for (const auto& row : *authored.attachments) {
            suppressed.emplace(row.placement_id, row.kind, row.resource_id);
            if (!row.retired)
                retained_attachment(row);
        }
        for (const auto& row : storage_.standalone)
            standalone.append({&row, nullptr, nullptr, nullptr, nullptr, {}});
        append_implicit(standalone, suppressed, true);
        binding_table standalone_bindings;
        standalone_bindings.standalone = true;
        emit_layout(standalone, standalone_bindings, nullptr);

        for (const auto& instance : *authored.instances)
            if (!instance.removed)
                expand(instance);
        resolve_world_lights();
        if (observer_)
            observe(*observer_);
    }

    std::string_view own(std::string_view value) { return storage_.geometry->memory.own(value); }

    effective_transform compose(const effective_transform& parent, const effective_transform& local) const {
        return admitted(compose_pose(scope_, parent, local));
    }

    void add_transform(prefab_child_key key, effective_transform pose, std::string_view pin = {}) {
        if (!transforms_.try_emplace(child_pair(key), output_.transforms.size()).second)
            reject(refusal(reason::prefab_state_unreadable));
        output_.transforms.push_back({key.kind, key.key, pose, pin});
    }

    void own_child(prefab_child_key key, std::string_view placement) {
        const auto [where, inserted] = owners_.try_emplace(child_pair(key), output_.owners.size());
        if (inserted)
            output_.owners.push_back({key, placement});
        else
            output_.owners[where->second].placement = placement;
    }

    void retain_placement(prefab_placement value) {
        const auto text = [&](std::optional<std::string_view>& part) {
            if (part)
                part = own(*part);
        };
        value.id = own(value.id);
        value.kind = own(value.kind);
        text(value.asset_id);
        text(value.display_name);
        for (auto& tag : value.tags)
            tag = own(tag);
        if (value.support_binding) {
            auto& binding = *value.support_binding;
            binding.kind = own(binding.kind);
            text(binding.surface_id);
            text(binding.space_id);
        }
        if (!standalone_numbers_.try_emplace(value.id, value.numeric_id).second)
            reject(refusal(reason::identity_duplicate).placement_id(value.id));
        value.numeric_id.reset();
        output_.standalone_ids.push_back(value.id);
        prefab_child row{{"Placement", value.id}, std::move(value), identity_pose, {}, "Placement"};
        row.references = remapped_prefab_slots(row, storage_.construction, true);
        storage_.standalone.push_back(std::move(row));
    }

    void read_placements(const std::optional<std::span<const prefab_placement>>& override_rows) {
        if (override_rows) {
            storage_.standalone.reserve(override_rows->size());
            for (const auto& value : *override_rows)
                retain_placement(value);
            return;
        }
        const auto lists = admitted(read_map_document_lists(*output_.root));
        if (!lists.placements)
            reject(refusal(reason::prefab_state_unreadable));
        storage_.standalone.reserve(lists.placements->size());
        for (const auto& row : *lists.placements) {
            if (!row)
                reject(refusal(reason::prefab_state_unreadable));
            retain_placement(effective_placement(lists, *row));
        }
    }

    void retained_attachment(const prefab_attachment_transfer& row) {
        auto& text = storage_.construction;
        prefab_attachment_transfer kept{text.own(row.placement_id),
                                        text.own(row.resource_id),
                                        text.own(row.resource_sha256),
                                        text.own(row.kind),
                                        {},
                                        false};
        kept.children.reserve(row.children.size());
        for (const auto& child : row.children) {
            auto retained = child;
            retained.local_child = {text.own(child.local_child.kind), text.own(child.local_child.key)};
            retained.world_id = text.own(child.world_id);
            retained.source_digest = text.own(child.source_digest);
            if (retained.anchor)
                retained.anchor->surface_id = text.own(retained.anchor->surface_id);
            own_child({retained.local_child.kind, retained.world_id}, kept.placement_id);
            kept.children.push_back(retained);
        }
        output_.attachments.push_back(std::move(kept));
    }

    void append_implicit(definition_layout& layout, const suppressions& suppressed, bool opaque) {
        std::vector<const prefab_child*> placements;
        placements.reserve(layout.children.size());
        for (const auto& row : layout.children)
            if (std::holds_alternative<prefab_placement>(row.child->value))
                placements.push_back(row.child);
        std::ranges::sort(placements, ordinal_less{}, [](const auto* row) { return row->key.key; });
        for (const bool support : {true, false})
            for (const auto* owner : placements) {
                const auto id = std::get<prefab_placement>(owner->value).asset_id.value_or(std::string_view{});
                const auto* asset = assets_.graph().find_asset(id);
                if (!asset)
                    reject(refusal(reason::reference_missing).asset_id(id).subject_kind("asset"));
                const auto& resources = support ? asset->support_resource_ids : asset->light_resource_ids;
                for (const auto& resource : resources) {
                    if (suppressed.contains({owner->key.key, support ? "Support" : "Light", resource}))
                        continue;
                    if (support) {
                        if (const auto* leaf = assets_.find_support(resource)) {
                            auto split = admitted(split_borrowed_support_children(owner->key.key, resource, *leaf));
                            for (const auto& child : split->children())
                                layout.append({&child, owner, leaf, nullptr, nullptr, {}});
                            layout.split.push_back(std::move(split));
                        } else if (!opaque)
                            missing_leaf(assets_, resource, true);
                    } else if (const auto* leaf = assets_.find_light(resource)) {
                        const auto key = layout.memory.own(
                            std::string(owner->key.key).append("/").append(resource).append("/").append(leaf->id));
                        auto light = *leaf;
                        light.id = key;
                        if (light.owner)
                            light.owner = prefab_reference{"Local", "Placement", owner->key.key};
                        auto child = std::make_unique<const prefab_child>(
                            prefab_child{{"Light", key}, light, identity_pose, {}, "Light"});
                        const auto* value = child.get();
                        layout.append({value, owner, nullptr, nullptr, nullptr, {}, std::move(child)});
                    } else if (!opaque) {
                        missing_leaf(assets_, resource, false);
                    }
                }
            }
    }

    const definition_layout& layout(const prefab_asset& source, std::span<const prefab_override> overrides) {
        if (overrides.empty() && shared_layouts_) {
            auto found = shared_layouts_->definitions.find(&source);
            if (found == shared_layouts_->definitions.end()) {
                auto draft = std::make_shared<definition_layout>();
                build_layout(*draft, source, overrides);
                found = shared_layouts_->definitions.emplace(&source, std::move(draft)).first;
            }
            return *storage_.shared_layouts.emplace_back(found->second);
        }
        const auto found = bases_.find(&source);
        if (overrides.empty() && found != bases_.end())
            return *found->second;
        auto& draft = *storage_.layouts.emplace_back(std::make_unique<definition_layout>());
        build_layout(draft, source, overrides);
        if (overrides.empty())
            bases_.emplace(&source, &draft);
        return draft;
    }

    const prefab_definition_facts& facts_for(const prefab_asset& source) {
        if (checked_bases_) {
            const auto found = checked_bases_->facts.find(&source);
            if (found != checked_bases_->facts.end())
                return *found->second;
        }
        const auto found = definition_facts_.find(&source);
        if (found != definition_facts_.end())
            return found->second;
        return definition_facts_.try_emplace(&source, capture_prefab_definition(source)).first->second;
    }

    void build_layout(definition_layout& draft, const prefab_asset& source,
                      std::span<const prefab_override> overrides) {
        if (overrides.empty() && checked_bases_ != nullptr) {
            const auto checked = checked_bases_->definitions.find(&source);
            if (checked != checked_bases_->definitions.end() && same_asset_order(source, checked->second->effective))
                draft.reconciled = checked->second;
        }
        if (!draft.reconciled) {
            if (overrides.empty()) {
                draft.reconciled = std::make_shared<const reconciled_prefab>(
                    prefab_document::reconcile(prefab_document::borrow_prefab(source), overrides));
            } else {
                const auto reuse = reuse_prefab_children(source, overrides, facts_for(source));
                draft.reconciled = std::make_shared<const reconciled_prefab>(
                    prefab_document::reconcile(prefab_document::borrow_prefab(source), overrides, &reuse));
            }
        }
        const auto& reconciled = *draft.reconciled;
        const auto& effective = reconciled.effective;
        draft.children.reserve(effective.children.size());
        for (const auto& child : effective.children) {
            if (reconciled.removed.contains(child_pair(child.key)))
                continue;
            const auto digest = reconciled.effective_digests.find(child_pair(child.key));
            draft.append({&child, nullptr, nullptr, nullptr, nullptr, digest->second});
        }
        std::vector<prefab_implicit_placement> placements;
        for (const auto& row : draft.children)
            if (const auto* placement = std::get_if<prefab_placement>(&row.child->value))
                placements.push_back({row.child->key.key, placement->asset_id.value_or(std::string_view{})});
        (void)require_implicit_children(assets_, placements, effective.materialized_attachments, source.id,
                                        prefab_wire::limits{}.children);
        suppressions suppressed;
        for (const auto& row : effective.materialized_attachments) {
            suppressed.emplace(row.placement.id, row.kind, row.resource_id);
            draft.frames.try_emplace(row.placement.id, &row);
            for (const auto& child : row.children) {
                const auto found_child = draft.positions.find({child.child.kind, child.child.id});
                if (found_child != draft.positions.end()) {
                    auto& definition = draft.children[found_child->second];
                    definition.capture = &row;
                    definition.captured_child = &child;
                }
            }
        }
        append_implicit(draft, suppressed, false);
        for (auto& row : draft.children)
            if (row.implicit_owner) {
                auto origin = prefab_document::borrow_prefab_child(*row.child);
                origin.local_transform = authored_pose(std::get<prefab_placement>(row.implicit_owner->value));
                row.digest = draft.memory.own(take_prefab_digest(prefab_child_digest(origin)));
            }
    }

    const prefab_child& placement(const definition_layout& layout, std::string_view id) const {
        const auto found = layout.positions.find({"Placement", id});
        if (found == layout.positions.end())
            reject(refusal(reason::prefab_state_unreadable));
        return *layout.children[found->second].child;
    }

    effective_transform placement_frame(const prefab_child& child, effective_transform parent) const {
        return compose(compose(parent, frame(child.local_transform)),
                       frame(authored_pose(std::get<prefab_placement>(child.value))));
    }

    prefab_child materialize(prefab_remap_storage& memory, const child_definition& row, const binding_table& bindings,
                             const prefab_instance* instance, remapped_slots slots) {
        auto value = remap_effective_child(memory, *row.child, {&bindings, binding_table::lookup},
                                           instance ? instance->parent_space : std::nullopt, slots);
        value.key = {memory.own(row.child->key.kind), memory.own(bindings.id(row.child->key))};
        if (row.implicit_owner)
            value.local_transform = authored_pose(std::get<prefab_placement>(row.implicit_owner->value));
        return value;
    }

    prefab_child world_child(prefab_remap_storage& memory, const child_definition& definition,
                             const binding_table& bindings, const prefab_instance* instance,
                             const effective_child& result, remapped_slots slots) {
        auto world = materialize(memory, definition, bindings, instance, slots);
        if (auto* value = std::get_if<prefab_placement>(&world.value))
            value->numeric_id = result.numeric_id;
        if (auto* record = std::get_if<prefab_record_child>(&world.value); record && instance) {
            if (const auto* raw = row_record(record); raw && std::holds_alternative<prism_domain>(raw->value)) {
                auto prism = *raw;
                std::get<prism_domain>(prism.value).instance_id = result.instance;
                record->envelope = retain_remapped_record(prism);
            }
        }
        return world;
    }

    void observe(const effective_metadata_observer& observer) {
        for (std::size_t index = 0; index < projections_.size(); ++index) {
            const auto& row = projections_[index];
            const auto& result = output_.children[index];
            prefab_remap_storage scratch;
            scratch.borrow_geometry = true;
            const auto world =
                world_child(scratch, *row.definition, *row.bindings, row.instance, result, remapped_slots::listed);
            if (auto error = observer.visit(observer.context, result, world))
                reject(*error);
        }
    }

    void capture(const definition_layout& draft, const binding_table& bindings, const prefab_instance& instance) {
        auto& text = storage_.construction;
        const auto& reconciled = *draft.reconciled;
        for (const auto& row : reconciled.effective.materialized_attachments) {
            if (reconciled.removed.contains({"Placement", row.placement.id}))
                continue;
            prefab_attachment_transfer transfer{text.own(bindings.id({"Placement", row.placement.id})),
                                                row.resource_id,
                                                row.resource_sha256,
                                                row.kind,
                                                {},
                                                false};
            const auto owner = compose(frame(instance.transform), row.placement_frame);
            transfer.children.reserve(row.children.size());
            for (const auto& child : row.children) {
                const auto found = draft.positions.find({child.child.kind, child.child.id});
                if (found == draft.positions.end())
                    continue;
                const auto& definition = draft.children[found->second];
                prefab_remap_storage scratch;
                scratch.borrow_geometry = true;
                auto world = materialize(scratch, definition, bindings, &instance, remapped_slots::listed);
                std::optional<patch_key_view> anchor;
                if (const auto* record = std::get_if<prefab_record_child>(&definition.child->value)) {
                    auto key = record->anchor;
                    key.surface_id = text.own(bindings.id({"Surface", key.surface_id}));
                    anchor = key;
                }
                const auto digest = take_prefab_digest(prefab_child_digest(world));
                const auto pin =
                    take_prefab_digest(effective_world_frame_digest(digest, compose(owner, child.owner_local_pose)));
                transfer.children.push_back(
                    {definition.child->key, text.own(world.key.key), anchor, child.owner_local_pose, text.own(pin)});
            }
            output_.attachments.push_back(std::move(transfer));
        }
    }

    void expand(const prefab_instance& instance) {
        const auto* source = assets_.find_prefab(instance.resource_id);
        if (!source)
            reject(refusal(reason::asset_payload_not_captured)
                       .resource_id(instance.resource_id)
                       .expected_resource_kind(static_cast<std::uint8_t>(asset_resource_kind::prefab)));
        auto& draft = layout(*source, instance.overrides);
        binding_table bindings;
        for (const auto& binding : instance.bindings.entries)
            if (!binding.removed)
                bindings.rows.try_emplace(child_pair(binding.child), &binding);
        capture(draft, bindings, instance);
        const auto& reconciled = *draft.reconciled;
        std::shared_ptr<const binding_table> pinned;
        const auto* retained = &bindings;
        if (observer_ || !reconciled.effective.roofs.empty()) {
            pinned = std::make_shared<const binding_table>(std::move(bindings));
            retained = pinned.get();
        }
        if (observer_)
            observed_bindings_.push_back(pinned);
        emit_layout(draft, *retained, &instance);
        const auto initial_roof_count = roofs_.count;
        for (const auto& roof : reconciled.effective.roofs) {
            if (roof.scope != "World" && reconciled.removed.contains({roof.kind, roof.id}))
                continue;
            const auto world = retained->reference(roof);
            ++roofs_.count;
            part(take_prefab_digest(effective_roof_digest(world)));
        }
        if (roofs_.count != initial_roof_count)
            roofs_.instances.push_back({draft.reconciled, std::move(pinned)});
    }

    void references(effective_child& result, const prefab_child& child, const binding_table& bindings,
                    std::optional<record_ref> parent) {
        const auto& slots = child.references;
        std::size_t annotations = 0;
        const auto* lamp = std::get_if<prefab_light>(&child.value);
        const auto* roof = std::get_if<prefab_roof_link>(&child.value);
        const auto* group = std::get_if<prefab_roof_group>(&child.value);
        if (lamp && lamp->owner)
            annotations = 1;
        if (roof)
            annotations = 1 + roof->rooms.size() + roof->groups.size();
        if (group)
            annotations = group->rooms.size();
        auto refs = storage_.construction.allocate<prefab_reference>(slots.size() + annotations);
        for (std::size_t i = 0; i < slots.size(); ++i) {
            const auto& slot = slots[i];
            auto target = slot.target;
            if (target.scope == "Local" && target.id == prefab_parent_id) {
                if (!parent)
                    reject(refusal(reason::authored_value_required)
                               .field_path("$.parentSpace")
                               .reference_path(slot.path)
                               .child_kind(target.kind)
                               .entity_id(target.id));
                target = {"World", target.kind, target.kind == "Surface" ? parent->anchor.surface_id : parent->id};
            }
            refs[i] = bindings.reference(target);
            refs[i].id = storage_.construction.own(refs[i].id);
        }
        std::size_t next = slots.size();
        const auto add = [&](prefab_reference value) {
            refs[next] = bindings.reference(value);
            refs[next].id = storage_.construction.own(refs[next].id);
            ++next;
        };
        if (lamp && lamp->owner)
            add(*lamp->owner);
        if (roof) {
            add(roof->roof);
            for (const auto& room : roof->rooms)
                add(room);
            for (const auto& item : roof->groups)
                add(item);
        }
        if (group)
            for (const auto& room : group->rooms)
                add(room);
        result.dependencies = refs;
        if (const auto* record = std::get_if<prefab_record_child>(&child.value)) {
            auto anchor = record->anchor;
            for (std::size_t i = 0; i < slots.size(); ++i)
                if (slots[i].path == "/anchor/surfaceId") {
                    anchor.surface_id = refs[i].id;
                    break;
                }
            result.anchor = anchor;
            if (row_record(record))
                result.support_record = row_record(record);
        }
        if (const auto* surface = std::get_if<prefab_surface_child>(&child.value))
            result.support_surface = &surface->surface;
    }

    static const topology_record* row_record(const prefab_record_child* record) noexcept {
        const auto rows = record->envelope.data().records;
        return rows.empty() ? nullptr : &rows.front();
    }

    static bool keeps_geometry(const prefab_child& child) noexcept {
        const auto& value = child.value;
        return std::holds_alternative<prefab_surface_child>(value) ||
               std::holds_alternative<prefab_record_child>(value) ||
               std::holds_alternative<prefab_medium_child>(value) || std::holds_alternative<prefab_water_child>(value);
    }

    void emit_layout(const definition_layout& layout, const binding_table& bindings, const prefab_instance* instance) {
        std::vector<prefab_child> no_payload;
        auto& construction = output_.metadata_only ? no_payload : storage_.world.emplace_back();
        const auto count = output_.metadata_only
                               ? std::size_t{}
                               : static_cast<std::size_t>(std::ranges::count_if(
                                     layout.children, [](const auto& row) { return keeps_geometry(*row.child); }));
        auto& geometry = count != 0 ? storage_.geometry->rows.emplace_back() : no_payload;
        if (!output_.metadata_only) {
            construction.reserve(layout.children.size() - count);
            geometry.reserve(count);
            for (const auto& support : layout.split)
                if (storage_.retained_supports.insert(support.get()).second)
                    storage_.geometry->supports.push_back(support);
        }
        for (const auto& row : layout.children)
            emit(row, layout, bindings, instance, keeps_geometry(*row.child) ? geometry : construction);
    }

    void emit(const child_definition& row, const definition_layout& layout, const binding_table& bindings,
              const prefab_instance* instance, std::vector<prefab_child>& payloads) {
        const auto& child = *row.child;
        const auto key = prefab_child_key{child.key.kind, own(bindings.id(child.key))};
        effective_child result{};
        result.key = key;
        result.definition = &child;
        result.support = row.support;
        result.light = std::get_if<prefab_light>(&child.value);
        references(result, child, bindings, instance ? instance->parent_space : std::nullopt);
        if (instance)
            result.instance = own(instance->id);
        const auto parent = instance ? frame(instance->transform) : frame(identity_pose);
        const auto* placed = std::get_if<prefab_placement>(&child.value);
        const auto pending_world_light =
            instance && !row.capture && result.light && result.light->owner && result.light->owner->scope == "World";
        const auto previous = transforms_.find(child_pair(key));
        if (!instance && previous != transforms_.end()) {
            result.pose = output_.transforms[previous->second].pose;
        } else {
            if (row.capture) {
                result.pose =
                    compose(compose(parent, row.capture->placement_frame), row.captured_child->owner_local_pose);
                own_child(key, own(bindings.id({"Placement", row.capture->placement.id})));
            } else if (placed) {
                const auto captured = layout.frames.find(child.key.key);
                result.pose = captured == layout.frames.end() ? placement_frame(child, parent)
                                                              : compose(parent, captured->second->placement_frame);
            } else if (row.implicit_owner) {
                const auto owner = own(bindings.id(row.implicit_owner->key));
                result.pose = instance ? placement_frame(*row.implicit_owner, parent)
                                       : output_.transforms[transforms_.at({"Placement", owner})].pose;
                own_child(key, owner);
            } else if (instance && result.light && result.light->owner && result.light->owner->scope == "Local") {
                const auto& owner = placement(layout, result.light->owner->id);
                result.pose = compose(placement_frame(owner, parent), frame(child.local_transform));
            } else {
                result.pose = compose(parent, frame(child.local_transform));
            }
            if (!row.capture && !row.implicit_owner && result.light && result.light->owner &&
                result.light->owner->kind == "Placement")
                own_child(key, own(bindings.reference(*result.light->owner).id));
            add_transform(key, result.pose);
        }
        if (const auto owner = owners_.find(child_pair(key)); owner != owners_.end())
            result.placement_owner = output_.owners[owner->second].placement;
        if (pending_world_light) {
            if (!result.placement_owner)
                reject(refusal(reason::prefab_state_unreadable));
            output_.light_frames.push_back({key.key, *result.placement_owner, child.local_transform});
            pending_lights_.push_back(output_.children.size());
        }
        if (placed) {
            result.asset_id = placed->asset_id;
            result.missing_height = !placed->y;
            result.numeric_id =
                instance ? bindings.rows.at(child_pair(child.key))->numeric_id : standalone_numbers_.at(key.key);
        }
        if (result.instance && key.kind == "Storey")
            output_.storey_owners.push_back({key.key, *result.instance});
        if (!output_.metadata_only)
            result.payload = &payloads.emplace_back(
                world_child(storage_.geometry->memory, row, bindings, instance, result, remapped_slots::left_out));
        if (observer_)
            projections_.push_back({&row, &bindings, instance});
        output_.children.push_back(result);
        if (instance)
            part(row.digest);
    }

    void resolve_world_lights() {
        for (const auto position : pending_lights_) {
            auto& row = output_.children[position];
            const auto owner = transforms_.find({"Placement", row.placement_owner.value_or(std::string_view{})});
            if (owner == transforms_.end()) {
                if (output_.metadata_only)
                    continue;
                reject(refusal(reason::prefab_effective_light_owner_missing)
                           .placement_id(row.placement_owner.value_or(std::string_view{}))
                           .world_id(row.key.key)
                           .child_kind("Light"));
            }
            row.pose = compose(output_.transforms[owner->second].pose, frame(row.definition->local_transform));
            output_.transforms[transforms_.at(child_pair(row.key))].pose = row.pose;
        }
    }

    const fp::FpScope& scope_;
    effective_enumeration& output_;
    effective_enumeration_storage& storage_;
    const verified_assets& assets_;
    effective_roof_capture& roofs_;
    std::string digest_buffer_{R"({"parts":)"};
    form_writer parts_;
    std::map<key_pair, std::size_t> transforms_;
    std::map<key_pair, std::size_t> owners_;
    std::map<std::string_view, std::optional<std::int64_t>> standalone_numbers_;
    std::map<const prefab_asset*, definition_layout*> bases_;
    const prefab_document::prefab_base_cache* checked_bases_ = nullptr;
    std::map<const prefab_asset*, prefab_definition_facts> definition_facts_;
    effective_layout_cache* shared_layouts_ = nullptr;
    std::vector<std::size_t> pending_lights_;
    std::optional<effective_metadata_observer> observer_;
    std::vector<std::shared_ptr<const binding_table>> observed_bindings_;
    std::vector<effective_projection> projections_;
};

} // namespace

std::variant<std::shared_ptr<effective_layout_cache>, refusal>
make_effective_layout_cache(std::shared_ptr<const verified_assets> assets) noexcept {
    try {
        auto result = std::make_shared<effective_layout_cache>();
        result->assets = std::move(assets);
        return result;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    }
}

effective_enumeration_result enumerate_effective_children(std::shared_ptr<const map_root> root,
                                                          std::shared_ptr<const verified_assets> assets,
                                                          const effective_enumeration_options& options) noexcept {
    try {
        if (!assets || (!root && (!options.metadata_only || !options.authored.placements)))
            return refusal(reason::prefab_state_unreadable);
        const fp::FpScope scope;
        auto output = std::make_shared<effective_enumeration>();
        output->root = std::move(root);
        output->assets = std::move(assets);
        output->metadata_only = options.metadata_only;
        output->authored = output->root ? effective_root_defaults(*output->root, options.authored) : options.authored;
        auto kept = std::make_shared<effective_geometry_payloads>();
        kept->root = output->root;
        kept->assets = output->assets;
        const auto& geometry = output->authored.geometry;
        if (geometry.backing)
            kept->authored_geometry = geometry.backing;
        else if (geometry.selected_surfaces || geometry.surfaces || geometry.patches)
            kept->authored_geometry = output->authored.backing;
        auto storage = std::make_shared<effective_enumeration_storage>(kept);
        output->payloads = std::move(kept);
        auto roofs = std::make_shared<effective_roof_capture>();
        enumeration(scope, *output, *storage, *roofs).seed(options);
        output->roofs = std::move(roofs);
        output->backing = std::move(storage);
        return std::shared_ptr<const effective_enumeration>(std::move(output));
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (prefab_document::collected_refusal& error) {
        return std::move(error.detail.first);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::out_of_range&) {
        return refusal(reason::prefab_state_unreadable);
    } catch (const std::bad_variant_access&) {
        return refusal(reason::prefab_state_unreadable);
    }
}

} // namespace khaoz::worlddata::map
