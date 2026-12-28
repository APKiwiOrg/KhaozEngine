#include "prefab_save.hpp"

#include "../files/folder_write_os.hpp"
#include "abi/tiles_outputs.hpp"
#include "file_admission.hpp"
#include "file_limits.hpp"
#include "prefab_read.hpp"

#include <algorithm>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

bool same_names(const nullable_manifest_text& authored, const nullable_manifest_text& loaded) {
    return spelled_text(text_ref(authored)) == spelled_text(text_ref(loaded));
}

bool same_tags(const std::optional<manifest_text_rows>& authored, const std::optional<manifest_text_rows>& loaded) {
    if (!authored || !loaded)
        return !authored && !loaded;
    return std::ranges::equal(*authored, *loaded, [](const auto& first, const auto& second) {
        return first.has_value() == second.has_value() && same_names(first, second);
    });
}

template <class Item, class Compare>
bool same_slots(const std::optional<std::vector<std::optional<Item>>>& authored,
                const std::optional<std::vector<std::optional<Item>>>& loaded, Compare compare) {
    if (!loaded)
        return false;
    if (!authored)
        return loaded->empty();
    return std::ranges::equal(*authored, *loaded, [&](const auto& first, const auto& second) {
        if (!first || !second)
            return !first && !second;
        return compare(*first, *second);
    });
}

auto placement(const auto& item) { return std::tie(item.x, item.z, item.plane); }

bool matches_loaded_prefab(const prefab& authored, const prefab& loaded) {
    if (!same_names(authored.name, loaded.name) || authored.width != loaded.width || authored.height != loaded.height ||
        authored.plane_count != loaded.plane_count)
        return false;
    const auto planes_equal = [](const prefab_plane& first, const prefab_plane& second) {
        return std::ranges::equal(first.layers, second.layers, [](const auto& left, const auto& right) {
            if (!left || !right)
                return !left && !right;
            return std::ranges::equal(*left, *right);
        });
    };
    const auto objects_equal = [](const prefab_object& first, const prefab_object& second) {
        return placement(first) == placement(second) && first.rotation == second.rotation &&
               first.size_x == second.size_x && first.size_z == second.size_z &&
               same_names(first.archetype_id, second.archetype_id) && same_tags(first.tags, second.tags);
    };
    const auto markers_equal = [](const manifest_marker& first, const manifest_marker& second) {
        return placement(first) == placement(second) && same_names(first.name, second.name) &&
               same_tags(first.tags, second.tags);
    };
    return same_slots(authored.planes, loaded.planes, planes_equal) &&
           same_slots(authored.objects, loaded.objects, objects_equal) &&
           same_slots(authored.markers, loaded.markers, markers_equal);
}

