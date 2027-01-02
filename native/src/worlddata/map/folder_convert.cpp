#include "folder_convert.hpp"

#include "content_digest.hpp"
#include "folder_convert_files.hpp"
#include "folder_convert_rows.hpp"
#include "folder_links.hpp"
#include "folder_pieces.hpp"
#include "folder_refusal.hpp"
#include "folder_writing.hpp"
#include "foliage_pack_source.hpp"
#include "map_tile_ceiling.hpp"
#include "open_map.hpp"
#include "patch_limits.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"

#include "../common/base64.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <memory>
#include <new>
#include <span>
#include <string>
#include <string_view>
#include <system_error>
#include <tuple>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using conversion::charge;
using conversion::failure;
using conversion::named_files;
using conversion::refuse;
using conversion::rows;
using conversion::unreadable;

folder_bytes copy_file(std::string_view text, folder_budget& budget) {
    charge(budget, text.size());
    const auto bytes = std::as_bytes(std::span(text.data(), text.size()));
    return {{bytes.begin(), bytes.end()}};
}

std::string_view source_bytes(const surface_file_read& read, std::string_view kind, std::string_view name) {
    if (const auto* bytes = std::get_if<std::vector<std::byte>>(&read)) {
        const void* data = bytes->data();
        return {static_cast<const char*>(data), bytes->size()};
    }
    if (const auto& error = std::get<surface_storage_failure>(read); error.detail)
        unreadable(*error.detail, kind, name);
    refuse(convert_fault::unreadable_source, kind, name);
}

/// Where every patch of the old map goes.
struct patch_readers {
    rows& gathered;
    link_reader& links;

    void add(const surface_patch& patch, const surface_index_entry* index = nullptr) const {
        gathered.add_patch(patch, index);
        links.add_patch(patch);
    }
};

void read_patch(const patch_readers& readers, const surface_folder_source& files, const surface_index_entry& row) {
    auto& result = readers.gathered;
    const auto key = row.key.view();
    const budget_room snapshot(result.budget, max_patch_encoded_bytes);
    const auto file = files.read(surface_file_kind::patch, row.payload_sha256);
    const auto bytes = source_bytes(file, "patch", key.surface_id);
    const budget_room typed(result.budget, row_form::typed_bytes(bytes.size()));
    auto parsed = decode_surface_patch(bytes, key);
    if (const auto* refused = std::get_if<patch_error>(&parsed))
        unreadable(refused->first, "patch", key.surface_id);
    readers.add(std::get<surface_patch>(parsed), &row);
}

void read_surface_pages(const patch_readers& readers, std::string_view folder, named_files& names) {
    auto& result = readers.gathered;
    const budget_room paths(result.budget, 8 * folder.size() + 1024);
    const surface_folder_source files(folder);
    for (const auto& reference : result.root.directory()) {
        const budget_room snapshot(result.budget, max_surface_page_bytes);
        names.add(surface_file_kind::directory, reference.sha256);
        const auto file = files.read(surface_file_kind::directory, reference.sha256);
        const auto bytes = source_bytes(file, "directory", reference.surface_id);
        const budget_room typed(result.budget, row_form::typed_bytes(bytes.size()));
        const auto directory = decode_surface_directory(bytes, reference);
        if (const auto* refused = std::get_if<refusal>(&directory))
            unreadable(*refused, "directory", reference.surface_id);
        for (const auto& page : std::get<decoded_directory_page>(directory)) {
            const budget_room index_snapshot(result.budget, max_surface_page_bytes);
            names.add(surface_file_kind::index, page.sha256);
            const auto index_file = files.read(surface_file_kind::index, page.sha256);
            const auto index_bytes = source_bytes(index_file, "index", reference.surface_id);
            const budget_room index_typed(result.budget, row_form::typed_bytes(index_bytes.size()));
            const auto index = decode_surface_index(index_bytes, page, reference.surface_id);
            if (const auto* refused = std::get_if<refusal>(&index))
                unreadable(*refused, "index", reference.surface_id);
            for (const auto& row : std::get<decoded_index_page>(index)) {
                names.add(surface_file_kind::patch, row.payload_sha256);
                read_patch(readers, files, row);
            }
        }
    }
}

