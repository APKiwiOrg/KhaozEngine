#include "map_tile_ceiling.hpp"

#include "map_tile_hash.hpp"
#include "surface_storage.hpp"

#include "abi/utf8.hpp"

#include <algorithm>
#include <filesystem>
#include <new>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

std::string coordinates(map_tile_coord coord) { return std::to_string(coord.x) + '_' + std::to_string(coord.z); }

// C#'s >> 4 floors a negative coordinate.
std::int32_t shard_axis(std::int32_t tile) noexcept { return (tile / 16) - (tile % 16 < 0 ? 1 : 0); }

std::filesystem::path tile_location(std::string_view directory, map_tile_coord coord, std::string_view digest) {
    auto path = std::filesystem::path(std::u8string(directory.begin(), directory.end()));
    std::string shard = "s_";
    shard.append(coordinates({shard_axis(coord.x), shard_axis(coord.z)}));
    std::string file = "t_";
    file.append(coordinates(coord)).append(".").append(digest).append(".json");
    return path / "tiles" / shard / file;
}

std::string path_text(const std::filesystem::path& path) {
    const auto utf8 = path.u8string();
    return {utf8.begin(), utf8.end()};
}

refusal pinned_corrupt(refusal detail, std::string_view digest) noexcept {
    if (detail.reason == reason::out_of_memory)
        return detail;
    return detail.patch_status(static_cast<std::uint8_t>(surface_patch_status::corrupt)).expected_hash(digest);
}

refusal read_failure(const surface_storage_failure& error, map_tile_coord coord, std::string_view digest,
                     std::string_view directory, std::string_view path, map_tile_read_mode mode) noexcept {
    if (error.detail && error.detail->reason == reason::out_of_memory)
        return *error.detail;
    if (mode == map_tile_read_mode::pinned && !error.detail)
        return pinned_tile_unavailable(coord, digest, error.status);

    auto detail = error.detail.value_or(refusal(reason::document_tile_read_failed));
    detail.source_name(directory).path(path).expected_hash(digest).tile_x(coord.x).tile_z(coord.z);
    return mode == map_tile_read_mode::pinned ? pinned_corrupt(detail, digest) : detail;
}

map_tile_storage_result read_tile(std::string_view directory, map_tile_coord coord, std::string_view digest,
                                  map_tile_grid grid, map_tile_read_mode mode, std::size_t byte_ceiling) {
    auto location = map_tile_path(directory, coord, digest);
    const auto* path = std::get_if<std::filesystem::path>(&location);
    if (path == nullptr)
        return map_tile_failure{*std::get_if<refusal>(&location), {}};

    auto snapshot = read_tile_snapshot(*path, digest, std::min(byte_ceiling, max_map_tile_bytes));
    const auto path_name = path_text(*path);
    const auto* bytes = std::get_if<std::vector<std::byte>>(&snapshot);
    if (bytes == nullptr) {
        const auto& error = *std::get_if<surface_storage_failure>(&snapshot);
        return map_tile_failure{read_failure(error, coord, digest, directory, path_name, mode), {}};
    }

    const void* data = bytes->data();
    const std::string_view input(static_cast<const char*>(data), bytes->size());
    const bool pinned = mode == map_tile_read_mode::pinned;
    const auto read_context = pinned ? std::string_view("pinned tile") : directory;
    const auto read_path = pinned ? path_text(tile_location(read_context, coord, digest)) : path_name;
    auto parsed = parse_map_tile(input, coord, read_context, read_path);
    auto* content = std::get_if<map_tile_content>(&parsed);
    if (content == nullptr) {
        const auto* error = std::get_if<refusal>(&parsed);
        // PinnedTile wraps unreadable DTO text before a converter can attach a document refusal.
        if (pinned && error->reason == reason::schema_malformed && !error->has(refusal_field::field_path) &&
            !error->has(refusal_field::line_number))
            return map_tile_failure{pinned_tile_unavailable(coord, digest, surface_patch_status::corrupt), {}};
        const auto detail = pinned ? pinned_corrupt(*error, digest) : *error;
        return map_tile_failure{detail, {}};
    }
    if (pinned) {
        const auto hashed = hash_map_tile(content->lists);
        const auto* actual = std::get_if<std::string>(&hashed);
        if (actual == nullptr) {
            const auto* error = std::get_if<refusal>(&hashed);
            const auto detail = error->reason == reason::out_of_memory
                                    ? *error
                                    : pinned_tile_unavailable(coord, digest, surface_patch_status::corrupt);
            return map_tile_failure{detail, {}};
        }
        if (*actual != digest)
            return map_tile_failure{pinned_corrupt(refusal(reason::digest_mismatch)
                                                       .tile_x(coord.x)
                                                       .tile_z(coord.z)
                                                       .digest_kind("tile content")
                                                       .actual_hash(std::string_view(*actual)),
                                                   digest),
                                    {}};
    } else {
        auto checked = validate_map_tile(*content, grid, directory, path_text(path->filename()));
        auto* findings = std::get_if<map_tile_findings>(&checked);
        if (findings == nullptr)
            return map_tile_failure{*std::get_if<refusal>(&checked), {}};
        if (!findings->empty()) {
            auto first = findings->front();
            return map_tile_failure{std::move(first), std::move(*findings)};
        }
        if (mode == map_tile_read_mode::checked_with_hash) {
            if (auto error = verify_map_tile_hash(*content, digest, directory, path_name))
                return map_tile_failure{*error, {}};
        }
    }
    return std::move(*content);
}

} // namespace

