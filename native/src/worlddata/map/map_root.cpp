#include "map_root.hpp"

#include "decoded_file.hpp"
#include "embedded_patches.hpp"
#include "foliage.hpp"
#include "map_json.hpp"
#include "map_json_syntax.hpp"
#include "member_check.hpp"
#include "member_name.hpp"
#include "root_digest.hpp"
#include "root_manifest.hpp"
#include "root_table.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

constexpr std::int32_t current_version = 9;

std::optional<refusal> check_map_root_size(std::size_t size) noexcept {
    if (size <= max_map_root_bytes)
        return std::nullopt;
    return refusal(reason::work_capacity_exceeded)
        .budget("MaxRootBytes")
        .actual_byte_count(static_cast<std::int64_t>(size))
        .limit(static_cast<std::int64_t>(max_map_root_bytes));
}

void check_map_root_containers(std::size_t count) {
    if (count > max_map_root_containers)
        reject(refusal(reason::work_capacity_exceeded)
                   .budget("MaxRootContainers")
                   .actual_count(static_cast<std::int64_t>(count))
                   .limit(static_cast<std::int64_t>(max_map_root_containers)));
}

std::int32_t read_version(const json_value& root) {
    const auto value = member_named(root, "formatVersion");
    const auto number = value && value->kind() == json_kind::number ? whole_of(*value) : std::nullopt;
    const auto refused = [](reason code) { return refusal(code).field_path("$.formatVersion"); };
    if (!number || *number < std::numeric_limits<std::int32_t>::min() ||
        *number > std::numeric_limits<std::int32_t>::max())
        reject(refused(reason::schema_member_missing));
    const auto version = static_cast<std::int32_t>(*number);
    if (version > current_version)
        reject(refused(reason::document_version_unsupported)
                   .actual_version(version)
                   .supported_versions({current_version}));
    // The migrations are C#'s, so an older map is refused with the step that is missing here.
    if (version < current_version)
        reject(refused(reason::document_migration_missing).actual_version(version).target_version(version + 1));
    return version;
}

const root_block_slot* slot_named(std::string_view name) {
    const auto slots = root_block_slots();
    const auto found =
        std::ranges::find_if(slots, [&](const root_block_slot& slot) { return same_member_name(slot.member, name); });
    return found == slots.end() ? nullptr : &*found;
}

// The members that MapTiledFile takes out of a manifest before it reads the rest as a document.
bool manifest_only(std::string_view name) {
    constexpr std::array<std::string_view, 6> removed{"schemeVersion",  "sculptCellSize", "tiles",
                                                      "surfaceStorage", "foliage",        "$schema"};
    return std::ranges::any_of(removed, [&](std::string_view entry) { return same_member_name(entry, name); });
}

// C#'s serializer writes what is left of the root before its first converter reads a value, and it refuses text
// that no string can hold.
void require_readable_rest(const json_value& root, bool manifest) {
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        const bool unwritten = manifest ? manifest_only(name) : same_member_name(name, "surfacePatches");
        if (!unwritten && !value.has_readable_text())
            refuse_unreadable();
    });
}

// A manifest's foliage leaves the root on its own. C# writes it out and reads its stored form before the rest.
void read_manifest_foliage(const json_value& root, digest_source& source) {
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        if (!same_member_name(name, "foliage"))
            return;
        if (!value.has_readable_text())
            refuse_unreadable();
        source.blocks.emplace("foliage", read_stored_foliage(value, member_path("$", name)));
    });
}

void read_block(const root_block_slot& slot, const json_value& value, std::string_view name, digest_source& source,
                bool& document_names) {
    // MapPrefabJson wraps these converter refusals before the document reader can add its name.
    document_names =
        slot.member != "prefabs" && slot.member != "buildingIntent" && slot.member != "nativeResourceTransforms";
    source.blocks.emplace(slot.member, slot.read(value, member_path("$", name)));
    document_names = true;
}

// Every value in the order of the file, which is the order in which C#'s serializer meets them.
void read_values(const json_value& root, bool manifest, value_reading& reading, digest_source& source,
                 bool& document_names) {
    const auto members = members_of(type_named("MapDocument"));
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        if (same_member_name(name, "surfacePatches") || (manifest && manifest_only(name)))
            return;
        if (const auto* const slot = slot_named(name)) {
            read_block(*slot, value, name, source, document_names);
            return;
        }
        for (const auto& member : members) {
            if (!same_member_name(member.name, name))
                continue;
            const path_step step(reading, name);
            if (value_at(member.value).form == value_form::terrain_overrides)
                source.sculpt_cell_size = check_terrain_overrides(value, reading);
            else
                check_value(member.value, value, reading);
            return;
        }
    });
}

std::optional<root_bounds> bounds_of(const std::optional<json_value>& value, const value_reading& reading) {
    if (value && value->kind() != json_kind::object)
        return std::nullopt;
    const auto side = [&](std::string_view name) {
        const auto found = value ? member_named(*value, name) : std::nullopt;
        return found ? binary32_of(reading, *found) : 0.0F;
    };
    return root_bounds{side("minX"), side("minZ"), side("maxX"), side("maxZ")};
}

} // namespace

