#include "open_map.hpp"

#include "map_text.hpp"
#include "refusal_error.hpp"

#include "../common/sha256.hpp"
#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <filesystem>
#include <new>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

enum block_kind : std::uint8_t { root_kind, tile_kind, directory_kind, patch_kind };

struct root_entry final : block {
    std::shared_ptr<const map_picture> picture;
};

struct tile_entry final : block {
    std::string hash;
    std::shared_ptr<const tile_cell> cell;
};

struct directory_entry final : block {
    std::string sha256;
    std::shared_ptr<const directory_cell> cell;
};

struct patch_entry final : block {
    std::shared_ptr<const surface_patch> patch;
};

constexpr block_key key_of(block_kind kind, std::uint32_t number = 0) noexcept { return {0, kind, 0, 0, number}; }

template <typename Entry> const Entry* find_entry(const version& blocks, block_key key) {
    return static_cast<const Entry*>(blocks.find(key));
}

std::filesystem::path path_of(std::string_view text) { return {std::u8string(text.begin(), text.end())}; }

std::string text_of(const std::filesystem::path& path) {
    const auto text = path.u8string();
    return {text.begin(), text.end()};
}

/// The folder as C#'s MapTiledFile.Normalize writes it.
std::string normalized(std::string_view directory) {
    auto path = std::filesystem::absolute(path_of(directory)).lexically_normal();
    if (!path.has_filename() && path.has_relative_path())
        path = path.parent_path();
    return text_of(path);
}

std::string hex_of(std::string_view bytes) {
    return tiles::digest_hex(sha256(std::as_bytes(std::span(bytes.data(), bytes.size()))));
}

/// The native digest writes every number of a root, so a root that has one holds no infinite number.
const std::string& finite_digest(const map_root& root) {
    const auto& digest = root.native_digest();
    if (const auto* refused = std::get_if<digest_refusal>(&digest))
        reject(*refused->detail);
    if (std::holds_alternative<no_digest>(digest))
        reject(refusal(reason::value_nonfinite).field_path("$"));
    return *std::get_if<std::string>(&digest);
}

/// C#'s SnapshotId of a resident document, over the root and the patches in the order of their keys.
std::string document_snapshot(const map_root& root) {
    std::vector<std::size_t> order(root.patches().size());
    for (std::size_t i = 0; i < order.size(); ++i)
        order[i] = i;
    std::ranges::sort(order, surface_detail::key_less{}, [&](std::size_t i) { return root.patches()[i].data().key; });
    std::string text = finite_digest(root) + "\n";
    for (const auto i : order) {
        const auto& digest = root.patch_digests()[i];
        if (const auto* refused = std::get_if<refusal>(&digest))
            reject(*refused);
        text += tiles::digest_hex(*std::get_if<digest256>(&digest)) + "\n";
    }
    return "doc:" + hex_of(text);
}

lattice_unit unit_of(root_rational value) { return {value.numerator, value.denominator}; }

/// The surfaces of a root that has a digest, so each one has a name, a frame and known enums.
std::vector<map_surface> surfaces_of(const map_root& root) {
    std::vector<map_surface> rows;
    rows.reserve(root.surfaces().size());
    for (const auto& row : root.surfaces())
        rows.push_back(map_surface_of(row));
    const auto name = [](const map_surface& row) { return row.ground.id; };
    std::ranges::sort(rows, ordinal_less{}, name);
    if (const auto twice = std::ranges::adjacent_find(rows, {}, name); twice != rows.end())
        reject(refusal(reason::identity_duplicate).surface_id(name(*twice)).subject_kind("surface"));
    return rows;
}

[[noreturn]] void reject_unread(const surface_storage_failure& failure, reason otherwise, std::string_view path) {
    auto detail =
        failure.detail && failure.detail->reason != reason::storage_read_changed ? *failure.detail : refusal(otherwise);
    if (detail.reason != reason::out_of_memory)
        detail.source_name(path).path(path);
    reject(detail);
}

bool manifest_exists(const std::filesystem::path& path) {
    std::error_code error;
    const auto status = std::filesystem::status(path, error);
    if (std::filesystem::exists(status))
        return !std::filesystem::is_directory(status);
    // File.Exists also recognizes a link whose target is missing.
    return status.type() == std::filesystem::file_type::not_found &&
           std::filesystem::is_symlink(std::filesystem::symlink_status(path, error));
}

} // namespace

map_lease::map_lease(version_lease blocks)
    : blocks_(std::move(blocks)), picture_(find_entry<root_entry>(*blocks_, key_of(root_kind))->picture.get()) {}

map_lease map_lease::of(std::shared_ptr<const map_lease> held) {
    const auto* blocks = &held->blocks();
    return map_lease(version_lease(std::shared_ptr<const version>(std::move(held), blocks)));
}

