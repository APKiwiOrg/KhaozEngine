#include "map_random_contracts.hpp"

#include "map_prefab_inventory_trace.hpp"
#include "map_random_assets.hpp"
#include "map_random_rows.hpp"
#include "map_random_window.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/model_digests.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <filesystem>
#include <memory>
#include <string>
#include <variant>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

folder_bytes bytes_of(std::string_view text) {
    const auto view = std::as_bytes(std::span(text));
    return {{view.begin(), view.end()}};
}

bool keeps_name(std::span<const written_file> files, std::string_view quoted, thing_kind kind, folder_budget& budget) {
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::ids)
            continue;
        const auto page = read_ids_page(bytes_of(file.text), file.name.n, R"("yard")", budget);
        for (const auto& id : page.ids)
            if (id.id == quoted && id.kind == kind)
                return id.kept;
    }
    return false;
}

bool keeps_number(std::span<const written_file> files, std::string_view quoted, folder_budget& budget) {
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::numbers)
            continue;
        const auto page = read_numbers_page(bytes_of(file.text), file.name, R"("yard")", budget);
        for (const auto& entry : page.numbers)
            if (entry.number == 9)
                return entry.id == quoted && entry.kind == thing_kind::placement && entry.kept;
    }
    return false;
}

bool resting_row(std::span<const written_file> files, std::string_view quoted, damage_answer kind) {
    const auto list = kind == damage_answer::resting_transfer    ? "transfer"
                      : kind == damage_answer::resting_transform ? "transform"
                                                                 : "attachment";
    const folder_file pieces{folder_kind::things, {0, 0}};
    const auto file = std::ranges::find(files, pieces, &written_file::name);
    if (file == files.end())
        return false;
    bool found = false;
    folder_lines(file->text, pieces, R"("yard")").for_each([&](std::string_view text, std::uint64_t) {
        const auto member = canonical_object(text).find(list);
        if (!member)
            return;
        const canonical_object value(*member);
        if (kind == damage_answer::resting_transfer)
            found |= canonical_object(value.at("binding")).at("worldId") == quoted && value.is_true("retired");
        else if (kind == damage_answer::resting_transform)
            found |= value.at("ownerId") == quoted;
        else
            found |= value.at("placementId") == quoted && value.is_true("retired");
    });
    return found;
}

bool refuses_null_models(std::span<const written_file> files, folder_budget& budget) {
    const auto settings_file = std::ranges::find(files, folder_file{folder_kind::settings}, &written_file::name);
    if (settings_file == files.end())
        return false;
    const auto bytes = bytes_of(settings_file->text);
    const folder_settings settings(bytes, R"("yard")", budget);
    const auto written = write_pages({settings, file_ref_of(settings_file->text), {}, {}}, nullptr, budget);
    const auto* failure = std::get_if<folder_failure>(&written);
    return failure && failure->fault == folder_fault::missing_target && failure->file.kind == folder_kind::models;
}

bool renamed_light_changes_boxes(const verified_assets& models, std::uint64_t seed) {
    const auto manifest = renamed_light_manifest("glow-renamed-" + std::to_string(seed));
    const auto hash = hex_text(khaoz::worlddata::sha256(std::as_bytes(std::span(manifest))));
    const std::array roots{std::optional(asset_reference_input{"manifest", "assets/manifest", hash, 1})};
    const auto graph = map_prefab_inventory_trace::graph(roots, [&](const asset_reference& asset) {
        if (asset.path == "assets/manifest")
            return std::string(manifest);
        return map_prefab_inventory_trace::file(std::filesystem::path("fixtures/map/maps/yard") / asset.path);
    });
    const auto verified = verify_assets(graph);
    const auto* renamed = std::get_if<std::shared_ptr<const verified_assets>>(&verified);
    if (renamed == nullptr)
        return false;
    const khaoz::fp::FpScope scope;
    model_digests before(scope, models), after(scope, **renamed);
    return before.asset_boxes("deck") != after.asset_boxes("deck");
}

} // namespace

std::optional<std::string_view> check_page_contracts(const old_map& old, std::span<const written_file> files,
                                                     std::uint64_t seed) {
    folder_budget budget;
    if (!keeps_name(files, R"("a/retired/0")", thing_kind::surface, budget))
        return "a retired transfer from a living building was listed as a live floor";
    if (seed % 64 == 0) {
        if (!refuses_null_models(files, budget))
            return "writing pages with no models did not refuse the missing model handle";
        if (!renamed_light_changes_boxes(*old.models(), seed))
            return "renaming a model light with the same payload left the boxes digest unchanged";
    }
    return std::nullopt;
}

std::optional<std::string_view> check_resting(const damaged_map& edit, const converted_folder& converted) {
    const auto quoted = row::text(edit.target).json();
    const auto files = std::span(converted.files);
    switch (edit.expected) {
    case damage_answer::resting_transfer: {
        folder_budget budget;
        if (converted.resting.transfers_without_building != 1 || !resting_row(files, quoted, edit.expected) ||
            !keeps_name(files, quoted, thing_kind::placement, budget) || !keeps_number(files, quoted, budget))
            return "the resting transfer lost its row, reserved name or number";
        break;
    }
    case damage_answer::resting_transform:
        if (converted.resting.transforms_without_owner != 1 || !resting_row(files, quoted, edit.expected))
            return "the resting transform lost its row or count";
        break;
    case damage_answer::retired_attachment:
        if (!resting_row(files, quoted, edit.expected))
            return "the retired attachment lost its row";
        break;
    default:
        return "unknown resting row";
    }
    return std::nullopt;
}

} // namespace map_random
