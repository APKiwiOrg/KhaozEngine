#pragma once

#include "prefab_child_codec.hpp"
#include "prefab_rule_values.hpp"
#include "refusal_findings.hpp"
#include "surface_storage.hpp"

#include <exception>
#include <set>
#include <type_traits>

namespace khaoz::worlddata::map::prefab_document {

using namespace prefab_rules;

struct collected_refusal final : std::exception {
    explicit collected_refusal(findings_refusal findings) noexcept : detail(std::move(findings)) {}

    findings_refusal detail;
};

inline void require_text(std::string_view value) {
    if (blank(value))
        reject(required_text(value));
}

inline void require_key(const prefab_child_key& key) {
    if (!prefab_wire::is_prefab_child_kind(key.kind)) {
        auto error = refusal(reason::schema_enum_unsupported).child_kind(key.kind).enum_type("MapPrefabChildKind");
        with_enum_number(error, key.kind);
        with_text(error, key.key);
        reject(error);
    }
    if (blank(key.key))
        reject(required_text(key.key).child_kind(key.kind));
}

inline void require_digest(std::string_view value) {
    if (validate_surface_digest(value)) {
        refusal error(reason::digest_malformed);
        if (value.data() != nullptr)
            error.actual_hash(value);
        reject(error);
    }
}

inline auto child_pair(const prefab_child_key& key) noexcept { return std::pair(key.kind, key.key); }

inline refusal& child_subject(refusal& error, const prefab_child_key& key) noexcept {
    return error.child_key_kind(key.kind).child_key(key.key);
}

inline refusal& child_entity(refusal& error, const prefab_child_key& key) noexcept {
    child_subject(error, key).child_kind(key.kind);
    with_text(error, key.key);
    return error;
}

template <typename Rows, typename Key, typename Describe>
void unique(const Rows& rows, std::string_view subject, Key key_of, Describe describe) {
    using key_type = decltype(key_of(*rows.begin()));
    std::set<key_type> seen;
    std::int32_t ordinal = 0;
    for (const auto& row : rows) {
        const auto key = key_of(row);
        if constexpr (std::is_same_v<key_type, std::string_view>)
            if (blank(key))
                reject(required_text(key).subject_kind(subject).index(ordinal));
        if (!seen.insert(key).second) {
            auto error = refusal(reason::identity_duplicate).subject_kind(subject).index(ordinal);
            describe(error, row);
            reject(error);
        }
        ++ordinal;
    }
}

template <typename Rows> void unique_id(const Rows& rows, std::string_view subject) {
    unique(
        rows, subject, [](const auto& row) { return row.id; },
        [](refusal& error, const auto& row) { with_text(error, row.id); });
}

inline void require_pose(const prefab_transform& value) {
    if (const auto error = vector_error(value.position))
        reject(*error);
    if (!std::isfinite(value.yaw_radians))
        reject(numeric_error(value.yaw_radians));
    if (!std::isfinite(value.scale) || value.scale <= 0)
        reject(numeric_error(value.scale));
}

inline void require_pose(const effective_transform& value, std::string_view path) {
    const std::array parts{value.x, value.y, value.z, value.yaw_radians, value.scale};
    constexpr std::array<std::string_view, 5> fields{".x", ".y", ".z", ".yawRadians", ".scale"};
    for (std::size_t i = 0; i < parts.size(); ++i) {
        const bool finite = std::isfinite(parts[i]);
        if (!finite || (i + 1 == parts.size() && parts[i] <= 0)) {
            auto error = refusal(finite ? reason::value_outside_range : reason::value_nonfinite);
            error.actual_number(parts[i]);
            with_path(error, path, fields[i]);
            if (finite)
                error.minimum_number(0);
            reject(error);
        }
    }
}

inline std::uint8_t attachment_kind(std::string_view value) {
    if (value == "Support")
        return 0;
    if (value == "Light")
        return 1;
    auto error = refusal(reason::schema_enum_unsupported).enum_type("MapPrefabAttachmentKind");
    with_enum_number(error, value);
    reject(error);
}

} // namespace khaoz::worlddata::map::prefab_document
