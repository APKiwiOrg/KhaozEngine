#include "folder_page_set.hpp"

#include "building_intent.hpp"
#include "folder_digests.hpp"
#include "folder_homes.hpp"
#include "folder_numbers.hpp"
#include "folder_reach.hpp"
#include "folder_reach_sources.hpp"
#include "folder_refusal.hpp"
#include "folder_writing.hpp"
#include "model_digests.hpp"
#include "normal_form.hpp"
#include "plant_chunk_axis.hpp"
#include "resource_pose.hpp"
#include "root_surfaces.hpp"
#include "scene_capture_checks.hpp"
#include "thing_digests.hpp"
#include "verified_assets.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <bit>
#include <cmath>
#include <deque>
#include <map>
#include <ranges>
#include <set>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct by_place {
    bool operator()(square_place a, square_place b) const noexcept { return place_order(a, b) < 0; }
};

template <typename Row> std::span<const Row> of_square(const std::vector<Row>& rows, square_place square) {
    const auto found = std::ranges::equal_range(rows, square, by_place{}, &Row::square);
    return {found.begin(), found.end()};
}

class page_writer {
  public:
    page_writer(const fp::FpScope& scope, const map_pieces& pieces, std::shared_ptr<const verified_assets> models,
                folder_budget& budget)
        : scope_(scope), pieces_(pieces), budget_(budget), map_id_(pieces.settings.members().at("id")),
          extensions_(scope, pieces, budget), buildings_(std::move(models)),
          names_(find_names(pieces, buildings_.assets(), budget)),
          sources_(scope, pieces, names_, buildings_, budget, &extensions_),
          references_(find_references(pieces, names_, sources_, budget)),
          reach_(find_reach(scope, pieces, sources_, buildings_, budget, &extensions_)) {}

    written_pages write() {
        extensions_.finish(names_);
        read_plants();
        find_paint_floors();
        start_.map_id = map_id_;
        start_.settings = pieces_.settings_file;
        write_models_in_use();
        write_numbers_pages();
        write_regions();
        write_names();
        add({folder_kind::world}, write_start(start_, budget_));
        return {std::move(files_), extensions_.largest(), extensions_.largest_rule_work()};
    }

  private:
    void charge(std::uint64_t bytes) {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
    }
    /// Keeps a page and gives the way in which its parent names it. The text is charged already.
    file_ref add(const folder_file& name, std::string text) {
        // Room for the row and for the older half of its list while it grows.
        charge(3 * sizeof(written_file));
        const auto file = file_ref_of(text);
        files_.push_back({name, std::move(text)});
        return file;
    }
    /// The canonical text of a name that no row holds.
    std::string_view quoted(std::string_view plain) {
        charge(sizeof(std::string) + 2 * plain.size() + 2);
        auto& text = texts_.emplace_back();
        form_writer(scope_, text, member_order::written).text(plain);
        return text;
    }

    void read_plants() {
        for (const auto& plants : pieces_.plants) {
            const auto layers = std::span(pieces_.settings.layers());
            const auto layer = std::ranges::find(layers, plants.layer, &settings_layer::number);
            if (layer == layers.end())
                throw folder_refused({folder_fault::other_owner, {folder_kind::plants, plants.region, plants.layer}});
            charge(3 * sizeof(square_plant_chunk) * plants.piece.chunks.size());
            for (const auto& chunk : plants.piece.chunks)
                chunks_[square_of_chunk(*layer, chunk)].push_back({plants.layer, chunk.x, chunk.z, chunk.sha256});
        }
        for (auto& [square, chunks] : chunks_)
            std::ranges::sort(
                chunks, {}, [](const square_plant_chunk& chunk) { return std::tuple(chunk.layer, chunk.z, chunk.x); });
    }

    void find_paint_floors() {
        std::vector<std::string_view> floors(pieces_.settings.surfaces());
        for (const auto& square : pieces_.squares)
            for (const auto floor : square.of(thing_list::surface)) {
                charge(3 * sizeof(std::string_view));
                floors.push_back(floor);
            }
        paint_ = paint_floors_of(floors);
    }