map_tile_path_result map_tile_path(std::string_view directory, map_tile_coord coord, std::string_view digest) noexcept {
    if (validate_surface_digest(digest))
        return pinned_tile_unavailable(coord, digest, surface_patch_status::corrupt);
    if (directory.find('\0') != std::string_view::npos || !abi::valid_utf8(directory))
        return refusal(reason::document_tile_read_failed)
            .source_name(directory)
            .tile_x(coord.x)
            .tile_z(coord.z)
            .expected_hash(digest);

    try {
        return tile_location(directory, coord, digest);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error&) {
        return refusal(reason::document_tile_read_failed)
            .source_name(directory)
            .tile_x(coord.x)
            .tile_z(coord.z)
            .expected_hash(digest);
    }
}

refusal pinned_tile_unavailable(map_tile_coord coord, std::string_view digest, surface_patch_status status) noexcept {
    return refusal(reason::pinned_content_unavailable)
        .patch_status(static_cast<std::uint8_t>(status))
        .tile_x(coord.x)
        .tile_z(coord.z)
        .expected_hash(digest)
        .subject_kind("tile");
}

map_tile_storage_result read_map_tile(std::string_view directory, map_tile_coord coord, std::string_view digest,
                                      map_tile_grid grid, map_tile_read_mode mode) noexcept {
    return read_map_tile(directory, coord, digest, grid, mode, max_map_tile_bytes);
}

map_tile_storage_result read_map_tile(std::string_view directory, map_tile_coord coord, std::string_view digest,
                                      map_tile_grid grid, map_tile_read_mode mode, std::size_t byte_ceiling) noexcept {
    try {
        return read_tile(directory, coord, digest, grid, mode, byte_ceiling);
    } catch (const std::bad_alloc&) {
        return map_tile_failure{refusal(reason::out_of_memory), {}};
    } catch (const std::length_error&) {
        return map_tile_failure{refusal(reason::out_of_memory), {}};
    } catch (const std::filesystem::filesystem_error&) {
        return map_tile_failure{refusal(reason::document_tile_read_failed)
                                    .source_name(directory)
                                    .tile_x(coord.x)
                                    .tile_z(coord.z)
                                    .expected_hash(digest),
                                {}};
    }
}

} // namespace khaoz::worlddata::map
