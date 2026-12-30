#include "annotation_rules.hpp"

#include "common/fp_scope.hpp"
#include "prefab_child_codec.hpp"
#include "prefab_rule_values.hpp"

#include <bit>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using namespace prefab_rules;

constexpr std::string_view shadow_enum = "MapLightShadowExclusionKind";

[[nodiscard]] refusal shadow_error(reason code, std::int64_t kind) noexcept {
    refusal error(code);
    error.field_path("ShadowExclusion").enum_type(shadow_enum).actual_integer(kind);
    return error;
}

[[nodiscard]] bool finite(prefab_vector value) noexcept {
    return std::isfinite(value.x) && std::isfinite(value.y) && std::isfinite(value.z);
}

[[nodiscard]] std::optional<refusal> check_shadow(const prefab_shadow_exclusion& value, bool has_owner) noexcept {
    if (value.kind == "None") {
        if (value.radius || value.min || value.max || value.margin)
            return shadow_error(reason::authored_value_mismatch, 0);
    } else if (value.kind == "NearSphere") {
        if (!value.radius)
            return shadow_error(reason::schema_value_required, 1);
        if (!std::isfinite(*value.radius))
            return shadow_error(reason::value_nonfinite, 1);
        if (*value.radius < 0 || value.min || value.max || value.margin)
            return shadow_error(reason::value_outside_range, 1);
    } else if (value.kind == "FixtureBox") {
        if (!has_owner)
            return shadow_error(reason::reference_missing, 2);
        if (value.radius || !value.min || !value.max || !value.margin || !finite(*value.min) || !finite(*value.max) ||
            value.min->x >= value.max->x || value.min->y >= value.max->y || value.min->z >= value.max->z ||
            !std::isfinite(*value.margin) || *value.margin < 0)
            return shadow_error(reason::bounds_invalid, 2);
    } else {
        refusal error(reason::schema_enum_unsupported);
        error.field_path("ShadowExclusion").enum_type(shadow_enum);
        with_enum_number(error, value.kind);
        return error;
    }
    return std::nullopt;
}

struct reference_expectation {
    std::string_view kind;
    std::string_view subject;
    std::string_view path = {};
};

[[nodiscard]] refusal wrong_reference_kind(const prefab_reference& value,
                                           const reference_expectation& expected) noexcept {
    refusal error(reason::authored_reference_kind_invalid);
    error.entity_id(value.id).child_kind(value.kind).subject_kind(expected.subject);
    with_path(error, expected.path);
    return error;
}

[[nodiscard]] std::optional<refusal> check_references(std::span<const prefab_reference> values,
                                                      const reference_expectation& expected) noexcept {
    for (const auto& value : values) {
        if (auto error = validate_prefab_reference(value))
            return error;
        if (value.kind != expected.kind)
            return wrong_reference_kind(value, expected);
    }
    return std::nullopt;
}

class marker_check {
  public:
    explicit marker_check(const prefab_marker& value) noexcept : marker_(value) {}
    [[nodiscard]] std::optional<findings_refusal> run();

  private:
    void add(refusal error, std::string_view path);
    void add(reason code, std::string_view path);
    void explicit_height();
    void height();
    void binding(const prefab_marker_binding& value);

    const prefab_marker& marker_;
    std::vector<refusal> errors_;
};

void marker_check::add(refusal error, std::string_view path) {
    if (marker_.id.data() != nullptr)
        error.marker_id(marker_.id);
    error.subject_kind("marker").field_path(path);
    if (error.reason == reason::out_of_memory)
        throw std::bad_alloc{};
    errors_.push_back(std::move(error));
}

void marker_check::add(reason code, std::string_view path) { add(refusal(code), path); }

void marker_check::explicit_height() {
    if (!std::isfinite(marker_.position.y))
        add(reason::value_nonfinite, "$.position.y");
}