    void write_models_in_use() {
        std::set<std::string, ordinal_less> assets, prefabs;
        const auto use = [&](std::set<std::string, ordinal_less>& names, std::string name) {
            // A name with its node of the set.
            constexpr std::uint64_t node = 96;
            if (const auto [at, added] = names.insert(std::move(name)); added)
                charge(node + at->capacity());
        };
        for (std::size_t at = 0; at < pieces_.squares.size(); ++at) {
            const auto& square = pieces_.squares[at];
            for (const auto row : square.of(thing_list::placement))
                if (const auto asset = canonical_object(row).find("assetId"); asset && *asset != "\"\"")
                    use(assets, canonical_decoded(*asset));
            for (const auto row : square.of(thing_list::instance))
                if (const canonical_object building(row); !building.is_true("removed"))
                    use(prefabs, canonical_decoded(building.at("resourceId")));
            for (const auto& building : sources_.buildings(at))
                for (const auto& model : building.models)
                    use(assets, model);
        }
        model_digests digests(scope_, buildings_.assets());
        for (const auto& prefab : prefabs)
            if (const auto* definition = buildings_.assets().find_prefab(prefab))
                for (const auto asset : digests.assets_in(*definition))
                    use(assets, std::string(asset));
        const auto count = assets.size() + prefabs.size();
        const budget_room room(budget_, count * sizeof(model_entry));
        std::vector<model_entry> models;
        models.reserve(count);
        for (const auto& asset : assets)
            models.push_back({quoted(asset), digest_bytes<short_digest>(digests.asset_boxes(asset)),
                              digest_bytes<short_digest>(digests.asset_solid(asset)), false});
        for (const auto& prefab : prefabs)
            models.push_back({quoted(prefab), digest_bytes<short_digest>(digests.prefab_boxes(prefab)),
                              digest_bytes<short_digest>(digests.prefab_solid(prefab)), true});
        if (!models.empty())
            start_.models = add({folder_kind::models}, write_models(map_id_, models, budget_));
    }

    void write_numbers_pages() {
        const auto file_of = [](std::int64_t number) -> folder_file {
            if (const auto given = given_by(number))
                return {folder_kind::region_numbers, region_of(given->square)};
            return {folder_kind::numbers, {}, number / page_numbers};
        };
        // Two squares of one region give numbers that do not stand together.
        std::map<square_place, std::vector<number_entry>, by_place> regions;
        std::map<std::int64_t, std::vector<number_entry>> pages;
        for (const auto& number : names_.numbers) {
            const auto file = file_of(number.number);
            if (file.kind == folder_kind::numbers)
                pages[file.n].push_back(number);
            else
                regions[file.place].push_back(number);
        }
        for (const auto& [region, numbers] : regions) {
            const folder_file name{folder_kind::region_numbers, region};
            regions_[region].numbers = add(name, write_numbers(name, map_id_, numbers, budget_));
        }
        for (const auto& [n, numbers] : pages) {
            const folder_file name{folder_kind::numbers, {}, n};
            start_.numbers.push_back({n, add(name, write_numbers(name, map_id_, numbers, budget_))});
        }
    }

    void write_regions() {
        std::map<square_place, std::vector<square_place>, by_place> squares;
        {
            std::set<square_place, by_place> all;
            for (const auto& square : pieces_.squares)
                all.insert(square.place);
            for (const auto& [square, chunks] : chunks_)
                all.insert(square);
            for (const auto& row : reach_.rows)
                all.insert(row.square);
            extensions_.each_square([&](square_place destination) {
                if (!all.contains(destination)) {
                    charge(3 * sizeof(square_entry) + 16 * sizeof(void*));
                    all.insert(destination);
                }
            });
            for (const auto square : all)
                squares[region_of(square)].push_back(square);
        }
        for (const auto& plants : pieces_.plants)
            squares.try_emplace(plants.region);
        for (const auto& [region, inside] : squares)
            write_region_pages(region, inside);
        for (auto& [region, entry] : regions_) {
            entry.place = region;
            start_.regions.push_back(entry);
        }
    }