/// Reads the patches of a tiled map, and gives the files of its folder that it does not name.
std::optional<std::vector<std::string>> read_folder(const patch_readers& readers, const map_picture& picture) {
    named_files names(readers.gathered.budget);
    read_surface_pages(readers, picture.folder, names);
    for (const auto& tile : picture.root->tiles())
        names.add(tile);
    if (const auto* plants = picture.root->foliage())
        for (const auto& pack : plants->packs)
            names.add(pack);
    return names.others(picture.folder);
}

void read_tiles(rows& result, const map_picture& picture) {
    if (picture.form == root_form::document) {
        std::size_t bytes = 0;
        for (const std::string_view name : {"placements", "spawns", "playerSpawns", "terrainOverrides"})
            if (const auto member = result.root.member(name))
                bytes += static_cast<std::size_t>(member->compact_size());
        const budget_room typed(result.budget, row_form::typed_bytes(bytes));
        const auto lists = read_map_document_lists(result.root);
        if (const auto* refused = std::get_if<refusal>(&lists))
            unreadable(*refused, "map", {});
        result.route_tiles(std::get<map_tile_lists>(lists));
        return;
    }
    for (const auto& entry : result.root.tiles()) {
        const budget_room path_room(result.budget, 8 * picture.folder.size() + 1024);
        auto tile_name = std::to_string(entry.x);
        tile_name.append(",").append(std::to_string(entry.z));
        const auto path = map_tile_path(picture.folder, {entry.x, entry.z}, entry.hash);
        if (const auto* error = std::get_if<refusal>(&path))
            unreadable(*error, "tile", tile_name);
        std::error_code io;
        const auto bytes = std::filesystem::file_size(std::get<std::filesystem::path>(path), io);
        if (ran_out_of_memory(io))
            throw std::bad_alloc{};
        if (io || bytes > max_map_tile_bytes)
            refuse(convert_fault::unreadable_source, "tile", tile_name);
        const auto ceiling = static_cast<std::size_t>(bytes);
        const budget_room typed(result.budget, row_form::typed_bytes(ceiling));
        const auto content = read_pinned_tile(result.root, picture.folder, entry, ceiling);
        if (const auto* refused = std::get_if<map_tile_failure>(&content))
            unreadable(refused->first, "tile", tile_name);
        result.route_tiles(std::get<map_tile_content>(content).lists);
    }
}

void check_height_field(rows& result) {
    const auto members = members_of(type_named("MapDocument"));
    const auto terrain = std::ranges::find(members, "terrain", &table_member::name);
    if (result.root_member("terrain") != terrain->fallback)
        refuse(convert_fault::old_height_field, "settings", "terrain");
    if (result.root.sculpt_cell_size() != 0.5F)
        refuse(convert_fault::old_height_field, "settings", "sculptCellSize");
    for (const std::string_view member : {"scatterLayers", "companionLayers", "exclusions", "scatterOverrides"})
        if (result.root_member(member) != "[]")
            refuse(convert_fault::old_height_field, "settings", member);
}

