#include "world_file.hpp"

#include "../common/sha256.hpp"
#include "file_limits.hpp"
#include "file_text.hpp"
#include "manifest_rows.hpp"

#include <array>
#include <cstring>

namespace khaoz::worlddata::tiles {

std::string_view file_byte_text(std::span<const std::byte> bytes) noexcept {
    const void* address = bytes.data();
    return bytes.empty() ? std::string_view{} : std::string_view(static_cast<const char*>(address), bytes.size());
}

khaoz_status capture_world(std::u16string_view directory, world_capture& capture, refusal_detail& refusal) {
    const std::array name{std::get<files::entry_name>(files::entry_name::parse(u"world.json"))};
    auto source = file_source(directory, name);
    auto folder = files::read_folder::open(native_file_path(directory));
    const auto read_failed = [&](const files::error& error) {
        return refuse_file_read(refusal, error, KHAOZ_TILES_REASON_MANIFEST_READ_FAILED, source, false);
    };
    if (auto* error = std::get_if<files::error>(&folder))
        return read_failed(*error);

    const auto& root = std::get<files::read_folder>(folder);
    auto read = root.read(name, {file_limits::manifest_bytes});
    if (auto* error = std::get_if<files::error>(&read))
        return read_failed(*error);
    auto& bytes = std::get<files::file_bytes>(read).bytes;
    if (bytes.size() > file_limits::mib) {
        const auto decoded = decode_file_text(file_byte_text(bytes));
        if (const auto status = check_json_budget({manifest_input_tag::original, text_view(decoded), source}, refusal);
            status != KHAOZ_OK)
            return status;
    }

    const auto digest = sha256(bytes);
    const auto id = root.identity();
    capture = {std::move(bytes), std::move(source), {id.volume, id.file_id_low, id.file_id_high}, {}};
    capture.revision.state = KHAOZ_TILES_REVISION_PRESENT;
    std::memcpy(capture.revision.digest.bytes, digest.data(), digest.size());
    return KHAOZ_OK;
}

khaoz_status open_world(const fp::FpScope& scope, opened_world& world, std::optional<std::string_view> migrated,
                        khaoz_tiles_file_world_info& info, refusal_detail& refusal) {
    const auto& capture = *world.capture;
    file_text_snapshot decoded;
    if (migrated) {
        if (migrated->size() > file_limits::manifest_bytes)
            return refuse_file_limit(refusal, capture.source, {"bytes", migrated->size(), file_limits::manifest_bytes});
        if (migrated->size() > file_limits::mib) {
            if (const auto status =
                    check_json_budget({manifest_input_tag::migrated_original, *migrated, capture.source}, refusal);
                status != KHAOZ_OK)
                return status;
        }
        decoded = *migrated;
    } else {
        decoded = decode_file_text(file_byte_text(capture.bytes));
    }
    const auto tag = migrated ? manifest_input_tag::migrated_original : manifest_input_tag::original;
    manifest loaded;
    if (const auto status = parse_manifest(scope, {tag, text_view(decoded), capture.source, true}, loaded, refusal);
        status != KHAOZ_OK)
        return status;
    world.rows = encode_manifest_rows(loaded);
    info = {capture.folder, capture.revision, static_cast<std::uint32_t>(loaded.known.size()), loaded.plane_count};
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