    void write_region_pages(square_place region, const std::vector<square_place>& squares) {
        region_page page;
        std::vector<reach_entry> things;
        std::vector<name_entry> names;
        std::vector<place_entry> places;
        std::deque<std::string> digests;
        std::vector<placed_digest> placed;
        for (const auto square : squares) {
            square_entry entry{};
            entry.place = square;
            if (const auto own = own_digests(square, entry, places)) {
                digests.push_back(*own);
                placed.push_back({square, digests.back()});
            }
            const auto reached = of_square(reach_.rows, square);
            things.insert(things.end(), reached.begin(), reached.end());
            const auto named = of_square(references_, square);
            names.insert(names.end(), named.begin(), named.end());
            entry.reach = digest_of_reach(reached);
            page.squares.push_back(entry);
        }
        const auto layers = std::ranges::equal_range(pieces_.plants, region, by_place{}, &region_plants::region);
        for (const auto& plants : layers)
            page.plants.push_back({plants.layer, file_ref_of(plants.piece.file.text())});
        auto& row = regions_[region];
        if (!placed.empty())
            row.digest = digest_bytes<digest256>(region_digest(scope_, region, placed));
        if (!page.squares.empty() || !page.plants.empty())
            row.region = add({folder_kind::region, region}, write_region(region, map_id_, page, budget_));
        auto reach = extensions_.write_region_reach(region, map_id_, squares, things, names);
        if (!reach.empty())
            row.reach = add({folder_kind::reach, region}, std::move(reach));
        if (!places.empty()) {
            std::ranges::sort(places, [](const place_entry& a, const place_entry& b) { return page_before(a, b); });
            row.places = add({folder_kind::places, region}, write_places(region, map_id_, places, budget_));
        }
    }

    /// Fills what a square owns, and gives its digest when it has any.
    std::optional<std::string> own_digests(square_place square, square_entry& entry, std::vector<place_entry>& places) {
        square_rows rows;
        std::optional<budget_room> room;
        const auto found = std::ranges::lower_bound(pieces_.squares, square, by_place{}, &square_pieces::place);
        if (found != pieces_.squares.end() && found->place == square) {
            room.emplace(budget_, rows_room(*found));
            rows = rows_of(*found);
            if (found->things)
                entry.things = file_ref_of(found->things->file.text());
            if (found->ground)
                entry.ground = file_ref_of(found->ground->file.text());
            add_places(*found, sources_.buildings(static_cast<std::size_t>(found - pieces_.squares.begin())), places);
        }
        if (const auto plants = chunks_.find(square); plants != chunks_.end())
            rows.chunks = plants->second;
        const auto kinds = digest_square_kinds(scope_, rows, paint_);
        bool any = false;
        for (std::size_t kind = 0; kind < kinds.size(); ++kind)
            if (const auto& digest = kinds[kind]) {
                entry.digests[kind] = digest_bytes<short_digest>(*digest);
                any = true;
            }
        return any ? std::optional(square_digest(scope_, square, kinds)) : std::nullopt;
    }

    std::optional<short_digest> digest_of_reach(std::span<const reach_entry> rows) const {
        std::vector<reach_row> texts;
        std::deque<std::string> kept;
        for (const auto& row : rows) {
            const auto kind =
                row.patch ? std::string_view("patch") : thing_kind_names[static_cast<std::size_t>(row.kind)];
            const auto& name = kept.emplace_back(std::string("\"").append(kind).append("\""));
            const auto& digest = kept.emplace_back(std::string("\"").append(hex_text(row.digest)).append("\""));
            texts.push_back({name, row.id, row.anchor, row.owner, digest});
        }
        const auto digest = reach_digest(scope_, texts);
        return digest ? std::optional(digest_bytes<short_digest>(*digest)) : std::nullopt;
    }

    void add_place(const place_entry& place, std::vector<place_entry>& places) {
        charge(3 * sizeof(place_entry));
        places.push_back(place);
    }

    /// Where a pose takes a point of its own. A pose that is not there changes nothing.
    [[nodiscard]] place_entry::point moved(const prefab_vector& at,
                                           const std::optional<effective_transform>& pose) const {
        if (!pose)
            return {at.x, at.y, at.z};
        const auto stands = scene_value(compose_pose(scope_, *pose, {at.x, at.y, at.z, 0, 1}));
        return {stands.x, stands.y, stands.z};
    }