void read_density(rows& result, std::shared_ptr<const map_lease> lease, const folder_settings& settings) {
    const auto* plants = result.root.foliage();
    if (plants == nullptr)
        return;
    std::uint64_t declared_chunks = 0;
    for (const auto& layer : plants->layers)
        declared_chunks += layer.chunks.size();
    const budget_room index_room(result.budget, 512 * (plants->packs.size() + plants->layers.size()) +
                                                    3 * sizeof(const foliage::chunk*) * declared_chunks);
    const budget_room paths(result.budget, 8 * lease->picture().folder.size() + 1024);
    auto opened = foliage::foliage_pack_source::open(std::move(lease));
    if (const auto* refused = std::get_if<refusal>(&opened))
        unreadable(*refused, "foliage", {});
    const auto& source = *std::get<std::shared_ptr<const foliage::foliage_pack_source>>(opened);

    std::uint64_t reads = 0;
    for (std::size_t at = 0; at < plants->layers.size(); ++at) {
        const auto& raster = plants->layers[at];
        const auto& layer = settings.layers().at(at);
        std::pmr::vector<const foliage::chunk*> chunks(&result.memory);
        chunks.reserve(raster.chunks.size());
        for (const auto& chunk : raster.chunks)
            chunks.push_back(&chunk);
        if (plants->stored)
            std::ranges::sort(chunks, {}, [&](const foliage::chunk* chunk) {
                const auto& stored = raster.stored_chunks.at(chunk->index);
                return std::tuple(stored.owner_region.z, stored.owner_region.x, chunk->key.z, chunk->key.x);
            });
        std::shared_ptr<const void> previous;
        std::uint64_t pack_bytes = 0;
        const foliage::pack* previous_pack = nullptr;
        for (const auto* chunk : chunks) {
            const auto location = source.lookup(raster.id, chunk->key);
            if (!location)
                refuse(convert_fault::unreadable_source, "plant chunk", raster.id);
            const auto* pack = location->stored;
            if (pack != previous_pack) {
                const auto next_bytes = pack != nullptr ? static_cast<std::uint64_t>(pack->byte_length) : 0;
                charge(result.budget, next_bytes);
                previous.reset();
                result.budget.release(pack_bytes);
                pack_bytes = next_bytes;
                previous_pack = pack;
            }
            auto density = source.read(raster.id, chunk->key, reads);
            if (density.status == foliage::density_read_status::out_of_memory)
                throw std::bad_alloc{};
            if (!density.chunk)
                refuse(convert_fault::unreadable_source, "plant chunk", raster.id);
            constexpr std::size_t encoded_density = std::size_t{4} * ((foliage::density_bytes + 2) / 3);
            const budget_room row_text(result.budget, encoded_density + 32);
            std::string base64;
            base64.reserve(encoded_density);
            append_base64(base64, density.chunk->values);
            const plant_row row{chunk->key.x, chunk->key.z, result.keep(std::move(base64)), chunk->sha256};
            const auto square = square_of_chunk(layer, row);
            if (!square_in_range(square))
                refuse(convert_fault::square_out_of_range, "plant chunk", raster.id, square);
            result.plants.push_back({region_of(square), layer.number, row});
            previous = std::move(density.backing);
        }
        previous.reset();
        result.budget.release(pack_bytes);
    }
    std::ranges::sort(result.plants, {}, [](const conversion::plant_chunk& chunk) {
        return std::tuple(chunk.region.z, chunk.region.x, chunk.layer, chunk.row.z, chunk.row.x);
    });
}

convert_fault convert_reason(const folder_failure& error) noexcept {
    switch (error.fault) {
    case folder_fault::over_limit:
        return convert_fault::over_limit;
    case folder_fault::out_of_range:
        return convert_fault::square_out_of_range;
    case folder_fault::missing_target:
        return convert_fault::missing_target;
    case folder_fault::number_refused:
        return error.number ? convert_fault::duplicate_number : convert_fault::duplicate_name;
    case folder_fault::over_budget:
        return convert_fault::over_budget;
    case folder_fault::out_of_memory:
        return convert_fault::out_of_memory;
    case folder_fault::plant_fanout:
        return convert_fault::plant_fanout;
    case folder_fault::plant_rule_work:
        return convert_fault::plant_rule_work;
    default:
        return convert_fault::unreadable_source;
    }
}

convert_failure writer_failure(const folder_failure& error) noexcept {
    auto result = failure(convert_reason(error), "writer", {});
    switch (error.file.kind) {
    case folder_kind::ground:
    case folder_kind::things:
        result.square = error.file.place;
        break;
    default:
        break;
    }
    if (error.fanout) {
        result.kind = thing_kind_names[static_cast<std::size_t>(error.fanout->kind)];
        result.subject = error.fanout->owner;
    }
    if (error.rule_work)
        result.square = error.rule_work->square;
    if (error.heaviest) {
        result.kind = "surface";
        result.subject = refusal_text(error.heaviest->name);
    }
    if (error.names && error.names->target)
        result.target =
            check_target{std::string_view(error.names->target->kind), std::string_view(error.names->target->name)};
    result.writer = error;
    return result;
}

template <typename Row> const Row* writer_row_at(std::span<const Row> rows, const folder_failure& error) {
    const auto line = error.line;
    if (rows.empty() || !line || *line < 3)
        return nullptr;
    const auto start = std::ranges::lower_bound(
        rows, error.file.place, [](square_place a, square_place b) { return place_order(a, b) < 0; }, &Row::square);
    const auto index = (*line - 3) / 2;
    if (index >= static_cast<std::uint64_t>(rows.end() - start))
        return nullptr;
    const auto& row = start[static_cast<std::ptrdiff_t>(index)];
    return row.square == error.file.place ? &row : nullptr;
}

