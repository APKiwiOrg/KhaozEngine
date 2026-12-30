#include "prefab_reconcile.hpp"
#include "prefab_pose.hpp"
#include "prefab_reuse.hpp"

#include "patch_storage.hpp"
#include "prefab_asset_rules.hpp"
#include "prefab_digest.hpp"
#include "prefab_document_values.hpp"
#include "water_block.hpp"

#include <array>
#include <type_traits>

namespace khaoz::worlddata::map::prefab_document {
namespace {

using child_positions = std::map<definition_id, std::size_t>;

constexpr auto reference_key = [](const prefab_reference& row) { return std::array{row.scope, row.kind, row.id}; };
constexpr auto capture_key = [](const auto& row) { return std::array{row.child.kind, row.child.id}; };
constexpr auto materialization_key = [](const auto& row) {
    return std::array{row.placement.id, row.kind, row.resource_id};
};

template <typename Rows, typename Key> void order(Rows& rows, Key key) {
    std::ranges::sort(rows, [&](const auto& left, const auto& right) {
        const auto a = key(left);
        const auto b = key(right);
        return std::ranges::lexicographical_compare(a, b, ordinal_less{});
    });
}

prefab_child retain_child(const prefab_child& source) {
    auto value = std::visit(
        []<typename T>(const T& row) -> prefab_child_value {
            if constexpr (std::is_same_v<T, prefab_surface_child>) {
                prefab_surface_child output{row.surface, {}};
                output.patches.reserve(row.patches.size());
                for (const auto& patch : row.patches)
                    output.patches.push_back(patch_storage::retain_view(patch.data()));
                return output;
            } else if constexpr (std::is_same_v<T, prefab_record_child>) {
                return prefab_record_child{patch_storage::retain_view(row.envelope.data()), row.anchor};
            } else if constexpr (std::is_same_v<T, prefab_medium_child> || std::is_same_v<T, prefab_water_child>) {
                const auto& water = static_cast<const water_block&>(*row.water);
                return T{water_block::retain_views(water.media(), water.bodies())};
            } else {
                return row;
            }
        },
        source.value);
    return {source.key, std::move(value), source.local_transform, source.references, source.payload_kind};
}

child_positions positions(const prefab_asset& asset) {
    child_positions result;
    for (std::size_t i = 0; i < asset.children.size(); ++i)
        result.try_emplace(child_pair(asset.children[i].key), i);
    return result;
}

void require_asset(const prefab_asset& asset, const prefab_reuse* reuse = nullptr) {
    if (auto error = validate_prefab_asset(asset, nullptr, {}, reuse)) {
        if (auto* single = std::get_if<refusal>(&*error))
            reject(*single);
        throw collected_refusal(std::get<findings_refusal>(std::move(*error)));
    }
}

prefab_transform placement_pose(const prefab_placement& row) noexcept {
    return {{row.x, row.y.value_or(0), row.z}, row.yaw, row.scale};
}

effective_transform as_frame(prefab_transform pose) noexcept {
    const auto zero = [](float value) { return value == 0 ? 0.0 : static_cast<double>(value); };
    return {zero(pose.position.x), zero(pose.position.y), zero(pose.position.z), zero(pose.yaw_radians), pose.scale};
}

void move_placement(prefab_placement& row, const std::optional<prefab_transform>& pose) noexcept {
    if (!pose)
        return;
    row.x = pose->position.x;
    if (row.y)
        row.y = pose->position.y;
    row.z = pose->position.z;
    row.yaw = pose->yaw_radians;
    row.scale = pose->scale;
}

void place(prefab_placement& row, const prefab_placement_override& value) {
    move_placement(row, value.transform);
    if (value.asset_id)
        row.asset_id = value.asset_id;
    if (value.tags)
        row.tags = *value.tags;
}

std::string digest(prefab_digest_result value) {
    if (const auto* error = std::get_if<refusal>(&value))
        reject(*error);
    return std::get<std::string>(std::move(value));
}

bool removed(const std::set<definition_id>& set, const prefab_reference& key) {
    return set.contains({key.kind, key.id});
}

prefab_asset shell(const prefab_asset& source) {
    return {source.payload_version, source.id, {}, {}, {}, source.versioned_id};
}

class reconciliation {
  public:
    explicit reconciliation(prefab_asset source)
        : result{std::move(source), {}, {}, {}}, children_(positions(result.effective)) {}

