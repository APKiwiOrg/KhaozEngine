#include "generation_files.hpp"

#include "answer_errors.hpp"
#include "content_digest.hpp"
#include "map_text.hpp"
#include "map_tile_storage.hpp"

#include "../tiles/byte_codec.hpp"

#include <new>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

surface_storage_failure unreadable(surface_storage_failure failure) {
    if (failure.detail && failure.detail->reason == reason::out_of_memory)
        throw std::bad_alloc();
    return failure;
}

std::string_view text_of(const std::vector<std::byte>& bytes) noexcept {
    const void* data = bytes.data();
    return {static_cast<const char*>(data), bytes.size()};
}

generation_byte_count file_bytes(const std::filesystem::path& path) noexcept {
    std::error_code error;
    const auto bytes = std::filesystem::file_size(path, error);
    if (!error)
        return static_cast<std::uint64_t>(bytes);
    return surface_storage_failure{error == std::errc::no_such_file_or_directory ? surface_patch_status::missing
                                                                                 : surface_patch_status::corrupt,
                                   {}};
}

/// Reads a page and hangs it into its cell. `Decoded` is what `decode` gives for the bytes.
template <typename Content, typename Decoded, typename Decode>
page_answer<Content> read_page(const content_cell<Content>& cell, const surface_folder_source& files,
                               surface_file_kind kind, std::string_view sha256, page_account& account, Decode decode) {
    return cell.get([&]() -> page_answer<Content> {
        if (account.budget != nullptr)
            require(account.budget->before_read());
        auto read = files.read(kind, sha256);
        if (auto* failure = std::get_if<surface_storage_failure>(&read))
            return unreadable(std::move(*failure)).status;
        auto decoded = decode(text_of(*std::get_if<std::vector<std::byte>>(&read)));
        if (auto* refused = std::get_if<refusal>(&decoded))
            return unreadable({surface_patch_status::corrupt, std::move(*refused)}).status;
        auto made = std::make_shared<const Content>(std::move(*std::get_if<Decoded>(&decoded)));
        ++account.read;
        return made;
    });
}

/// The first field in which the index and the patch disagree, as MapStoredSurfaceSource.Payload compares them.
std::string_view differing_field(const surface_patch_view& patch, const surface_index_entry& entry) {
    const auto actual = index_entry_of(patch);
    if (actual.cells != entry.cells)
        return "Cells";
    if (actual.min_height_units != entry.min_height_units)
        return "MinHeightUnits";
    if (actual.max_height_units != entry.max_height_units)
        return "MaxHeightUnits";
    if (actual.dependencies != entry.dependencies)
        return "Dependencies";
    return actual.record_ids == entry.record_ids ? std::string_view() : "RecordIds";
}

patch_payload read_patch(const surface_folder_source& files, const surface_index_entry& entry) {
    const auto corrupt = [&](refusal detail) {
        if (!detail.has(refusal_field::patch))
            detail.patch(entry.key.view());
        return unreadable({surface_patch_status::corrupt, std::move(detail)});
    };
    auto read = files.read(surface_file_kind::patch, entry.payload_sha256);
    if (auto* failure = std::get_if<surface_storage_failure>(&read)) {
        if (failure->detail)
            return corrupt(*failure->detail);
        return *failure;
    }
    auto decoded = decode_surface_patch(text_of(*std::get_if<std::vector<std::byte>>(&read)), entry.key.view());
    if (const auto* failure = std::get_if<patch_error>(&decoded))
        return corrupt(failure->first);
    auto& patch = *std::get_if<surface_patch>(&decoded);
    const auto digest = surface_patch_digest(patch);
    if (const auto* refused = std::get_if<refusal>(&digest))
        return corrupt(*refused);
    const auto actual = tiles::digest_hex(*std::get_if<digest256>(&digest));
    std::string_view field = "SemanticSha256";
    if (actual == entry.semantic_sha256) {
        try {
            field = differing_field(patch.data(), entry);
        } catch (const not_exact&) {
            return surface_storage_failure{surface_patch_status::corrupt, {}};
        }
    }
    if (field.empty())
        return std::make_shared<const surface_patch>(std::move(patch));
    return corrupt(refusal(field == "SemanticSha256" ? reason::digest_mismatch : reason::authored_value_mismatch)
                       .surface_id(std::string_view(entry.key.surface_id))
                       .field_path(field)
                       .expected_hash(std::string_view(entry.semantic_sha256))
                       .actual_hash(std::string_view(actual)));
}

} // namespace

generation_files::generation_files(map_lease lease, std::shared_ptr<const resident_pages> resident)
    : lease_(std::move(lease)), resident_(std::move(resident)), files_(lease_.picture().folder) {}

