#include "manifest_clearance.hpp"

#include "common/fp_scope.hpp"
#include "manifest.hpp"

#include <cmath>
#include <unordered_set>

namespace khaoz::worlddata::tiles {
namespace {

bool rooted(std::string_view path) {
    if (path.starts_with('/') || path.starts_with('\\'))
        return true;
    if (path.size() < 2 || path[1] != ':')
        return false;
    return (path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z');
}

bool validate_tags(const std::optional<manifest_text_rows>& tags, std::string_view field, const std::string& rule,
                   refusal_detail& error) {
    if (!tags || tags->empty()) {
        error.reason = KHAOZ_TILES_REASON_CLEARANCE_TAGS_EMPTY;
        if (tags)
            error.tag_count = 0;
    } else {
        for (std::size_t i = 0; i < tags->size(); ++i) {
            const auto& tag = (*tags)[i];
            if (!tag || manifest_blank(file_text(*tag))) {
                error.reason = KHAOZ_TILES_REASON_CLEARANCE_TAG_BLANK;
                error.tag_index = static_cast<std::int32_t>(i);
                error.tag = file_text(tag);
                break;
            }
        }
    }
    if (!error.reason)
        return true;
    error.field.emplace(field);
    error.rule_name = rule;
    return false;
}

} // namespace

bool validate_clearance(const fp::FpScope&, const manifest& value, manifest_input input, refusal_detail& error) {
    if (!value.clearance)
        return true;
    const auto& c = *value.clearance;
    const auto reject = [&](khaoz_tiles_refusal_reason reason) {
        error.source_name.emplace(input.source_name);
        error.reason = reason;
        error.cause = manifest_cause::clearance;
        error.inner_reason = reason;
        return false;
    };
    if (!c.rules) {
        error.field = "rules";
        return reject(KHAOZ_TILES_REASON_CLEARANCE_RULES_NULL);
    }
    const auto& rules = *c.rules;
    for (std::size_t i = 0; i < rules.size(); ++i) {
        if (!rules[i]) {
            error.rule_index = static_cast<std::int32_t>(i);
            return reject(KHAOZ_TILES_REASON_CLEARANCE_RULE_NULL);
        }
    }
    if (!c.mesh_root) {
        error.set(input, KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_NULL, "meshRoot");
        error.param_name = "meshRoot";
        error.cause = manifest_cause::argument_null;
        return false;
    }
    if (rooted(file_text(*c.mesh_root))) {
        error.mesh_root = file_text(c.mesh_root);
        return reject(KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_ROOTED);
    }
    if (file_text(*c.mesh_root).find('\\') != std::string::npos) {
        error.mesh_root = file_text(c.mesh_root);
        return reject(KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_BACKSLASH);
    }
    constexpr float minimum = 0.02F;
    constexpr float maximum = 1.0F;
    if (!(c.cell_size >= minimum && c.cell_size <= maximum)) {
        error.cell_size = c.cell_size;
        error.minimum = minimum;
        error.maximum = maximum;
        return reject(KHAOZ_TILES_REASON_CLEARANCE_CELL_SIZE_OUTSIDE_RANGE);
    }
    if (c.waiver_tag && manifest_blank(file_text(*c.waiver_tag))) {
        error.waiver_tag = file_text(c.waiver_tag);
        return reject(KHAOZ_TILES_REASON_CLEARANCE_WAIVER_TAG_BLANK);
    }

    std::unordered_set<std::string> names;
    for (const auto& item : rules) {
        const auto& rule = required_row(item);
        if (!rule.name || manifest_blank(file_text(*rule.name))) {
            error.rule_name = file_text(rule.name);
            return reject(KHAOZ_TILES_REASON_CLEARANCE_RULE_NAME_BLANK);
        }
        if (rule.tolerance < 0 || !std::isfinite(rule.tolerance)) {
            error.rule_name = file_text(rule.name);
            error.tolerance = rule.tolerance;
            return reject(KHAOZ_TILES_REASON_CLEARANCE_TOLERANCE_INVALID);
        }
        if (!validate_tags(rule.subject_tags, "subjectTags", file_text(*rule.name), error) ||
            !validate_tags(rule.obstacle_tags, "obstacleTags", file_text(*rule.name), error))
            return reject(required_row(error.reason));
        if (!names.insert(file_text(*rule.name)).second) {
            error.rule_name = file_text(rule.name);
            return reject(KHAOZ_TILES_REASON_CLEARANCE_RULE_DUPLICATE);
        }
    }
    if (!rules.empty() && manifest_blank(file_text(*c.mesh_root))) {
        error.mesh_root = file_text(c.mesh_root);
        error.rule_count = static_cast<std::int32_t>(rules.size());
        return reject(KHAOZ_TILES_REASON_CLEARANCE_MESH_ROOT_REQUIRED);
    }
    return true;
}

} // namespace khaoz::worlddata::tiles
