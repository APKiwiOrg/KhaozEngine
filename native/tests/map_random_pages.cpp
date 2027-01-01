#include "map_random_pages.hpp"

#include "worlddata/map/folder_check_files.hpp"
#include "worlddata/map/folder_pieces.hpp"
#include "worlddata/map/normal_form.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/root_table.hpp"
#include "worlddata/map/scene_generation.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <optional>
#include <set>
#include <span>
#include <string_view>
#include <vector>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

folder_bytes bytes_of(std::string_view text) {
    const auto view = std::as_bytes(std::span(text));
    return {{view.begin(), view.end()}};
}

void write_square(form_writer& out, square_place square) {
    out.integer(square.x);
    out.integer(square.z);
}

void write_entry(form_writer& out, const square_entry* entry) {
    if (entry == nullptr) {
        out.null();
        return;
    }
    out.array([&] {
        for (const auto& digest : entry->digests) {
            if (digest)
                out.text(hex_text(*digest));
            else
                out.null();
        }
        if (entry->reach)
            out.text(hex_text(*entry->reach));
        else
            out.null();
    });
}

void write_back(form_writer& out, const back_entry& edge) {
    out.array([&] {
        write_square(out, edge.square);
        out.integer(static_cast<std::int64_t>(edge.target_kind));
        out.text(edge.target_id);
        out.integer(static_cast<std::int64_t>(edge.source_kind));
        out.text(edge.source_id);
        write_square(out, edge.source_square);
    });
}

void write_plant(form_writer& out, const plant_entry& plant) {
    out.array([&] {
        write_square(out, plant.square);
        write_square(out, plant.home);
        out.integer(plant.layer);
        out.integer(static_cast<std::int64_t>(plant.kind));
        out.text(plant.id);
        out.number(plant.bounds.min_x);
        out.number(plant.bounds.min_z);
        out.number(plant.bounds.max_x);
        out.number(plant.bounds.max_z);
        if (plant.mask_id)
            out.text(*plant.mask_id);
        else
            out.null();
    });
}

std::shared_ptr<const scene_generation> capture_pieces(std::span<const written_file> files,
                                                       const std::shared_ptr<const verified_assets>& models) {
    folder_budget budget;
    conversion::conversion_memory memory(budget);
    check::finished_files input(files, budget);
    check::fact_list facts(memory);
    check::folder_places places(memory);
    const auto reopened = check::reopen(input, facts, places, models.get(), budget);
    const auto& root = *reopened.map->lease().picture().root;
    constexpr std::array<std::string_view, 4> piece_fields{"placements", "spawns", "playerSpawns", "surfacePatches"};
    constexpr std::array<std::string_view, 4> row_fields{"placement", "spawn", "playerSpawn", "patch"};
    std::array<std::vector<std::string_view>, piece_fields.size()> authored;
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::things && file.name.kind != folder_kind::ground)
            continue;
        folder_lines(file.text, file.name, R"("yard")").for_each([&](std::string_view text, std::uint64_t) {
            const canonical_object row(text);
            for (std::size_t index = 0; index < row_fields.size(); ++index)
                if (const auto value = row.find(row_fields[index]))
                    authored[index].push_back(*value);
        });
    }
    const khaoz::fp::FpScope scope;
    std::string document;
    form_writer out(scope, document, member_order::written);
    std::vector<form_writer::member> fields;
    for (const auto& member : members_of(type_named("MapDocument"))) {
        if (std::ranges::find(piece_fields, member.name) == piece_fields.end())
            if (const auto value = root.member(member.name))
                fields.emplace_back(member.name, [&, value] { out.copy(*value); });
    }
    for (std::size_t index = 0; index < piece_fields.size(); ++index)
        fields.emplace_back(piece_fields[index], [&, index] {
            out.array([&] {
                for (const auto row : authored[index])
                    out.encoded(row);
            });
        });
    out.object(std::move(fields));
    auto opened = open_map::from_memory(document);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    auto result = scene_generation::capture(*std::get<std::unique_ptr<open_map>>(opened), models);
    const auto* failure = std::get_if<scene_capture_failure>(&result);
    CAPTURE(failure ? static_cast<unsigned>(failure->status) : 0U);
    CAPTURE(failure && failure->detail ? static_cast<unsigned>(failure->detail->reason) : 0U);
    CAPTURE(failure && failure->detail ? failure->detail->entity_id().view() : std::string_view{});
    CAPTURE(failure && failure->detail ? failure->detail->field_path().view() : std::string_view{});
    REQUIRE(failure == nullptr);
    return std::get<std::shared_ptr<const scene_generation>>(std::move(result));
}

} // namespace

