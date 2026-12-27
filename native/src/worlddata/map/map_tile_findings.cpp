#include "map_tile_findings.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct list_names {
    std::string_view path;
    std::string_view subject;
    std::string_view required_text;
};

constexpr std::array<list_names, 4> lists{{
    {"$.placements", "placement", ".kind"},
    {"$.spawns", "spawn", ".archetypeId"},
    {"$.playerSpawns", "player spawn", ""},
    {"$.sculpt", "sculpt tile", ""},
}};
struct issue_detail {
    refusal_reason reason;
    std::string_view member;
};

constexpr std::array<issue_detail, 7> issues{{
    {refusal_reason::schema_value_required, ".id"},
    {refusal_reason::identity_duplicate, ".id"},
    {refusal_reason::schema_value_required, ""},
    {refusal_reason::value_outside_range, ".scale"},
    {refusal_reason::value_nonfinite, ".scale"},
    {refusal_reason::identity_duplicate, ""},
    {refusal_reason::document_tile_ownership_mismatch, ""},
}};

map_tile_issue issue_at(const map_tile_finding_row& row, std::size_t skip) noexcept {
    auto mask = static_cast<unsigned>(row.issues);
    for (; skip != 0; --skip)
        mask &= mask - 1U;
    return static_cast<map_tile_issue>(1U << static_cast<unsigned>(std::countr_zero(mask)));
}

refusal_text field_path(std::string_view list, std::int32_t index, std::string_view member) noexcept {
    std::array<char, 64> text{};
    auto* cursor = std::copy(list.begin(), list.end(), text.data());
    *cursor++ = '[';
    cursor = std::to_chars(cursor, text.data() + text.size(), index).ptr;
    *cursor++ = ']';
    cursor = std::copy(member.begin(), member.end(), cursor);
    return std::string_view(text.data(), static_cast<std::size_t>(cursor - text.data()));
}

} // namespace

map_tile_findings::map_tile_findings(map_tile_coord coord, map_tile_origin origin,
                                     std::vector<map_tile_finding_row> entries, std::string ids,
                                     std::size_t count) noexcept
    : entries_(std::move(entries)), count_(count), ids_(std::move(ids)), coord_(coord), source_(origin.source),
      path_(origin.path) {}

refusal map_tile_findings::operator[](std::size_t index) const noexcept {
    const auto next = std::upper_bound(entries_.begin(), entries_.end(), index,
                                       [](auto wanted, const auto& row) { return wanted < row.first; });
    const auto& entry = *(next - 1);
    const auto issue = issue_at(entry, index - entry.first);
    const auto [reason, member] = issues[static_cast<std::size_t>(std::countr_zero(static_cast<unsigned>(issue)))];
    const auto& list = lists[static_cast<std::size_t>(entry.list)];
    refusal detail(reason);
    detail
        .field_path(
            field_path(list.path, entry.index, issue == map_tile_issue::required_text ? list.required_text : member))
        .index(entry.index)
        .subject_kind(list.subject)
        .tile_x(coord_.x)
        .tile_z(coord_.z)
        .source_name(source_)
        .path(path_);
    if (entry.list == map_tile_list::sculpt)
        detail.sculpt_tile_x(entry.sculpt.x).sculpt_tile_z(entry.sculpt.z);
    if (entry.id_size != map_tile_finding_row::no_id) {
        const refusal_text id(clamped_substr(ids_, entry.id_start, entry.id_size));
        detail.entity_id(id);
        if (entry.list == map_tile_list::placement)
            detail.placement_id(id);
    }
    if (issue == map_tile_issue::wrong_owner)
        detail.position_x(entry.x).position_z(entry.z);
    if (issue == map_tile_issue::scale_range || issue == map_tile_issue::scale_nonfinite) {
        detail.minimum_number(0);
        if (issue == map_tile_issue::scale_range)
            detail.actual_number(entry.scale);
    }
    return detail;
}

} // namespace khaoz::worlddata::map