void name_writer_thing(convert_failure& result, const conversion::thing_row& row) {
    result.kind = thing_list_names[static_cast<std::size_t>(row.list)];
    const canonical_object members(row.text);
    const auto id = [&] {
        switch (row.list) {
        case thing_list::transfer:
            return conversion::field(members.at("binding"), "worldId");
        case thing_list::attachment:
            return members.at("placementId");
        case thing_list::transform:
            return members.at("ownerId");
        case thing_list::plant_owner:
            return conversion::field(members.at("owner"), "id");
        case thing_list::area:
            return members.at("name");
        default:
            return members.at("id");
        }
    }();
    result.subject = refusal_text(canonical_decoded(id));
}

void name_writer_patch(convert_failure& result, const conversion::patch_piece_row& row) {
    std::string surface;
    result.kind = "patch";
    result.subject =
        refusal_text(conversion::patch_name(conversion::key_from(conversion::field(row.text, "key"), surface)));
}

convert_failure writer_row(const folder_failure& error, const rows& gathered, std::int64_t old_mark) {
    auto result = writer_failure(error);
    if (result.fault == convert_fault::out_of_memory || result.fault == convert_fault::over_budget || error.fanout ||
        error.rule_work)
        return result;
    const auto numeric = error.number;
    if (numeric && (*numeric <= 0 || *numeric > old_mark))
        result.fault = convert_fault::unreadable_source;
    try {
        if (error.file.kind == folder_kind::things) {
            if (const auto* row = writer_row_at(std::span<const conversion::thing_row>(gathered.things), error))
                name_writer_thing(result, *row);
        } else if (error.file.kind == folder_kind::ground) {
            if (const auto* row = writer_row_at(std::span<const conversion::patch_piece_row>(gathered.ground), error))
                name_writer_patch(result, *row);
        }
    } catch (const std::bad_alloc&) {
        result.fault = convert_fault::out_of_memory;
    }
    return result;
}

class converted_files {
  public:
    converted_files(rows& gathered, std::string& settings_text)
        : rows_(gathered), budget_(rows_.budget), map_id_(rows_.root_member("id")),
          settings_(copy_file(settings_text, budget_), map_id_, budget_) {
        settings_ref_ = file_ref_of(settings_text);
        add({folder_kind::settings}, std::move(settings_text));
    }

    [[nodiscard]] const folder_settings& settings() const noexcept { return settings_; }

    written_pages finish(std::shared_ptr<const verified_assets> models) {
        write_squares();
        write_density();
        auto pages = write_pages_with_report({settings_, settings_ref_, squares_, plants_}, std::move(models), budget_);
        if (const auto* error = std::get_if<folder_failure>(&pages))
            throw conversion::conversion_refused(writer_row(*error, rows_, settings_.old_mark()));
        auto made = std::get<written_pages>(std::move(pages));
        for (auto& file : made.files)
            add(file.name, std::move(file.text));
        return {std::move(files_), made.largest_fanout, made.largest_rule_work, std::move(made.wide_records)};
    }

  private:
    void add(folder_file file, std::string text) {
        charge(budget_, 3 * sizeof(written_file));
        files_.push_back({file, std::move(text)});
    }

    void write_squares() {
        const budget_room form_room(budget_, row_form::typed_bytes(static_cast<std::size_t>(settings_ref_.bytes)));
        const row_form form(settings_.members());
        auto things = std::span<const conversion::thing_row>(rows_.things);
        auto ground = std::span<const conversion::patch_piece_row>(rows_.ground);
        while (!things.empty() || !ground.empty()) {
            const auto square =
                ground.empty() || (!things.empty() && place_order(things.front().square, ground.front().square) < 0)
                    ? things.front().square
                    : ground.front().square;
            square_rows content;
            while (!things.empty() && things.front().square == square) {
                charge(budget_, 3 * sizeof(std::string_view));
                content.things[static_cast<std::size_t>(things.front().list)].push_back(things.front().text);
                things = things.subspan(1);
            }
            while (!ground.empty() && ground.front().square == square) {
                charge(budget_, 3 * sizeof(std::string_view));
                content.patches.push_back(ground.front().text);
                ground = ground.subspan(1);
            }
            auto& piece = squares_.emplace_back(square, std::nullopt, std::nullopt);
            if (std::ranges::any_of(content.things, [](const auto& list) { return !list.empty(); })) {
                const folder_file name{folder_kind::things, square};
                auto file = write_things(square, map_id_, 0, content, budget_);
                piece.things = read_things_piece(copy_file(file, budget_), square, map_id_, form, budget_);
                add(name, std::move(file));
            }
            if (!content.patches.empty()) {
                const folder_file name{folder_kind::ground, square};
                auto file = write_ground(square, map_id_, content.patches, budget_,
                                         content.things[static_cast<std::size_t>(thing_list::surface)]);
                piece.ground = read_ground_piece(copy_file(file, budget_), square, map_id_, budget_);
                add(name, std::move(file));
            }
        }
    }