    void restore_adds(std::span<const prefab_override> overrides) {
        for (const auto& row : overrides)
            if (const auto* remove = std::get_if<prefab_remove_override>(&row.value); remove && remove->previous)
                if (const auto* add = std::get_if<prefab_add_override>(&remove->previous->value))
                    if (!children_.contains(child_pair(remove->previous->child)))
                        add_row(remove->previous->child, *add->value);
    }

    void apply(const prefab_override& row) {
        const auto key = child_pair(row.child);
        const auto found = children_.find(key);
        if (const auto* add = std::get_if<prefab_add_override>(&row.value)) {
            if (found != children_.end()) {
                auto error = refusal(reason::prefab_added_child_exists).asset_id(result.effective.id);
                reject(child_subject(error, row.child));
            }
            add_row(row.child, *add->value);
            return;
        }
        if (found == children_.end()) {
            auto error = refusal(reason::reference_missing).asset_id(result.effective.id);
            reject(child_entity(error, row.child));
        }
        auto& target = result.effective.children[found->second];
        if (std::holds_alternative<prefab_remove_override>(row.value)) {
            result.removed.insert(key);
        } else if (const auto* replacement = std::get_if<prefab_replace_override>(&row.value)) {
            const auto& value = *replacement->value;
            if (child_pair(value.key) != key) {
                auto error = refusal(reason::authored_value_mismatch)
                                 .asset_id(result.effective.id)
                                 .expected_child_key_kind(row.child.kind)
                                 .expected_child_key(row.child.key);
                reject(child_subject(error, value.key));
            }
            if (!same_prefab_pose(value.local_transform, target.local_transform))
                frames_[key] = as_frame(value.local_transform);
            const auto* next = std::get_if<prefab_placement>(&value.value);
            const auto* old = std::get_if<prefab_placement>(&target.value);
            if (next != nullptr && old != nullptr && !same_prefab_pose(placement_pose(*next), placement_pose(*old)))
                frames_[key] = as_frame(placement_pose(*next));
            target = retain_child(value);
        } else if (const auto* pose = std::get_if<prefab_transform>(&row.value)) {
            frames_[key] = as_frame(*pose);
            if (auto* placement = std::get_if<prefab_placement>(&target.value))
                move_placement(*placement, *pose);
            else
                target.local_transform = *pose;
        } else if (const auto* metadata = std::get_if<prefab_placement_override>(&row.value)) {
            if (auto* placement = std::get_if<prefab_placement>(&target.value)) {
                if (metadata->transform)
                    frames_[key] = as_frame(*metadata->transform);
                place(*placement, *metadata);
            }
        }
    }

    void finish(const prefab_reuse* reuse) {
        for (const auto& row : result.effective.materialized_attachments)
            if (result.removed.contains({"Placement", row.placement.id}))
                for (const auto& child : row.children)
                    result.removed.emplace(child.child.kind, child.child.id);
        auto live = live_prefab(result);
        live.materialized_attachments.clear();
        require_asset(live, reuse);

        for (auto& row : result.effective.materialized_attachments) {
            const auto placement = frames_.find({"Placement", row.placement.id});
            if (placement != frames_.end())
                row.placement_frame = placement->second;
            for (auto& child : row.children) {
                const definition_id key{child.child.kind, child.child.id};
                const auto local = frames_.find(key);
                if (local != frames_.end())
                    child.owner_local_pose = local->second;
                result.effective.children[children_.at(key)].local_transform = {{0, 0, 0}, 0, 1};
            }
        }
        for (const auto& child : result.effective.children) {
            const auto* fact = reuse ? reuse->find(child.key) : nullptr;
            if (fact != nullptr)
                result.source_digests.emplace(child_pair(child.key), fact->digest);
            else {
                if (reuse && reuse->work)
                    ++reuse->work->digests_written;
                result.source_digests.emplace(child_pair(child.key), digest(prefab_child_digest(child)));
            }
        }
        result.effective_digests = result.source_digests;
        for (auto& row : result.effective.materialized_attachments)
            for (auto& child : row.children) {
                const definition_id key{child.child.kind, child.child.id};
                child.source_digest = result.source_digests.at(key);
                const auto* fact = reuse && reuse->find({"Placement", row.placement.id})
                                       ? reuse->find({child.child.kind, child.child.id})
                                       : nullptr;
                result.effective_digests.at(key) =
                    fact && fact->frame_digest
                        ? *fact->frame_digest
                        : digest(prefab_frame_digest(child.source_digest, row.placement_frame, child.owner_local_pose));
            }
    }