std::optional<std::size_t> map_lease::tile_row(map_tile_coord coord) const noexcept {
    const auto rows = picture_->root->tiles();
    const auto place = [](const root_tile& row) { return map_tile_coord{row.x, row.z}; };
    const auto found = std::ranges::lower_bound(rows, coord, {}, place);
    if (found == rows.end() || place(*found) != coord)
        return std::nullopt;
    return static_cast<std::size_t>(found - rows.begin());
}

const tile_cell* map_lease::tile(std::size_t row) const {
    return find_entry<tile_entry>(*blocks_, key_of(tile_kind, picture_->tiles.at(row)))->cell.get();
}

const tile_cell* map_lease::tile(map_tile_coord coord) const {
    const auto row = tile_row(coord);
    return row ? tile(*row) : nullptr;
}

const directory_cell* map_lease::directory(std::size_t row) const {
    return find_entry<directory_entry>(*blocks_, key_of(directory_kind, picture_->directory.at(row)))->cell.get();
}

const surface_patch* map_lease::embedded_patch(std::size_t row) const {
    return find_entry<patch_entry>(*blocks_, key_of(patch_kind, picture_->patches.at(row)))->patch.get();
}

map_surface map_surface_of(const root_surface& row) {
    if (!row.id || !row.frame)
        throw std::logic_error("a root with a digest names every surface and its frame");
    const auto& frame = *row.frame;
    const lattice_frame lattice{unit_of(frame.cell_unit), unit_of(frame.height_unit),
                                static_cast<row_direction>(frame.row_direction)};
    return {{*row.id,
             {lattice, static_cast<std::uint8_t>(frame.datum)},
             static_cast<std::uint8_t>(row.role),
             static_cast<std::uint8_t>(row.presence_policy),
             row.paint_priority},
            &row};
}

const map_surface* map_lease::surface(std::string_view id) const noexcept {
    const auto& rows = picture_->surfaces;
    const auto name = [](const map_surface& row) { return row.ground.id; };
    const auto found = std::ranges::lower_bound(rows, id, ordinal_less{}, name);
    return found == rows.end() || found->ground.id != id ? nullptr : &*found;
}

bool open_map::page_less::operator()(const directory_page_ref& a, const directory_page_ref& b) const noexcept {
    const auto place = [](const directory_page_ref& page) {
        const auto& [min_x, min_z, max_x, max_z] = page.covers;
        return std::tuple(std::string_view(page.surface_id), min_x, min_z, max_x, max_z);
    };
    return place(a) < place(b);
}

open_map::file_facts open_map::read_bytes(std::string_view bytes, const root_options& options,
                                          std::string_view source_path) {
    auto read = read_map_root(bytes, options, source_path);
    if (const auto* refused = std::get_if<refusal>(&read))
        reject(*refused);
    return {*std::get_if<std::shared_ptr<const map_root>>(&read), options.form, hex_of(bytes)};
}

template <typename Use> auto open_map::with_file(Use use) const {
    const bool folder = origin_ == origin::folder;
    const auto file = folder ? path_of(path_) / "map.json" : path_of(path_);
    const auto name = text_of(file);
    if (folder && !manifest_exists(file))
        reject(refusal(reason::document_manifest_missing)
                   .source_name(std::string_view(path_))
                   .path(std::string_view(name))
                   .file_name("map.json"));
    if (observer_.reading != nullptr)
        observer_.reading(observer_.context);
    const auto read = read_root_snapshot(file, max_map_root_bytes);
    if (const auto* failure = std::get_if<surface_storage_failure>(&read))
        reject_unread(*failure, folder ? reason::document_manifest_read_failed : reason::document_read_failed, name);
    const auto& content = *std::get_if<std::vector<std::byte>>(&read);
    const void* data = content.data();
    return use(std::string_view(static_cast<const char*>(data), content.size()), name);
}

open_map::file_facts open_map::read_file(std::string_view known) const {
    return with_file([&](std::string_view bytes, std::string_view path) -> file_facts {
        const bool folder = origin_ == origin::folder;
        const auto form = folder ? root_form::manifest : root_form::document;
        if (!known.empty())
            if (auto now = hex_of(bytes); now == known)
                return {nullptr, form, std::move(now)};
        const auto directory = folder ? normalized(path_) : "";
        root_options options;
        options.form = form;
        options.source_directory = directory;
        return read_bytes(bytes, options, path);
    });
}

void open_map::remove_others(const version& last, block_key any, std::vector<std::uint32_t> kept) {
    std::ranges::sort(kept);
    for (const auto& entry : last.entries())
        if (entry.key.kind == any.kind && entry.value != nullptr && !std::ranges::binary_search(kept, entry.key.index))
            store_.remove(entry.key, change_cause::edit);
}

void open_map::draft_tiles(const version& last, map_picture& next) {
    for (const auto& row : next.root->tiles()) {
        const auto number = tiles_.of({row.x, row.z});
        next.tiles.push_back(number);
        const auto key = key_of(tile_kind, number);
        const auto* known = find_entry<tile_entry>(last, key);
        if (known != nullptr && known->hash == row.hash)
            continue;
        auto& entry = store_.draft<tile_entry>(key, change_cause::edit);
        entry.hash = row.hash;
        entry.cell = std::make_shared<const tile_cell>(cell_memory::while_used);
    }
    remove_others(last, key_of(tile_kind), next.tiles);
}

