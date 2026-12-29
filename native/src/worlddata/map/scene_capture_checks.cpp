#include "scene_capture_checks.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "scene_metadata_bytes.hpp"
#include "typed_value.hpp"

#include <array>
#include <charconv>
#include <cmath>
#include <filesystem>
#include <limits>
#include <set>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using root_value = std::tuple<std::string, std::string, std::string, std::int32_t>;

std::vector<std::string> root_ids(const std::vector<root_value>& roots) {
    std::vector<std::string> result;
    result.reserve(roots.size());
    for (const auto& row : roots)
        result.push_back(std::get<0>(row));
    return result;
}

std::string field(const json_value& row, std::string_view name) {
    const auto value = member_named(row, name);
    return value && value->kind() == json_kind::string ? value->string().decoded().value_or("") : std::string{};
}

std::int32_t root_version(const json_value& row) {
    const auto value = member_named(row, "payloadVersion");
    if (!value)
        return 1;
    if (value->kind() != json_kind::number)
        return 0;
    const auto text = value->number();
    std::int32_t version{};
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), version);
    return parsed.ec == std::errc{} && parsed.ptr == text.data() + text.size() ? version : 0;
}

} // namespace

void validate_scene_limits(const scene_scan_limits& limits) {
    const std::array<std::pair<std::string_view, std::int64_t>, 6> fields{
        {{"MaxTiles", limits.tiles},
         {"MaxMetadataRows", limits.metadata_rows},
         {"MaxMemberships", limits.memberships},
         {"MaxMembershipsPerResource", limits.memberships_per_resource},
         {"MaxScannedBytes", limits.scanned_bytes},
         {"MaxMetadataBytes", limits.metadata_bytes}}};
    for (const auto& [name, value] : fields)
        if (value < 0)
            throw scene_refused{
                scene_status::invalid,
                refusal(reason::value_outside_range).budget(name).actual_integer(value).minimum_integer(0)};
}

scene_box checked_scene_world(const map_root& root) {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    const auto& bounds = root.bounds();
    if (!bounds)
        throw scene_refused{scene_status::invalid, refusal(reason::bounds_invalid).operation("SceneResource.Bounds")};
    const auto value = *bounds;
    if (!std::isfinite(value.min_x) || !std::isfinite(value.min_z) || !std::isfinite(value.max_x) ||
        !std::isfinite(value.max_z) || value.min_x > value.max_x || value.min_z > value.max_z)
        throw scene_refused{scene_status::invalid, refusal(reason::bounds_invalid).operation("SceneResource.Bounds")};
    return {value.min_x, -infinity, value.min_z, value.max_x, infinity, value.max_z};
}

void attest_scene_manifest(const open_map& map, const map_lease& lease, scene_scan& scan) {
    const auto& picture = lease.picture();
    if (picture.form != root_form::manifest)
        return;
    const auto location =
        std::filesystem::path(std::u8string(picture.folder.begin(), picture.folder.end())) / "map.json";
    std::error_code error;
    const auto size = std::filesystem::file_size(location, error);
    if (error) {
        const auto status =
            error == std::errc::no_such_file_or_directory ? scene_status::missing : scene_status::corrupt;
        throw scene_refused{status, std::nullopt};
    }
    require(scan.scan(size));
    if (scene_value(map.changed(lease)))
        throw scene_refused{scene_status::stale, refusal(reason::document_stale_window)};
}

void require_scene_roots(const map_root& root, const asset_graph& graph) {
    std::vector<root_value> provided;
    if (const auto entries = root.member("nativeAssets"))
        entries->for_each_element([&](std::size_t, const json_value& row) {
            provided.emplace_back(field(row, "id"), field(row, "path"), field(row, "sha256"), root_version(row));
        });
    std::vector<root_value> expected;
    expected.reserve(graph.roots().size());
    for (const auto* row : graph.roots())
        expected.emplace_back(row->id, row->path, row->sha256, row->payload_version);
    if (provided.size() == expected.size()) {
        std::set<root_value> columns(provided.begin(), provided.end());
        if (columns.size() == provided.size() &&
            std::ranges::all_of(expected, [&](const auto& row) { return columns.erase(row) == 1; }))
            return;
    }
    reject(refusal(reason::document_asset_roots_mismatch)
               .resource_ids(std::make_shared<const std::vector<std::string>>(root_ids(provided)))
               .expected_resource_ids(std::make_shared<const std::vector<std::string>>(root_ids(expected))));
}

void admit_resident_scene_patches(const map_root& root, scene_scan& scan) {
    std::uint64_t total = 0;
    for (const auto& patch : root.patches()) {
        const auto bytes = scene_value(scene_patch_bytes(patch.data()));
        total += 128U + static_cast<std::uint64_t>(bytes);
    }
    require(scan.retain_bytes(total));
}

void require_prospective_scene_rows(const scene_scan& scan, std::uint64_t count) {
    const auto used = scan.work(true).metadata_rows;
    const auto allowed = scan.limits().metadata_rows;
    if (count > static_cast<std::uint64_t>(allowed - used))
        require(refusal(reason::work_capacity_exceeded)
                    .budget("MaxMetadataRows")
                    .actual_count(used + static_cast<std::int64_t>(count))
                    .limit(allowed));
}

scene_refused scene_failure(scene_metadata_failure failure) noexcept {
    switch (failure.status) {
    case scene_metadata_status::incomplete:
        return {scene_status::incomplete, std::move(failure.detail)};
    case scene_metadata_status::missing:
        return {scene_status::missing, std::move(failure.detail)};
    case scene_metadata_status::corrupt:
        return {scene_status::corrupt, std::move(failure.detail)};
    case scene_metadata_status::capacity_exceeded:
        return {scene_status::capacity_exceeded, std::move(failure.detail)};
    case scene_metadata_status::out_of_memory:
        return {scene_status::out_of_memory, std::move(failure.detail)};
    }
    return {scene_status::corrupt, std::move(failure.detail)};
}

scene_status scene_classify(const refusal& detail) noexcept {
    switch (detail.reason) {
    case reason::out_of_memory:
        return scene_status::out_of_memory;
    case reason::work_capacity_exceeded:
        return scene_status::capacity_exceeded;
    case reason::document_stale_window:
        return scene_status::stale;
    default:
        return scene_status::corrupt;
    }
}

} // namespace khaoz::worlddata::map