    reconciled_prefab result;

  private:
    void add_row(prefab_child_key key, const prefab_child& value) {
        children_.emplace(child_pair(key), result.effective.children.size());
        result.effective.children.push_back(retain_child(value));
    }

    child_positions children_;
    std::map<definition_id, effective_transform> frames_;
};

} // namespace

prefab_child borrow_prefab_child(const prefab_child& child) { return retain_child(child); }

prefab_asset borrow_prefab(const prefab_asset& asset) {
    auto copy = shell(asset);
    copy.children.reserve(asset.children.size());
    for (const auto& child : asset.children)
        copy.children.push_back(retain_child(child));
    copy.roofs = asset.roofs;
    copy.materialized_attachments = asset.materialized_attachments;
    return copy;
}

prefab_asset ordered_prefab(const prefab_asset& asset) {
    auto copy = borrow_prefab(asset);
    order(copy.children, [](const auto& child) { return std::array{child.key.kind, child.key.key}; });
    order(copy.roofs, reference_key);
    order(copy.materialized_attachments, materialization_key);
    for (auto& row : copy.materialized_attachments)
        order(row.children, capture_key);
    return copy;
}

reconciled_prefab reconcile(prefab_asset original, std::span<const prefab_override> overrides) {
    return reconcile(std::move(original), overrides, nullptr);
}

reconciled_prefab reconcile(prefab_asset original, std::span<const prefab_override> overrides,
                            const prefab_reuse* reuse) {
    if (!reuse)
        require_asset(original);
    reconciliation work(std::move(original));
    work.restore_adds(overrides);
    for (const auto& row : overrides)
        work.apply(row);
    work.finish(reuse);
    return std::move(work.result);
}

prefab_asset live_prefab(const reconciled_prefab& reconciled) {
    const auto& asset = reconciled.effective;
    auto live = shell(asset);
    for (const auto& child : asset.children)
        if (!reconciled.removed.contains(child_pair(child.key)))
            live.children.push_back(retain_child(child));
    for (const auto& roof : asset.roofs)
        if (roof.scope == "World" || !removed(reconciled.removed, roof))
            live.roofs.push_back(roof);
    for (const auto& row : asset.materialized_attachments) {
        if (reconciled.removed.contains({"Placement", row.placement.id}))
            continue;
        auto copy = row;
        std::erase_if(copy.children, [&](const auto& child) { return removed(reconciled.removed, child.child); });
        live.materialized_attachments.push_back(std::move(copy));
    }
    return live;
}

void replay_retained(reconciled_prefab& reconciled, std::span<const prefab_override> overrides) {
    auto& asset = reconciled.effective;
    auto index = positions(asset);
    const auto apply = [&](const prefab_override& row) {
        const auto replacement = [&](const prefab_child& child) {
            const auto [entry, inserted] = index.try_emplace(child_pair(row.child), asset.children.size());
            if (inserted)
                asset.children.push_back(retain_child(child));
            else
                asset.children[entry->second] = retain_child(child);
        };
        if (const auto* replace = std::get_if<prefab_replace_override>(&row.value))
            replacement(*replace->value);
        else if (const auto* add = std::get_if<prefab_add_override>(&row.value))
            replacement(*add->value);
        else if (const auto* metadata = std::get_if<prefab_placement_override>(&row.value)) {
            const auto found = index.find(child_pair(row.child));
            if (found != index.end())
                if (auto* owner = std::get_if<prefab_placement>(&asset.children[found->second].value))
                    place(*owner, *metadata);
        }
    };
    for (const auto& row : overrides) {
        apply(row);
        if (const auto* remove = std::get_if<prefab_remove_override>(&row.value); remove && remove->previous)
            apply(*remove->previous);
    }
}

} // namespace khaoz::worlddata::map::prefab_document