void marker_check::binding(const prefab_marker_binding& value) {
    if (value.kind == "Surface") {
        if (blank(value.id))
            add(refusal(reason::schema_value_required).surface_id(value.id), "$.supportBinding.surfaceId");
    } else if (value.kind == "Space") {
        if (blank(value.id))
            add(refusal(reason::schema_value_required).space_id(value.id), "$.supportBinding.spaceId");
        const std::array numbers{value.reference_y, value.search_below, value.search_above};
        constexpr std::array<std::string_view, 3> paths{"$.supportBinding.referenceY", "$.supportBinding.searchBelow",
                                                        "$.supportBinding.searchAbove"};
        for (std::size_t i = 0; i < numbers.size(); ++i) {
            if (!std::isfinite(numbers[i])) {
                add(refusal(reason::value_nonfinite).space_id(value.id), paths[i]);
                break;
            }
            if (i != 0 && numbers[i] < 0) {
                auto error = numeric_error(numbers[i]);
                error.space_id(value.id);
                add(std::move(error), paths[i]);
                break;
            }
        }
    } else {
        refusal error(reason::schema_enum_unsupported);
        error.enum_type("MapSupportBindingKind");
        with_enum_number(error, value.kind);
        add(std::move(error), "$.supportBinding.kind");
    }
}

void marker_check::height() {
    if (!marker_.height_mode) {
        add(reason::schema_value_required, "$.heightMode");
    } else if (*marker_.height_mode == "Explicit") {
        if (marker_.support_binding)
            add(reason::authored_ownership_mismatch, "$.supportBinding");
        explicit_height();
    } else if (*marker_.height_mode == "Support") {
        const auto y = marker_.position.y;
        if (!std::isfinite(y))
            add(reason::value_nonfinite, "$.position.y");
        else if (std::bit_cast<std::uint32_t>(y) != 0)
            add(refusal(reason::marker_height_choice_invalid).actual_number(y), "$.position.y");
        if (marker_.support_binding)
            binding(*marker_.support_binding);
        else
            add(reason::schema_value_required, "$.supportBinding");
    } else {
        refusal error(reason::schema_enum_unsupported);
        error.enum_type("MapMarkerHeightMode");
        with_enum_number(error, *marker_.height_mode);
        add(std::move(error), "$.heightMode");
    }
}

std::optional<findings_refusal> marker_check::run() {
    if (blank(marker_.id) || blank(marker_.name) || blank(marker_.role))
        add(reason::schema_value_required, blank(marker_.id) ? "$.id" : blank(marker_.name) ? "$.name" : "$.role");
    if (!std::isfinite(marker_.position.x) || !std::isfinite(marker_.position.z) || !std::isfinite(marker_.yaw_radians))
        add(reason::value_nonfinite, !std::isfinite(marker_.position.x)   ? "$.position.x"
                                     : !std::isfinite(marker_.position.z) ? "$.position.z"
                                                                          : "$.yawRadians");
    for (std::size_t i = 0; i < marker_.tags.size(); ++i) {
        if (marker_.tags[i].data() == nullptr) {
            std::array<char, 32> path{};
            constexpr std::string_view prefix = "$.tags[";
            std::ranges::copy(prefix, path.begin());
            auto* end = std::to_chars(path.data() + prefix.size(), path.data() + path.size() - 1, i).ptr;
            *end++ = ']';
            add(reason::schema_value_required, {path.data(), end});
            break;
        }
    }
    switch (marker_.payload_version) {
    case 1:
        if (marker_.height_mode || marker_.support_binding || marker_.archetype_id)
            add(reason::authored_ownership_mismatch, marker_.height_mode       ? "$.heightMode"
                                                     : marker_.support_binding ? "$.supportBinding"
                                                                               : "$.archetypeId");
        explicit_height();
        break;
    case 2:
        if (marker_.archetype_id && blank(*marker_.archetype_id))
            add(reason::schema_value_required, "$.archetypeId");
        height();
        break;
    default:
        add(refusal(reason::schema_payload_version_unsupported)
                .actual_version(marker_.payload_version)
                .supported_versions({1, 2}),
            "$.payloadVersion");
        break;
    }
    if (errors_.empty())
        return std::nullopt;
    auto first = errors_.front();
    if (first.reason == reason::out_of_memory)
        return findings_refusal{std::move(first), {}};
    return findings_refusal{std::move(first), std::move(errors_)};
}

} // namespace