    void add_places(const square_pieces& square, std::span<const standing_parts> buildings,
                    std::vector<place_entry>& places) {
        constexpr std::string_view nothing = R"("")";
        const typed_rows<building_intent_block> typed(sources_.form(), square, thing_list::marker, budget_);
        const auto markers = square.of(thing_list::marker);
        for (std::size_t at = 0; at < markers.size(); ++at)
            at_row(square.row_of(thing_list::marker, at), [&] {
                const canonical_object row(markers[at]);
                const auto& marker = typed->data().markers[at];
                add_place({square.place, place_kind::marker, marker.enabled, row.at("id"), row.at("name"),
                           row.at("role"), row.find("archetypeId"),
                           moved(marker.position, sources_.pose("Marker", marker.id))},
                          places);
            });
        for (const auto& building : buildings)
            for (const auto& marker : building.markers)
                add_place({square.place, place_kind::marker, marker.enabled, quoted(marker.id), quoted(marker.name),
                           quoted(marker.role),
                           marker.archetype ? std::optional(quoted(*marker.archetype)) : std::nullopt,
                           moved(marker.position, marker.pose)},
                          places);
        for (const auto text : square.of(thing_list::spawn))
            add_spawn(square.place, place_kind::spawn, canonical_object(text), places);
        for (const auto text : square.of(thing_list::player_spawn))
            add_spawn(square.place, place_kind::player_spawn, canonical_object(text), places);
        for (const auto text : square.of(thing_list::area))
            add_place({square.place, place_kind::area, true, nothing, canonical_object(text).at("name"), nothing,
                       std::nullopt, std::nullopt},
                      places);
    }

    void add_spawn(square_place square, place_kind kind, const canonical_object& row,
                   std::vector<place_entry>& places) {
        constexpr std::string_view nothing = R"("")";
        const auto number = [&](std::string_view name) {
            float value = 0;
            if (json::parse_number(scope_, row.at(name), value) != json::number_status::parsed)
                throw json::read_error{};
            return double{value};
        };
        add_place({square, kind, row.is_true("enabled"), row.at("id"), nothing, nothing,
                   kind == place_kind::spawn ? std::optional(row.at("archetypeId")) : std::nullopt,
                   place_entry::point{number("x"), std::nullopt, number("z")}},
                  places);
    }

    void write_names() {
        // The smallest power of two with at most this many names for each page on average.
        constexpr std::size_t names_a_page = 2048;
        const auto in_rows = [](const home_row& home) { return home.object.empty(); };
        const auto count = static_cast<std::size_t>(std::ranges::count_if(names_.ids, in_rows));
        const auto pages = (count + names_a_page - 1) / names_a_page;
        start_.id_buckets = static_cast<std::int32_t>(std::bit_ceil(std::max<std::size_t>(pages, 1)));
        std::map<std::int32_t, std::vector<id_entry>> buckets;
        for (const auto& home : names_.ids | std::views::filter(in_rows))
            buckets[id_bucket_of(canonical_decoded(std::string("\"").append(home.group).append("\"")),
                                 start_.id_buckets)]
                .push_back(home.entry);
        for (const auto& [n, ids] : buckets)
            start_.ids.push_back({n, add({folder_kind::ids, {}, n}, write_ids(n, map_id_, ids, budget_))});
    }

    const fp::FpScope& scope_;
    const map_pieces& pieces_;
    folder_budget& budget_;
    std::string_view map_id_;
    folder_reach_sources extensions_;
    folder_buildings buildings_;
    name_table names_;
    page_sources sources_;
    std::vector<name_entry> references_;
    reach_rows reach_;
    std::map<square_place, std::vector<square_plant_chunk>, by_place> chunks_;
    paint_floors paint_;
    std::map<square_place, region_entry, by_place> regions_;
    start_page start_{};
    std::deque<std::string> texts_;
    std::vector<written_file> files_;
};

} // namespace

folder_answer<std::vector<written_file>>
write_pages(const map_pieces& pieces, std::shared_ptr<const verified_assets> models, folder_budget& budget) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_answer<std::vector<written_file>> {
        auto result = write_pages_with_report(pieces, std::move(models), budget);
        if (const auto* failed = std::get_if<folder_failure>(&result))
            return *failed;
        return std::move(std::get<written_pages>(result).files);
    });
}

folder_answer<written_pages> write_pages_with_report(const map_pieces& pieces,
                                                     std::shared_ptr<const verified_assets> models,
                                                     folder_budget& budget) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_answer<written_pages> {
        if (models == nullptr)
            return folder_failure{folder_fault::missing_target, {folder_kind::models}};
        budget_scope charged(budget);
        const fp::FpScope scope;
        auto result = page_writer(scope, pieces, std::move(models), budget).write();
        std::uint64_t kept = 0;
        for (const auto& file : result.files)
            kept += file.text.capacity() + sizeof(written_file);
        charged.keep(kept);
        return result;
    });
}

} // namespace khaoz::worlddata::map