    void write_density() {
        auto all = std::span<const conversion::plant_chunk>(rows_.plants);
        while (!all.empty()) {
            const auto first = all.front();
            std::pmr::vector<plant_row> chunks(&rows_.memory);
            while (!all.empty() && all.front().region == first.region && all.front().layer == first.layer) {
                chunks.push_back(all.front().row);
                all = all.subspan(1);
            }
            const auto& layer = settings_.layers().at(static_cast<std::size_t>(first.layer - 1));
            auto file = write_plants(first.region, map_id_, layer, chunks, budget_);
            plants_.push_back({first.region, first.layer,
                               read_plants_piece(copy_file(file, budget_), first.region, map_id_, layer, budget_)});
            add({folder_kind::plants, first.region, first.layer}, std::move(file));
        }
    }

    rows& rows_;
    folder_budget& budget_;
    std::string_view map_id_;
    folder_settings settings_;
    file_ref settings_ref_{};
    std::pmr::vector<square_pieces> squares_{&rows_.memory};
    std::pmr::vector<region_plants> plants_{&rows_.memory};
    std::vector<written_file> files_;
};

std::uint64_t kept_bytes(const converted_folder& result) noexcept {
    auto kept = result.files.capacity() * sizeof(written_file) +
                result.moved_footprints.capacity() * sizeof(footprint_move) +
                result.missing.capacity() * sizeof(missing_count);
    for (const auto& file : result.files)
        kept += file.text.capacity() + 1;
    if (const auto& unnamed = result.unnamed_files)
        for (const auto& name : *unnamed)
            kept += sizeof(std::string) + name.capacity() + 1;
    for (const auto& moved : result.moved_footprints)
        kept += moved.id.capacity() + moved.from.surface_id.capacity() + moved.to.surface_id.capacity() + 3;
    return kept;
}

/// All rows of a map that name things that nobody has, each with its square.
std::shared_ptr<const missing_names> missing_in(map_links* links, const rows& gathered) {
    if (links == nullptr || links->missing.names.empty())
        return nullptr;
    gathered.add_squares(links->missing.names);
    return std::make_shared<const missing_names>(std::move(links->missing));
}

/// Gives every row its square. A map in which rows name nothing or floors were changed is refused with all of them.
void place_rows(rows& gathered, map_links* links) {
    gathered.know(links);
    gathered.order_patches();
    const auto floors = gathered.changed_floors();
    try {
        gathered.route_patches();
        gathered.route_things();
    } catch (conversion::conversion_refused& error) {
        if (error.detail.fault == convert_fault::missing_target) {
            error.detail.missing = missing_in(links, gathered);
            error.detail.floors = floors;
            if (links != nullptr)
                error.detail.cause = links->refused;
        }
        throw;
    }
    const auto missing = missing_in(links, gathered);
    if (!missing && floors) {
        auto answer = failure(convert_fault::changed_floor, "surface", floors->front().id);
        answer.floors = floors;
        throw conversion::conversion_refused(std::move(answer));
    }
    if (!missing)
        return;
    const auto& first = missing->names.front();
    auto answer = failure(convert_fault::missing_target, name_of(first.row), first.name, first.square);
    answer.target = check_target{name_of(first.target), std::string_view(first.target_name)};
    answer.missing = missing;
    answer.floors = floors;
    answer.cause = links->refused;
    throw conversion::conversion_refused(std::move(answer));
}

void add_objects(link_reader& reader, const rows& gathered) {
    const auto text = [](const canonical_object& row, std::string_view member) {
        const auto found = row.find(member);
        return found && *found != "null" ? std::optional(canonical_decoded(*found)) : std::nullopt;
    };
    for (const auto& row : gathered.things) {
        if (row.list != thing_list::placement)
            continue;
        const canonical_object object(row.text);
        const canonical_object binding(object.find("supportBinding").value_or("{}"));
        const auto id = canonical_decoded(object.at("id"));
        const auto asset = text(object, "assetId");
        const auto floor = text(binding, "surfaceId"), room = text(binding, "spaceId");
        reader.add_object({id, asset, floor, room});
    }
}