struct root_reader {
    // Once for the read, because any number of surfaces of the file can name one patch.
    static void digest_patches(map_root& root) {
        root.patch_digests_.reserve(root.patches_.size());
        for (const auto& patch : root.patches_) {
            const auto& digest = root.patch_digests_.emplace_back(surface_patch_digest(patch));
            if (const auto* failed = std::get_if<refusal>(&digest); failed && failed->reason == reason::out_of_memory)
                reject(*failed);
        }
    }

    static map_root_result read(std::string_view file, const root_options& options, std::string_view source_path,
                                bool& document_names) {
        if (auto refused = check_map_root_size(file.size()))
            reject(*refused);
        const auto result = std::make_shared<map_root>();
        result->text_ = decoded_file(file);
        result->spans_ = check_map_json_syntax(result->text_);
        const auto root = json_value::document(result->text_, &result->spans_);
        if (root.kind() != json_kind::object)
            reject(refusal(reason::schema_object_required).field_path("$"));
        check_map_root_containers(result->spans_.containers());
        require_unique_members(root);
        result->version_ = read_version(root);
        const bool manifest = options.form == root_form::manifest;
        check_members(root, manifest);

        const fp::FpScope document_fp;
        value_reading reading{document_fp, options.feature_types};
        digest_source source;
        manifest_index index;
        if (manifest) {
            document_names = false;
            index = read_manifest_index(root, document_fp, source_path);
            read_manifest_foliage(root, source);
            document_names = true;
        } else {
            result->patches_ = read_embedded_patches(member_named(root, "surfacePatches"));
        }
        require_readable_rest(root, manifest);
        read_values(root, manifest, reading, source, document_names);

        source.found = table_members(type_named("MapDocument"), root);
        for (const auto& slot : root_block_slots())
            if (!slot.absent.empty() && !source.blocks.contains(slot.member) && !member_named(root, slot.member))
                read_block(slot, json_value::document(slot.absent), slot.member, source, document_names);
        source.surfaces = read_surfaces(root_value(source, "surfaces"));
        if (manifest) {
            document_names = false;
            check_manifest_index(index, source.surfaces, options.source_directory, source_path);
            document_names = true;
            source.sculpt_cell_size = index.sculpt_cell_size;
            for (const auto& page : index.directory)
                source.stored_surfaces.emplace_back(page.surface_id);
            std::ranges::sort(source.stored_surfaces);
        }

        const auto id = root_value(source, "id");
        if (!id)
            result->id_ = "";
        else if (id->kind() == json_kind::string)
            result->id_ = readable_text(id->string());
        result->bounds_ = bounds_of(root_value(source, "bounds"), reading);
        const auto size = root_value(source, "tileSize");
        constexpr float default_tile_size = 512.0F;
        result->tile_size_ = size ? binary32_of(reading, *size) : default_tile_size;
        result->sculpt_cell_size_ = source.sculpt_cell_size;
        result->unknown_feature_ = reading.unknown_feature;
        result->manifest_digest_ = manifest_digest_of(source, reading);
        digest_patches(*result);
        source.patches = result->patches_;
        source.patch_digests = result->patch_digests_;
        result->native_digest_ = native_digest_of(source, reading);
        for (auto& row : source.surfaces)
            if (row.surface)
                result->surfaces_.push_back(*std::move(row.surface));
        result->blocks_ = std::move(source.blocks);
        result->scheme_version_ = index.scheme_version;
        result->tiles_ = std::move(index.tiles);
        result->directory_ = std::move(index.directory);
        return std::shared_ptr<const map_root>(result);
    }
};

const foliage::block* map_root::foliage() const noexcept {
    return static_cast<const foliage::block*>(converter_block("foliage"));
}

const root_block* map_root::converter_block(std::string_view name) const noexcept {
    const auto found = blocks_.find(name);
    return found == blocks_.end() ? nullptr : found->second.get();
}

std::optional<json_value> map_root::member(std::string_view name) const {
    return member_named(json_value::document(text_, &spans_), name);
}

map_root_result read_map_root(std::string_view file, const root_options& options) noexcept {
    return read_map_root(file, options, {});
}

map_root_result read_map_root(std::string_view file, const root_options& options,
                              std::string_view source_path) noexcept {
    bool document_names = true;
    try {
        return root_reader::read(file, options, source_path, document_names);
    } catch (refusal_error& failure) {
        auto& detail = failure.detail;
        if (document_names && !source_path.empty()) {
            detail.source_name(source_path);
            if (detail.budget().view() == "MaxRootBytes" || detail.budget().view() == "MaxRootContainers" ||
                detail.budget().view() == "MaxConvertedRootBytes")
                detail.path(source_path);
        }
        return std::move(detail);
    } catch (const json::read_error&) {
        refusal detail(reason::schema_malformed);
        if (document_names && !source_path.empty())
            detail.source_name(source_path);
        return detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (...) {
        return refusal(reason::document_read_failed);
    }
}

} // namespace khaoz::worlddata::map