std::optional<refusal> validate_prefab_reference(const prefab_reference& value, std::string_view path) noexcept {
    const bool bad_scope = value.scope != "Local" && value.scope != "World";
    if (bad_scope || !prefab_wire::is_prefab_child_kind(value.kind)) {
        refusal error(reason::schema_enum_unsupported);
        with_path(error, path, bad_scope ? ".scope" : ".kind");
        error.enum_type(bad_scope ? "MapPrefabReferenceScope" : "MapPrefabChildKind");
        with_enum_number(error, bad_scope ? value.scope : value.kind);
        with_text(error, value.id);
        error.child_kind(value.kind);
        return error;
    }
    if (blank(value.id)) {
        auto error = required_text(value.id);
        error.child_kind(value.kind);
        with_path(error, path, ".id");
        return error;
    }
    return std::nullopt;
}

std::optional<refusal> validate_light(const prefab_light& value) noexcept {
    const fp::FpScope scope;
    if (value.payload_version != 1) {
        refusal error(reason::schema_payload_version_unsupported);
        error.field_path("$.payloadVersion").actual_version(value.payload_version).supported_versions(1);
        with_text(error, value.id);
        return error;
    }
    if (blank(value.id)) {
        auto error = required_text(value.id);
        error.field_path("$.id");
        return error;
    }
    if (auto error = vector_error(value.position, "$.position"))
        return error;
    if (auto error = vector_error(value.colour, "$.colour"))
        return error;
    const bool bad_intensity = !std::isfinite(value.intensity) || value.intensity < 0;
    if (bad_intensity || !std::isfinite(value.radius) || value.radius <= 0) {
        auto error = numeric_error(bad_intensity ? value.intensity : value.radius);
        error.field_path(bad_intensity ? "$.intensity" : "$.radius").entity_id(value.id);
        return error;
    }
    constexpr std::array<std::string_view, 3> channels{"$.colour.x", "$.colour.y", "$.colour.z"};
    const std::array colour{value.colour.x, value.colour.y, value.colour.z};
    for (std::size_t i = 0; i < colour.size(); ++i) {
        if (colour[i] < 0) {
            auto error = numeric_error(colour[i]);
            error.field_path(channels[i]).entity_id(value.id);
            return error;
        }
    }
    if (value.owner) {
        if (auto error = validate_prefab_reference(*value.owner, "$.owner"))
            return error;
        constexpr reference_expectation owner{"Placement", "light owner", "$.owner.kind"};
        if (value.owner->kind != owner.kind)
            return wrong_reference_kind(*value.owner, owner);
    }
    if (value.shadow_exclusion)
        return check_shadow(*value.shadow_exclusion, value.owner.has_value());
    return std::nullopt;
}

std::optional<refusal> validate_light_shadow_exclusion(const prefab_shadow_exclusion& value, bool has_owner) noexcept {
    const fp::FpScope scope;
    return check_shadow(value, has_owner);
}

std::optional<findings_refusal> validate_marker(const prefab_marker& value) noexcept {
    try {
        const fp::FpScope scope;
        return marker_check(value).run();
    } catch (const std::bad_alloc&) {
        return findings_refusal{refusal(reason::out_of_memory), {}};
    } catch (const std::length_error&) {
        return findings_refusal{refusal(reason::out_of_memory), {}};
    }
}

std::optional<refusal> validate_roof_reference(const prefab_reference& value) noexcept {
    if (auto error = validate_prefab_reference(value))
        return error;
    constexpr reference_expectation roof{"Placement", "roof placement"};
    if (value.kind != roof.kind)
        return wrong_reference_kind(value, roof);
    return std::nullopt;
}

std::optional<refusal> validate_roof_link(const prefab_roof_link& value) noexcept {
    const fp::FpScope scope;
    if (blank(value.id))
        return required_text(value.id);
    if (auto error = validate_roof_reference(value.roof))
        return error;
    if (auto error = check_references(value.rooms, {"Record", "roof room", "$.rooms"}))
        return error;
    if (auto error = check_references(value.groups, {"RoofGroup", "roof group", "$.groups"}))
        return error;
    if (!std::isfinite(value.above_y)) {
        refusal error(reason::value_nonfinite);
        error.entity_id(value.id).actual_number(value.above_y).field_path("$.aboveY");
        return error;
    }
    return std::nullopt;
}

std::optional<refusal> validate_roof_group(const prefab_roof_group& value) noexcept {
    if (blank(value.id))
        return required_text(value.id);
    return check_references(value.rooms, {"Record", "roof group room", "$.rooms"});
}

} // namespace khaoz::worlddata::map