std::variant<generation_files, refusal> generation_files::open(map_lease lease) noexcept {
    try {
        auto resident = resident_pages_of(lease.picture());
        if (const auto* refused = std::get_if<refusal>(&resident))
            return *refused;
        return generation_files(std::move(lease),
                                std::move(*std::get_if<std::shared_ptr<const resident_pages>>(&resident)));
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

const surface_storage_index& generation_files::index() const noexcept {
    return resident_ ? resident_->index : lease_.picture().pages;
}

page_answer<directory_content> generation_files::directory(std::size_t row, page_account& account) const {
    if (resident_)
        return resident_->directories.at(row);
    const auto& page = index().directory().at(row);
    return read_page<directory_content, decoded_directory_page>(
        *lease_.directory(row), files_, surface_file_kind::directory, page.sha256, account,
        [&](std::string_view bytes) { return decode_surface_directory(bytes, page); });
}

page_answer<index_content> generation_files::page(std::string_view surface, const directory_content& directory,
                                                  std::size_t row, page_account& account) const {
    const auto& page = directory.pages.rows()[row];
    return read_page<index_content, decoded_index_page>(
        *directory.indexes[row], files_, surface_file_kind::index, page.sha256, account,
        [&](std::string_view bytes) { return decode_surface_index(bytes, page, surface); });
}

patch_payload generation_files::patch(const surface_index_entry& entry, const patch_content_cell& cell) const {
    return cell.get([&] { return read_patch(files_, entry); });
}

tile_payload generation_files::tile(map_tile_coord coord) const {
    const auto row = lease_.tile_row(coord);
    if (!row)
        return tile_cell::content();
    return lease_.tile(*row)->get([&]() -> tile_payload {
        const auto& picture = lease_.picture();
        auto read = read_pinned_tile(*picture.root, picture.folder, picture.root->tiles()[*row]);
        if (auto* failure = std::get_if<map_tile_failure>(&read)) {
            if (failure->first.reason == reason::out_of_memory)
                throw std::bad_alloc();
            return std::move(*failure);
        }
        return std::make_shared<const map_tile_content>(std::move(*std::get_if<map_tile_content>(&read)));
    });
}

generation_byte_count generation_files::tile_bytes(map_tile_coord coord) const noexcept {
    const auto row = lease_.tile_row(coord);
    if (!row)
        return surface_storage_failure{surface_patch_status::missing, {}};
    const auto& picture = lease_.picture();
    const auto& hash = picture.root->tiles()[*row].hash;
    const auto path = map_tile_path(picture.folder, coord, hash);
    if (const auto* location = std::get_if<std::filesystem::path>(&path)) {
        auto size = file_bytes(*location);
        if (auto* unavailable = std::get_if<surface_storage_failure>(&size))
            unavailable->detail = pinned_tile_unavailable(coord, hash, unavailable->status);
        return size;
    }
    return surface_storage_failure{surface_patch_status::corrupt, *std::get_if<refusal>(&path)};
}

std::uint64_t generation_files::patch_file_bytes(std::string_view digest) const {
    if (resident_)
        return 0;
    auto sized = page_bytes(surface_file_kind::patch, digest);
    if (auto* failure = std::get_if<surface_storage_failure>(&sized)) {
        static_cast<void>(unreadable(std::move(*failure)));
        return 0;
    }
    const auto bytes = *std::get_if<std::uint64_t>(&sized);
    return bytes <= max_surface_page_bytes ? bytes : 0;
}

generation_byte_count generation_files::page_bytes(surface_file_kind kind, std::string_view digest) const noexcept {
    try {
        if (auto invalid = validate_surface_digest(digest))
            return surface_storage_failure{surface_patch_status::corrupt, std::move(invalid)};
        const auto& name_utf8 = lease_.picture().folder;
        const std::filesystem::path folder(std::u8string(name_utf8.begin(), name_utf8.end()));
        const auto directory = folder / "tiles" / "surfaces" / std::string(1, static_cast<char>(kind));
        const auto name = std::string(digest) + ".json";
        return file_bytes(kind == surface_file_kind::patch ? directory / clamped_substr(digest, 0, 2) / name
                                                           : directory / name);
    } catch (const std::bad_alloc&) {
        return surface_storage_failure{surface_patch_status::corrupt, refusal(reason::out_of_memory)};
    } catch (const std::length_error&) {
        return surface_storage_failure{surface_patch_status::corrupt, refusal(reason::out_of_memory)};
    } catch (const std::filesystem::filesystem_error&) {
        return surface_storage_failure{surface_patch_status::corrupt, {}};
    }
}

} // namespace khaoz::worlddata::map