struct written_map {
    converted_folder folder;
    std::unique_ptr<map_links> links;
};

/// The links stay in the given memory.
written_map write_folder(const open_map& source, std::shared_ptr<const map_lease> lease,
                         const std::shared_ptr<const verified_assets>& models, folder_budget& budget,
                         conversion::conversion_memory& link_memory) {
    budget_scope charge_scope(budget);
    const fp::FpScope scope;
    const budget_room fixed_work(budget, std::uint64_t{64} * 1024);
    const auto& picture = lease->picture();
    rows gathered(scope, budget, *picture.root);
    check_height_field(gathered);
    gathered.check_settings();
    read_tiles(gathered, picture);
    std::unique_ptr<map_links> links;
    std::optional<refusal> not_captured;
    std::optional<std::vector<std::string>> unnamed;
    {
        link_reader reader(budget, link_memory, source);
        const patch_readers readers{gathered, reader};
        for (const auto& patch : picture.root->patches())
            readers.add(patch);
        if (picture.form == root_form::manifest)
            unnamed = read_folder(readers, picture);
        try {
            links = reader.finish(models, [&] { add_objects(reader, gathered); });
        } catch (const refusal_error& error) {
            not_captured = error.detail;
        }
    }
    place_rows(gathered, links.get());
    auto text = gathered.settings();
    converted_files files(gathered, text);
    read_density(gathered, std::move(lease), files.settings());
    auto made = files.finish(models);
    // Whoever cannot place a row or a name knows more about it than the capture that refuses the whole map.
    if (not_captured)
        unreadable(*not_captured, "map", check_subject(*not_captured).view());
    converted_folder result{std::move(made.files), std::move(gathered.moved_footprints),
                            std::move(unnamed),    std::move(links->missing.kinds),
                            links->resting,        made.largest_fanout,
                            made.largest_rule_work};
    charge_scope.keep(kept_bytes(result) + link_memory.held());
    return {std::move(result), std::move(links)};
}

convert_failure check_refusal(const check_failure& error) {
    auto result =
        failure(error.source ? convert_fault::unreadable_source : convert_fault::self_check, {}, {}, error.square);
    result.kind = error.kind;
    result.subject = error.name;
    result.writer = error.file;
    result.reason = error.reason;
    result.target = error.target;
    result.cause = error.cause;
    result.gap = error.gap;
    return result;
}

} // namespace

convert_answer convert_folder(const open_map& source, const std::shared_ptr<const verified_assets>& models,
                              folder_budget& budget, convert_work work) noexcept {
    using clock = std::chrono::steady_clock;
    budget_scope charge_scope(budget);
    try {
        if (models == nullptr)
            return failure(convert_fault::unreadable_source, "models", {});
        const auto lease = std::make_shared<const map_lease>(source.lease());
        const auto start = clock::now();
        conversion::conversion_memory link_memory(budget);
        auto [result, links] = write_folder(source, lease, models, budget, link_memory);
        const auto written = clock::now();
        result.write_time = written - start;
        if (work == convert_work::write_and_check) {
            const auto checked = check_folder(lease, *links, result.files, models, budget);
            if (const auto* error = std::get_if<check_failure>(&checked))
                return check_refusal(*error);
            const auto* unchecked = std::get_if<rooms_not_checked>(&checked);
            result.checked = unchecked != nullptr ? unchecked->report : std::get<check_report>(checked);
            result.check_time = clock::now() - written;
        }
        charge_scope.keep(kept_bytes(result));
        if (result.checked && result.checked->unchecked_rooms > 0)
            return converted_with_unchecked_rooms{std::move(result)};
        return std::move(result);
    } catch (const conversion::conversion_refused& error) {
        return error.detail;
    } catch (const folder_refused& error) {
        return writer_failure(error.detail);
    } catch (const budget_exceeded&) {
        return failure(convert_fault::over_budget, "map", {});
    } catch (const std::bad_alloc&) {
        return failure(convert_fault::out_of_memory, "map", {});
    } catch (...) {
        const auto error = caught_failure({folder_kind::settings});
        return writer_failure(error);
    }
}

} // namespace khaoz::worlddata::map