void open_map::draft_directory(const version& last, map_picture& next) {
    for (const auto& page : next.root->directory()) {
        const auto number = directory_.of(page);
        next.directory.push_back(number);
        const auto key = key_of(directory_kind, number);
        const auto* known = find_entry<directory_entry>(last, key);
        if (known != nullptr && known->sha256 == page.sha256)
            continue;
        auto& entry = store_.draft<directory_entry>(key, change_cause::edit);
        entry.sha256 = page.sha256;
        entry.cell = std::make_shared<const directory_cell>(cell_memory::always);
    }
    remove_others(last, key_of(directory_kind), next.directory);
}

void open_map::draft_patches(map_picture& next) {
    // A patch lies in the memory of its root, so an equal patch of the last root is not kept.
    for (const auto& patch : next.root->patches()) {
        const auto key = patch.data().key;
        const auto number = patches_.of({std::string(key.surface_id), key.slot_x, key.slot_z});
        next.patches.push_back(number);
        store_.draft<patch_entry>(key_of(patch_kind, number), change_cause::edit).patch =
            std::shared_ptr<const surface_patch>(next.root, &patch);
    }
}

map_lease open_map::show(const file_facts& file) {
    (void)finite_digest(*file.root);
    auto snapshot = file.form == root_form::manifest ? "manifest:" + file.sha256 : document_snapshot(*file.root);
    auto surfaces = surfaces_of(*file.root);
    std::vector<std::string_view> names;
    names.reserve(surfaces.size());
    for (const auto& surface : surfaces)
        names.push_back(surface.ground.id);
    const auto directory = file.root->directory();
    auto pages = surface_storage_index::make({directory.begin(), directory.end()}, names);
    if (const auto* refused = std::get_if<refusal>(&pages))
        reject(*refused);
    auto next = std::make_shared<map_picture>(map_picture{file.root,
                                                          file.form,
                                                          file.sha256,
                                                          std::move(snapshot),
                                                          origin_ == origin::folder ? path_ : std::string(),
                                                          std::move(surfaces),
                                                          std::move(*std::get_if<surface_storage_index>(&pages)),
                                                          {},
                                                          {},
                                                          {},
                                                          {}});
    if (file.form == root_form::document)
        next->resident = std::make_shared<const content_cell<resident_pages>>(cell_memory::always);
    const auto last = store_.lease_current();
    draft_tiles(*last, *next);
    draft_directory(*last, *next);
    draft_patches(*next);
    remove_others(*last, key_of(patch_kind), next->patches);
    store_.draft<root_entry>(key_of(root_kind), change_cause::edit).picture = std::move(next);
    map_lease shown(store_.prepare());
    if (!store_.publish(shown.blocks()))
        throw std::logic_error("an open map has one writer");
    return shown;
}

template <typename Result, typename Ask> Result open_map::guarded(origin from, Ask ask) noexcept {
    try {
        return ask();
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (...) {
        return refusal(from == origin::folder ? reason::document_manifest_read_failed : reason::document_read_failed);
    }
}

std::unique_ptr<open_map> open_map::first_shown(origin from, std::string_view location) {
    std::unique_ptr<open_map> opened(new open_map(from, from == origin::memory ? std::string_view() : location));
    (void)opened->show(from == origin::memory ? read_bytes(location, {}) : opened->read_file({}));
    return opened;
}

open_map_result open_map::open(origin from, std::string_view location) noexcept {
    return guarded<open_map_result>(from, [&]() -> open_map_result { return first_shown(from, location); });
}

open_map_result open_map::from_folder(std::string_view directory) noexcept { return open(origin::folder, directory); }
open_map_result open_map::from_file(std::string_view path) noexcept { return open(origin::file, path); }
open_map_result open_map::from_memory(std::string_view bytes) noexcept { return open(origin::memory, bytes); }

map_lease_result open_map::reload() noexcept {
    auto result = guarded<map_lease_result>(origin_, [&]() -> map_lease_result {
        auto last = lease();
        if (origin_ == origin::memory)
            return last;
        const auto file = read_file(last.picture().file_sha256);
        if (file.root == nullptr)
            return last;
        return show(file);
    });
    if (std::holds_alternative<refusal>(result))
        store_.abandon();
    return result;
}

std::variant<bool, refusal> open_map::changed(const map_lease& since) const noexcept {
    return guarded<std::variant<bool, refusal>>(origin_, [&]() -> std::variant<bool, refusal> {
        if (origin_ == origin::memory)
            return false;
        return with_file(
            [&](std::string_view bytes, std::string_view) { return hex_of(bytes) != since.picture().file_sha256; });
    });
}

} // namespace khaoz::worlddata::map
