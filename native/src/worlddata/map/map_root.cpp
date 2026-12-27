#include "map_root.hpp"

#include "decoded_file.hpp"
#include "embedded_patches.hpp"
#include "foliage.hpp"
#include "map_json.hpp"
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

// The whole text is parsed before anything is judged, as JsonNode.Parse does. For text that is no JSON, C# gives
// the line and the byte in it, both counted from nothing.
void check_syntax(std::string_view text) {
    json::token_reader reader(text);
    try {
        while (reader.read() != json::token::end) {
        }
    } catch (const json::read_error&) {
        const auto before = text.substr(0, reader.position());
        const auto line_start = before.rfind('\n') + 1;
        reject(refusal(reason::schema_malformed)
                   .line_number(std::ranges::count(before, '\n'))
                   .byte_position_in_line(static_cast<std::int64_t>(before.size() - line_start)));
    }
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

void read_block(const root_block_slot& slot, const json_value& value, std::string_view name, digest_source& source) {
    if (slot.read == nullptr)
        source.missing_block = true;
    else
        source.blocks.emplace(slot.member, slot.read(value, member_path("$", name)));
}

// Every value in the order of the file, which is the order in which C#'s serializer meets them.
void read_values(const json_value& root, bool manifest, value_reading& reading, digest_source& source) {
    const auto members = members_of(type_named("MapDocument"));
    root.for_each_member([&](const raw_text& raw, const json_value& value) {
        const auto name = readable_text(raw);
        if (same_member_name(name, "surfacePatches") || (manifest && manifest_only(name)))
            return;
        if (const auto* const slot = slot_named(name)) {
            read_block(*slot, value, name, source);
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
    static map_root_result read(std::string_view file, const root_options& options) {
        const auto result = std::make_shared<map_root>();
        result->text_ = decoded_file(file);
        check_syntax(result->text_);
        const auto root = json_value::document(result->text_);
        if (root.kind() != json_kind::object)
            reject(refusal(reason::schema_object_required).field_path("$"));
        require_unique_members(root);
        result->version_ = read_version(root);
        const bool manifest = options.form == root_form::manifest;
        check_members(root, manifest);

        const fp::FpScope document_fp;
        value_reading reading{document_fp, options.feature_types};
        digest_source source;
        manifest_index index;
        if (manifest) {
            index = read_manifest_index(root, document_fp);
            // C# reads the stored form of the foliage here, before the values of the document.
            root.for_each_member([&](const raw_text& raw, const json_value& value) {
                const auto name = readable_text(raw);
                if (same_member_name(name, "foliage"))
                    source.blocks.emplace("foliage", read_stored_foliage(value, member_path("$", name)));
            });
        } else {
            result->patches_ = read_embedded_patches(member_named(root, "surfacePatches"));
            source.patches = result->patches_;
        }
        read_values(root, manifest, reading, source);

        source.found = table_members(type_named("MapDocument"), root);
        for (const auto& slot : root_block_slots())
            if (!slot.absent.empty() && !source.blocks.contains(slot.member) && !member_named(root, slot.member))
                read_block(slot, json_value::document(slot.absent), slot.member, source);
        source.surfaces = read_surfaces(root_value(source, "surfaces"));
        for (const auto& row : source.surfaces)
            if (row.surface)
                result->surfaces_.push_back(*row.surface);

        if (manifest) {
            check_manifest_index(index, result->surfaces_);
            source.sculpt_cell_size = index.sculpt_cell_size;
            for (const auto& page : index.directory)
                source.stored_surfaces.emplace_back(page.surface_id);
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
        const auto foliage = source.blocks.find("foliage");
        const bool repeated_chunks = foliage != source.blocks.end() &&
                                     static_cast<const foliage::block&>(*foliage->second).has_repeated_chunks();
        // MapTiledFile.GlobalsOnly clones the set for the native digest and refuses duplicate advertised chunks.
        result->native_digest_ = repeated_chunks && !source.missing_block ? root_digest(no_digest::value_unwritable)
                                                                          : native_digest_of(source, reading);
        result->blocks_ = std::move(source.blocks);
        result->scheme_version_ = index.scheme_version;
        result->tiles_ = std::move(index.tiles);
        result->directory_ = std::move(index.directory);
        return std::shared_ptr<const map_root>(result);
    }
};

const foliage::block* map_root::foliage() const noexcept {
    const auto found = blocks_.find("foliage");
    return found == blocks_.end() ? nullptr : static_cast<const foliage::block*>(found->second.get());
}

std::optional<json_value> map_root::member(std::string_view name) const {
    return member_named(json_value::document(text_), name);
}

map_root_result read_map_root(std::string_view file, const root_options& options) noexcept {
    try {
        return root_reader::read(file, options);
    } catch (const refusal_error& failure) {
        return failure.detail;
    } catch (const json::read_error&) {
        return refusal(reason::schema_malformed);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (...) {
        return refusal(reason::document_read_failed);
    }
}

} // namespace khaoz::worlddata::map