khaoz_status verify_prefab(const prefab& value, std::string_view text, std::string_view source,
                           refusal_detail& refusal) {
    if (text.size() > file_limits::prefab_bytes)
        return refuse_file_limit(refusal, source, {"bytes", text.size(), file_limits::prefab_bytes});
    const manifest_input input{manifest_input_tag::original, text, source, true};
    if (text.size() > file_limits::mib) {
        if (const auto status = check_json_budget(input, refusal); status != KHAOZ_OK)
            return status;
    }
    prefab_file_rows encoded;
    if (const auto status = parse_prefab(input, encoded, refusal); status != KHAOZ_OK) {
        refusal.source_name = source;
        return status;
    }
    prefab loaded;
    if (!decode_prefab_rows(encoded.rows, loaded) || !matches_loaded_prefab(value, loaded)) {
        refusal.set(input, KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH);
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    return KHAOZ_OK;
}

struct scratch_cleanup {
    const files::opened_file& parent;
    const std::filesystem::path& name;
    bool owned = true;

    ~scratch_cleanup() {
        if (owned) {
            try {
                static_cast<void>(files::remove_child(parent, name));
            } catch (...) {
                return;
            }
        }
    }
};

struct publication {
    khaoz_tiles_save_outcome outcome;
    std::optional<files::error> failure;
};

publication refused(const files::error& error) noexcept { return {KHAOZ_TILES_SAVE_REFUSED, error}; }

files::result<files::opened_file> open_save_parent(const std::filesystem::path& path) {
    auto parent = files::open_directory(path);
    const auto* failure = std::get_if<files::error>(&parent);
    if (!failure || failure->reason != files::io_reason::directory_missing)
        return parent;
    const auto created = files::create_lock_directory(path);
    if (const auto* creation_fail = std::get_if<files::error>(&created))
        return *creation_fail;
    return files::open_directory(path);
}

publication publish_prefab(std::u16string_view path, std::span<const std::byte> bytes) {
    const auto destination = files::absolute_path(native_file_path(path));
    const auto leaf = destination.filename();
    if (leaf.empty() || leaf == "." || leaf == "..")
        return refused(files::path_error(files::operation::rename, files::io_reason::not_regular));
    const auto spelling = destination.parent_path();
    auto opened = open_save_parent(spelling);
    if (const auto* failure = std::get_if<files::error>(&opened))
        return refused(*failure);
    const auto& parent = std::get<files::opened_file>(opened);
    const auto guarantee = files::platform_durability();
    const auto present = files::inspect_child(parent, leaf);
    if (const auto* error = std::get_if<files::error>(&present);
        error && error->reason == files::io_reason::file_missing && guarantee == files::durability::local_power_loss) {
        const auto identity = files::identify_directory(parent);
        if (const auto* failure = std::get_if<files::error>(&identity))
            return refused(*failure);
        const auto synced = files::flush_created_parents(parent, spelling,
                                                         std::get<files::folder_identity>(identity).volume, guarantee);
        if (const auto* failure = std::get_if<files::error>(&synced))
            return refused(*failure);
    }
    auto suffix = files::scratch_suffix();
    suffix.front() = '-';
    const std::filesystem::path scratch(".tilewrite" + suffix);
    auto open_scratch = files::create_exclusive(parent, scratch);
    if (const auto* failure = std::get_if<files::error>(&open_scratch))
        return refused(*failure);
    scratch_cleanup cleanup{parent, scratch};
    {
        auto file = std::get<files::opened_file>(std::move(open_scratch));
        const auto written = files::write_payload(file, bytes);
        if (const auto* failure = std::get_if<files::error>(&written))
            return refused(*failure);
        const auto flushed = files::flush_payload(file, guarantee);
        if (const auto* failure = std::get_if<files::error>(&flushed))
            return refused(*failure);
        const auto sealed = files::finish_payload(file);
        if (const auto* failure = std::get_if<files::error>(&sealed))
            return refused(*failure);
    }
    const auto renamed = files::replace_child(parent, scratch, leaf);
    cleanup.owned = renamed.effect == files::rename_effect::unchanged;
    if (renamed.failure)
        return cleanup.owned ? refused(*renamed.failure) : publication{KHAOZ_TILES_SAVE_UNCERTAIN, renamed.failure};
    const auto synced = files::flush_folder(parent, guarantee);
    if (const auto* failure = std::get_if<files::error>(&synced))
        return {KHAOZ_TILES_SAVE_UNCERTAIN, *failure};
    return {KHAOZ_TILES_SAVE_SAVED, {}};
}

void report_io_failure(const files::error& failure, std::string_view source, khaoz_tiles_refusal& reply) noexcept {
    try {
        refusal_detail error;
        const auto status = refuse_file_read(error, failure, KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED, source, false);
        static_cast<void>(input_result(status, error, reply));
    } catch (...) {
        reply = {};
    }
    if (!reply.present) {
        reply.present = reply.has_reason = 1;
        reply.family = KHAOZ_TILES_FAMILY_WORLD;
        reply.reason = KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED;
    }
}

} // namespace

khaoz_status save_prefab_file(std::u16string_view path, const prefab& value, khaoz_tiles_save_reply& reply) {
    const auto source = file_source(path, {});
    refusal_detail error;
    std::string bytes;
    try {
        bytes = write_prefab_file(value, error);
    } catch (const write_refused&) {
        error.source_name = source;
        return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, reply.refusal);
    }
    if (const auto status = verify_prefab(value, bytes, source, error); status != KHAOZ_OK)
        return input_result(status, error, reply.refusal);
    const auto outcome = publish_prefab(path, std::as_bytes(std::span(bytes)));
    reply.outcome = outcome.outcome;
    if (outcome.failure)
        report_io_failure(*outcome.failure, source, reply.refusal);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
