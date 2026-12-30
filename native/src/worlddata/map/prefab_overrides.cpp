#include "prefab_overrides.hpp"

#include "prefab_document_values.hpp"

namespace khaoz::worlddata::map::prefab_document {
namespace {

struct child_mismatch {
    const prefab_child_key& actual;
    const prefab_child_key& expected;
};

refusal key_mismatch(child_mismatch keys, std::string_view path) {
    auto error = refusal(reason::authored_value_mismatch)
                     .expected_child_key_kind(keys.expected.kind)
                     .expected_child_key(keys.expected.key)
                     .field_path(path);
    child_subject(error, keys.actual);
    return error;
}

void require_child(const prefab_child* child, const prefab_child_key& target) {
    if (child == nullptr) {
        auto error = refusal(reason::schema_value_required).field_path("$.value").subject_kind("override");
        reject(child_entity(error, target));
    }
    if (auto error = validate_prefab_child(*child)) {
        if (const auto* single = std::get_if<refusal>(&*error))
            reject(*single);
        throw collected_refusal(std::get<findings_refusal>(std::move(*error)));
    }
    if (child_pair(child->key) != child_pair(target))
        reject(key_mismatch({child->key, target}, "$.value.key"));
}

void check_non_remove(const prefab_override& value) {
    if (const auto* replace = std::get_if<prefab_replace_override>(&value.value))
        require_child(replace->value.get(), value.child);
    else if (const auto* add = std::get_if<prefab_add_override>(&value.value))
        require_child(add->value.get(), value.child);
    else if (const auto* pose = std::get_if<prefab_transform>(&value.value))
        require_pose(*pose);
    else if (const auto* placement = std::get_if<prefab_placement_override>(&value.value)) {
        if (value.child.kind != "Placement") {
            auto error = refusal(reason::authored_reference_kind_invalid)
                             .child_kind(value.child.kind)
                             .expected_child_kind("Placement")
                             .field_path("$.child.kind")
                             .subject_kind("placement override");
            reject(child_subject(error, value.child));
        }
        if (placement->transform)
            require_pose(*placement->transform);
        if (placement->asset_id)
            require_text(*placement->asset_id);
    }
}

void check_override(const prefab_override& value) {
    require_key(value.child);
    if (const auto* remove = std::get_if<prefab_remove_override>(&value.value)) {
        if (const auto* previous = remove->previous.get()) {
            if (std::holds_alternative<prefab_remove_override>(previous->value)) {
                auto error = refusal(reason::prefab_previous_override_nested_remove).field_path("$.previous");
                reject(child_subject(error, value.child));
            }
            if (child_pair(previous->child) != child_pair(value.child))
                reject(key_mismatch({previous->child, value.child}, "$.previous.child"));
            check_non_remove(*previous);
        }
    } else {
        check_non_remove(value);
    }
}

} // namespace

void check_overrides(std::span<const prefab_override> overrides) {
    unique(
        overrides, "override", [](const auto& row) { return child_pair(row.child); },
        [](refusal& error, const auto& row) { child_entity(error, row.child); });
    for (const auto& value : overrides)
        check_override(value);
}

} // namespace khaoz::worlddata::map::prefab_document
