#include "save_failure.hpp"

#include "../json/utf16_text.hpp"
#include "file_admission.hpp"

#include <algorithm>
#include <array>
#include <bit>

namespace khaoz::worlddata::tiles {
namespace {

std::string prefix(std::u16string_view directory, files::folder_part part) {
    const auto suffix = engine_file_name(u"_");
    auto result = part == files::folder_part::regions
                      ? file_source(directory, std::array{engine_file_name(u"regions"), suffix})
                      : file_source(directory, std::span(&suffix, 1));
    result.pop_back();
    return result;
}

std::uint8_t io_cause(files::io_reason reason) noexcept {
    switch (reason) {
    case files::io_reason::file_missing:
        return static_cast<std::uint8_t>(manifest_cause::file_not_found);
    case files::io_reason::directory_missing:
        return static_cast<std::uint8_t>(manifest_cause::directory_not_found);
    case files::io_reason::access_denied:
        return static_cast<std::uint8_t>(manifest_cause::access_denied);
    default:
        return static_cast<std::uint8_t>(manifest_cause::io);
    }
}

std::span<const std::uint8_t> text_bytes(std::string_view text) noexcept {
    const void* bytes = text.data();
    return {static_cast<const std::uint8_t*>(bytes), text.size()};
}

std::array<std::uint8_t, 64> revision_hex(const khaoz_tiles_file_revision& revision) noexcept {
    constexpr std::string_view digits = "0123456789abcdef";
    std::array<std::uint8_t, 64> result{};
    for (std::size_t index = 0; index < sizeof(revision.digest.bytes); ++index) {
        const auto value = revision.digest.bytes[index];
        result[2 * index] = static_cast<std::uint8_t>(digits[value >> 4U]);
        result[2 * index + 1] = static_cast<std::uint8_t>(digits[value & 0xfU]);
    }
    return result;
}

} // namespace

save_failure_reply::save_failure_reply(std::u16string_view directory)
    : root_prefix_(prefix(directory, files::folder_part::root)),
      region_prefix_(prefix(directory, files::folder_part::regions)), world_directory_(file_source(directory, {})),
      regions_directory_(file_source(directory, std::array{engine_file_name(u"regions")})) {
    constexpr std::size_t max_engine_entry_bytes = 128;
    path_.reserve(std::max(root_prefix_.size(), region_prefix_.size()) + max_engine_entry_bytes);
}

khaoz_status save_failure_reply::reserve() {
    constexpr std::size_t detail_headers_and_fields = 192;
    return detail_.reserve(path_.capacity() + detail_headers_and_fields);
}

void save_failure_reply::select_path(files::folder_part folder, const files::entry_name& name) {
    path_.clear();
    path_.append(folder == files::folder_part::regions ? region_prefix_ : root_prefix_);
    json::append_utf8(path_, name.text());
}

void save_failure_reply::publish_io(khaoz_tiles_refusal& reply, const files::error& error, files::folder_part folder,
                                    const files::entry_name* name, std::optional<region_coord> region) {
    if (name)
        select_path(folder, *name);
    else
        path_.assign(folder == files::folder_part::regions ? regions_directory_ : world_directory_);
    reply.present = reply.has_reason = 1;
    reply.family = KHAOZ_TILES_FAMILY_WORLD;
    reply.reason = error.reason == files::io_reason::unsafe_path ? KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE
                                                                 : KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED;
    if (region) {
        reply.scalar_presence = KHAOZ_TILES_HAS_REGION;
        reply.rx = region->rx;
        reply.rz = region->rz;
    }
    static_assert(std::endian::native == std::endian::little);
    const auto code = std::bit_cast<std::array<std::uint8_t, 8>>(static_cast<std::int64_t>(error.system_error));
    const std::array<std::uint8_t, 13> cause{1, 0, 0, 0, 5, 0, 0, 0, io_cause(error.reason)};
    std::array<refusal_field, 3> fields{};
    std::size_t count = 0;
    fields[count++] = {KHAOZ_TILES_FIELD_SOURCE, KHAOZ_TILES_WIRE_UTF8, true, text_bytes(path_)};
    if (error.reason != files::io_reason::unsafe_path)
        fields[count++] = {KHAOZ_TILES_FIELD_INNER_CAUSE, KHAOZ_TILES_WIRE_ROWS, true, cause};
    if (error.system_error != 0)
        fields[count++] = {KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR, KHAOZ_TILES_WIRE_I64, true, code};
    detail_.publish(reply, std::span(fields).first(count));
}

void save_failure_reply::publish_conflict(khaoz_tiles_refusal& reply, const khaoz_tiles_file_revision& expected,
                                          const khaoz_tiles_file_revision& actual, const files::entry_name& manifest) {
    select_path(files::folder_part::root, manifest);
    reply.present = reply.has_reason = 1;
    reply.family = KHAOZ_TILES_FAMILY_WORLD;
    reply.reason = KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK;
    constexpr std::array<std::uint8_t, 1> comparable{0};
    const auto before = revision_hex(expected);
    const auto after = revision_hex(actual);
    std::array<refusal_field, 4> fields{};
    std::size_t count = 0;
    fields[count++] = {KHAOZ_TILES_FIELD_SOURCE, KHAOZ_TILES_WIRE_UTF8, true, text_bytes(path_)};
    fields[count++] = {KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE, KHAOZ_TILES_WIRE_BOOL, true, comparable};
    if (expected.state == KHAOZ_TILES_REVISION_PRESENT)
        fields[count++] = {KHAOZ_TILES_FIELD_EXPECTED_HASH, KHAOZ_TILES_WIRE_UTF8, true, before};
    if (actual.state == KHAOZ_TILES_REVISION_PRESENT)
        fields[count++] = {KHAOZ_TILES_FIELD_ACTUAL_HASH, KHAOZ_TILES_WIRE_UTF8, true, after};
    detail_.publish(reply, std::span(fields).first(count));
}

} // namespace khaoz::worlddata::tiles