pages::pages(std::span<const written_file> files, const std::shared_ptr<const verified_assets>& models)
    : scene_(capture_pieces(files, models)) {
    folder_budget budget;
    const auto header = std::ranges::find(files, folder_file{folder_kind::world}, &written_file::name);
    REQUIRE(header != files.end());
    start_ = read_start_page(bytes_of(header->text), budget);
    index_pieces(files);
    for (const auto& file : files) {
        if (file.name.kind == folder_kind::settings)
            settings_ = std::make_unique<const folder_settings>(bytes_of(file.text), start_.map_id, budget);
        else if (file.name.kind == folder_kind::models)
            models_ = read_models_page(bytes_of(file.text), start_.map_id, budget);
        else if (file.name.kind == folder_kind::region)
            regions_.emplace(file.name.place,
                             read_region_page(bytes_of(file.text), file.name.place, start_.map_id, budget));
        if (file.name.kind == folder_kind::reach)
            reaches_.emplace(file.name.place,
                             read_reach_page(bytes_of(file.text), file.name.place, start_.map_id, budget));
    }
    REQUIRE(settings_ != nullptr);
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::plants)
            continue;
        const auto at = std::ranges::find(settings_->layers(), file.name.n, &settings_layer::number);
        REQUIRE(at != settings_->layers().end());
        const auto piece = read_plants_piece(bytes_of(file.text), file.name.place, start_.map_id, *at, budget);
        for (const auto& chunk : piece.chunks)
            chunks_.push_back({canonical_decoded(at->id), {chunk.x, chunk.z}, square_of_chunk(*at, chunk)});
    }
}

const square_entry* pages::entry(place square) const {
    const auto found = regions_.find(region_of(square));
    return found == regions_.end() ? nullptr : found->second.square(square);
}

const reach_page* pages::reach(place square) const {
    const auto found = reaches_.find(region_of(square));
    return found == reaches_.end() ? nullptr : &found->second;
}

std::map<std::string, short_digest, std::less<>> pages::incoming(place square) const {
    std::map<std::string, short_digest, std::less<>> result;
    if (const auto* page = reach(square))
        for (const auto& row : page->things_of(square)) {
            if (row.owner == square)
                continue;
            const auto kind = row.patch ? "patch" : thing_kind_names[static_cast<std::size_t>(row.kind)];
            std::string key = std::string(kind) + ":" + canonical_decoded(row.id);
            if (row.patch)
                key += row.anchor;
            result.emplace(std::move(key), row.digest);
        }
    return result;
}

std::optional<short_digest> pages::reach_digest(place square) const {
    const auto* found = entry(square);
    return found ? found->reach : std::nullopt;
}

digest_snapshot pages::edit_digests() const {
    digest_snapshot state;
    const auto add_home = [&](std::string key, place home) {
        state.homes.emplace(std::move(key), digest_square{home.x, home.z});
    };
    for (const auto& [name, thing] : objects_)
        add_home(name, thing.home);
    for (const auto& [name, patch] : patches_)
        add_home(edit_subject_key("Patch", name), patch.home);
    for (const auto& [name, key] : scene_->native().records) {
        const auto found = patches_.find(scene_patch_id(key));
        if (found != patches_.end())
            add_home(edit_subject_key("Record", name), found->second.home);
    }
    for (const auto& [name, home] : mask_homes_)
        add_home(edit_subject_key("PlantMask", name), home);
    for (const auto& [region, page] : regions_)
        for (const auto& square : page.squares)
            state.squares.emplace(digest_square{square.place.x, square.place.z}, square.digests);
    state.settings = settings_->digest();
    return state;
}

std::string pages::window(place square) const {
    const khaoz::fp::FpScope scope;
    std::string bytes;
    auto hash = digest_stream("");
    form_writer out(scope, bytes, member_order::written, hash);

    // Map folder format section 5. Start at the window and its incoming owners, then follow its dependencies.
    std::set<place, square_order> owners{square};
    out.array([&] {
        out.text(settings_->walk_digest());
        if (models_)
            for (const auto& model : models_->models) {
                out.encoded(model.id);
                out.text(hex_text(model.boxes));
                out.text(hex_text(model.solid));
            }
        if (const auto* page = reach(square))
            for (const auto& incoming : page->things_of(square))
                owners.insert(incoming.owner);

        auto loaded = owners;
        std::vector<place> pending(owners.begin(), owners.end());
        for (std::size_t next = 0; next < pending.size(); ++next) {
            const auto owner = pending[next];
            if (const auto* page = reach(owner)) {
                for (const auto& edge : page->backs_of(owner)) {
                    write_back(out, edge);
                    if (edge.source_kind != thing_kind::instance && loaded.insert(edge.source_square).second)
                        pending.push_back(edge.source_square);
                }
                for (const auto& plant : page->plants_of(owner)) {
                    write_plant(out, plant);
                    if (loaded.insert(plant.home).second)
                        pending.push_back(plant.home);
                }
                for (const auto& reference : page->names_of(owner)) {
                    if (loaded.insert(reference.owner).second)
                        pending.push_back(reference.owner);
                    out.array([&] {
                        write_square(out, owner);
                        out.integer(static_cast<std::int64_t>(reference.kind));
                        out.text(reference.id);
                        write_square(out, reference.owner);
                    });
                }
            }
        }
        for (const auto target : loaded) {
            out.array([&] {
                write_square(out, target);
                write_entry(out, entry(target));
            });
        }
        const std::vector<place> starting(loaded.begin(), loaded.end());
        write_seats(out, *scene_, square, starting);
    });
    out.flush();
    return hex_text(hash.digest());
}

} // namespace map_random
