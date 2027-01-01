#include "folder_check_files.hpp"

#include "folder_homes.hpp"
#include "folder_name_pages.hpp"
#include "folder_pages.hpp"
#include "folder_pieces.hpp"
#include "folder_refusal.hpp"
#include "folder_settings.hpp"
#include "folder_writing.hpp"
#include "map_json.hpp"
#include "patch_storage.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"

#include <algorithm>
#include <array>
#include <map>
#include <tuple>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map::check {
namespace {

auto order_of(const folder_file& name) { return std::tuple(name.kind, name.place.z, name.place.x, name.n); }

folder_bytes bytes_of_text(std::string_view text) {
    const auto bytes = std::as_bytes(std::span(text));
    return {{bytes.begin(), bytes.end()}};
}

template <typename Value> Value admitted(std::variant<Value, refusal> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<Value>(std::move(result));
}

/// The rows of one list of format 9, put together from all squares.
class row_list {
  public:
    void add(std::string_view row) { text_.append(text_.empty() ? "" : ",").append(row); }
    [[nodiscard]] std::string list() const { return "[" + text_ + "]"; }
    [[nodiscard]] bool empty() const noexcept { return text_.empty(); }

  private:
    std::string text_;
};

/// Without the members that only the folder has, open at its end for more.
std::string opened(const canonical_object& object, std::span<const std::string_view> left_out = {}) {
    std::string text("{");
    for (const auto& member : object.members())
        if (!names_contain(left_out, member.name))
            text.append(text.size() == 1 ? "\"" : ",\"").append(member.name).append("\":").append(member.value);
    return text;
}

void add_member(std::string& object, std::string_view name, std::string_view value) {
    object.append(object.size() == 1 ? "\"" : ",\"").append(name).append("\":").append(value);
}

class old_form {
  public:
    old_form(finished_files& files, fact_list& facts, folder_places& places, const verified_assets* models,
             folder_budget& budget)
        : files_(files), facts_(facts), places_(places), models_(models), budget_(budget),
          start_(read_start_page(bytes_of_text(files.text({folder_kind::world}, std::nullopt)), budget)),
          settings_(bytes_of_text(files.text({folder_kind::settings}, start_.settings)), start_.map_id, budget),
          form_(settings_.members()), patches_(std::make_shared<map_expansion_patches>()),
          layers_(settings_.layers().size()) {}

    reopened_map read() {
        places_.add_settings(settings_);
        settings_facts();
        if (start_.models)
            for (const auto& model : read_models_page(bytes_of_text(files_.text({folder_kind::models}, start_.models)),
                                                      start_.map_id, budget_)
                                         .models)
                places_.add_model({model.prefab ? check_kind::prefab : check_kind::asset, canonical_decoded(model.id)});
        for (const auto& page : start_.ids)
            names(read_ids_page(bytes_of_text(files_.text({folder_kind::ids, {}, page.n}, page.file)), page.n,
                                start_.map_id, budget_),
                  page.n);
        add_buckets(facts_, start_.id_buckets);
        for (const auto& page : start_.numbers)
            numbers({folder_kind::numbers, {}, page.n}, page.file);
        for (const auto& region : start_.regions)
            read_region(region);
        files_.require_all_read();
        return finish();
    }

  private:
    struct layer_rows {
        row_list masks;
        row_list owners;
    };

    void numbers(const folder_file& name, const file_ref& file) {
        const auto page = read_numbers_page(bytes_of_text(files_.text(name, file)), name, start_.map_id, budget_);
        for (const auto& row : page.numbers)
            facts_.add(check_kind::number, {canonical_decoded(row.id), std::to_string(row.number)},
                       values_of(row.square).add(name_of(row.kind)).add(row.kept));
    }
    void names(const ids_page& page, std::int64_t n) {
        for (const auto& row : page.ids) {
            const auto id = canonical_decoded(row.id);
            const auto where = id_buckets_of(id, start_.id_buckets);
            facts_.add(check_kind::id, {id, name_of(row.kind)},
                       values_of(row.square).add(row.kept).add(std::ranges::find(where, n) != where.end()));
        }
    }
    void places(const places_page& page) {
        const auto text = [](std::string_view quoted) { return canonical_decoded(quoted); };
        for (const auto& row : page.places) {
            const auto id = text(row.id), name = text(row.name), role = text(row.role);
            const auto archetype = row.archetype ? std::optional(text(*row.archetype)) : std::nullopt;
            add_place(facts_, {row.kind, id, name, role, archetype, row.enabled, row.at, row.square});
        }
    }
    static fact_values values_of(square_place square) { return fact_values{}.add(square.x).add(square.z); }
    static std::string_view name_of(thing_kind kind) { return thing_kind_names[static_cast<std::size_t>(kind)]; }

    /// What stands in map.json and could stand in a square.
    void settings_facts() {
        const auto stands = [&](std::initializer_list<std::string_view> name) {
            facts_.add(check_kind::square, name, fact_values{}.add("map.json"));
        };
        std::string last;
        for (const auto row : settings_.surfaces()) {
            auto id = canonical_decoded(canonical_object(row).at("id"));
            facts_.add(check_kind::square, {id, "surface"}, fact_values{}.add("map.json").add(last));
            last = std::move(id);
        }
        const auto& members = settings_.members();
        if (const auto water = members.find("water"))
            for (const auto medium : canonical_items(canonical_object(*water).at("media")))
                stands({canonical_decoded(canonical_object(medium).at("key")), "medium"});
        for (const auto& layer : settings_.layers()) {
            const canonical_object row(layer.row);
            const auto id = canonical_decoded(layer.id);
            const auto number = [&](std::string_view name) { return canonical_int64(row.at(name)).value_or(-1); };
            stands({id, "plantLayer"});
            add_layer(facts_, id, {layer.number, number("firstX"), number("firstZ")});
            for (const auto owner : canonical_items(row.find("ownerSupports").value_or("[]"))) {
                const canonical_object name(canonical_object(owner).at("owner"));
                stands({canonical_decoded(name.at("id")), "plantOwner", canonical_inside(name.at("kind")), id});
            }
        }
    }
    /// Where a row stands, under the name that the old map gives it.
    void row_square(thing_list list, const canonical_object& row, square_place square) {
        const auto text = [](const canonical_object& from, std::string_view member) {
            return canonical_decoded(from.at(member));
        };
        const auto stands = [&](std::initializer_list<std::string_view> name) {
            facts_.add(check_kind::square, name, values_of(square));
        };
        const auto kind = thing_list_names[static_cast<std::size_t>(list)];
        switch (list) {
        case thing_list::area:
            stands({text(row, "name"), kind, row.at("order")});
            return;
        case thing_list::transfer: {
            const canonical_object child(canonical_object(row.at("binding")).at("child"));
            stands({text(row, "instanceId"), kind, text(child, "kind"), text(child, "key")});
            return;
        }
        case thing_list::attachment:
            stands({text(row, "placementId"), kind, text(row, "kind"), text(row, "resourceId")});
            return;
        case thing_list::transform:
            stands({text(row, "ownerId"), kind, text(row, "kind")});
            return;
        case thing_list::roof:
            stands({text(row, "id"), kind, text(row, "kind")});
            return;
        case thing_list::plant_owner: {
            const canonical_object owner(row.at("owner"));
            stands({text(owner, "id"), kind, text(owner, "kind"), canonical_decoded(layer_of(row.at("layer")).id)});
            return;
        }
        case thing_list::plant_mask:
            stands({text(row, "id"), kind, canonical_decoded(layer_of(row.at("layer")).id)});
            return;
        default:
            stands({text(row, "id"), kind});
        }
    }

    void read_region(const region_entry& entry) {
        const auto place = entry.place;
        if (entry.reach)
            places_.add_reach(read_reach_page(bytes_of_text(files_.text({folder_kind::reach, place}, entry.reach)),
                                              place, start_.map_id, budget_));
        if (entry.places)
            places(read_places_page(bytes_of_text(files_.text({folder_kind::places, place}, entry.places)), place,
                                    start_.map_id, budget_));
        if (entry.numbers)
            numbers({folder_kind::region_numbers, place}, *entry.numbers);
        if (!entry.region)
            return;
        const auto page = read_region_page(bytes_of_text(files_.text({folder_kind::region, place}, entry.region)),
                                           place, start_.map_id, budget_);
        for (const auto& square : page.squares) {
            places_.add_entry(square.place);
            if (square.things)
                things(square.place, *square.things);
            if (square.ground)
                ground(square.place, *square.ground);
        }
        for (const auto& plants : page.plants)
            chunks({folder_kind::plants, place, plants.n}, plants.file);
    }

    void things(square_place square, const file_ref& file) {
        const square_pieces here{square,
                                 read_things_piece(bytes_of_text(files_.text({folder_kind::things, square}, file)),
                                                   square, start_.map_id, form_, budget_),
                                 {}};
        const auto& piece = *here.things;
        brought(here);
        if (piece.mark != 0)
            // Nothing has been made in the new map yet.
            facts_.add(check_kind::number, {"mark"}, fact_values{}.add(piece.mark));
        for (std::size_t n = 0; n < thing_list_names.size(); ++n) {
            const auto list = static_cast<thing_list>(n);
            const bool of_layer = list == thing_list::plant_owner || list == thing_list::plant_mask;
            for (const auto row : piece.of(list)) {
                places_.add_row(list, row, square,
                                of_layer ? canonical_decoded(layer_of(canonical_object(row).at("layer")).id)
                                         : std::string());
                row_square(list, canonical_object(row), square);
            }
        }
        const auto add = [&](thing_list from, row_list& to) {
            for (const auto row : piece.of(from))
                to.add(row);
        };
        add(thing_list::instance, instances_);
        add(thing_list::transfer, transfers_);
        add(thing_list::attachment, attachments_);
        add(thing_list::transform, transforms_);
        add(thing_list::light, lights_);
        add(thing_list::marker, markers_);
        add(thing_list::roof, roofs_);
        add(thing_list::roof_link, roof_links_);
        add(thing_list::roof_group, roof_groups_);
        add(thing_list::storey, storeys_);
        for (const auto row : piece.of(thing_list::surface))
            add_surface(row);
        add(thing_list::water, water_);
        for (const auto row : piece.of(thing_list::area)) {
            const auto order = canonical_int64(canonical_object(row).at("order"));
            areas_.emplace(order.value_or(0),
                           opened(canonical_object(row), std::array<std::string_view, 1>{"order"}) + "}");
        }
        for (const auto list : {thing_list::plant_owner, thing_list::plant_mask})
            for (const auto row : piece.of(list)) {
                auto& layer = layers_.at(layer_at(canonical_object(row).at("layer")));
                (list == thing_list::plant_mask ? layer.masks : layer.owners)
                    .add(opened(canonical_object(row), std::array<std::string_view, 1>{"layer"}) + "}");
            }
        tile(square, piece);
    }

    /// What the models of the objects in a square bring, by the code that the pages are made with.
    void brought(const square_pieces& square) {
        if (models_ == nullptr)
            return;
        const auto before = budget_.used();
        const auto names = find_names({settings_, start_.settings, {&square, 1}, {}}, *models_, budget_);
        const auto charged = budget_.used() - before;
        for (const auto& name : names.ids)
            if (!name.object.empty())
                places_.add_brought(name);
        budget_.release(charged);
    }

    /// Format 9 has to have the digest over all patches, and nothing that is compared here reads it.
    void add_surface(std::string_view row) {
        surfaces_.add(opened(canonical_object(row)) + R"(,"semanticSha256":""})");
    }

    [[nodiscard]] std::size_t layer_at(std::string_view number) const {
        const auto found = std::ranges::find(settings_.layers(), canonical_int64(number).value_or(0),
                                             [](const settings_layer& layer) { return std::int64_t{layer.number}; });
        return static_cast<std::size_t>(found - settings_.layers().begin());
    }

    [[nodiscard]] const settings_layer& layer_of(std::string_view number) const {
        return settings_.layers().at(layer_at(number));
    }

    void tile(square_place square, const things_piece& piece) {
        row_list placements, spawns, player_spawns;
        for (const auto& [from, to] : {std::pair{thing_list::placement, &placements},
                                       {thing_list::spawn, &spawns},
                                       {thing_list::player_spawn, &player_spawns}})
            for (const auto row : piece.of(from))
                to->add(row);
        const auto text = R"({"placements":)" + placements.list() + R"(,"spawns":)" + spawns.list() +
                          R"(,"playerSpawns":)" + player_spawns.list() + R"(,"sculpt":[]})";
        tiles_.push_back(std::make_shared<const map_tile_content>(
            admitted(parse_map_tile(text, {square.x, square.z}, "converted map", "tile"))));
    }

    void ground(square_place square, const file_ref& file) {
        const auto piece = read_ground_piece(bytes_of_text(files_.text({folder_kind::ground, square}, file)), square,
                                             start_.map_id, budget_);
        for (const auto row : piece.patches) {
            auto patch = std::make_shared<const surface_patch>(row_form::read_patch(row));
            places_.add_patch(*patch, square);
            const auto& key = patch->data().key;
            facts_.add(check_kind::square,
                       {key.surface_id, "patch", std::to_string(key.slot_x), std::to_string(key.slot_z)},
                       values_of(square));
            const auto digest = surface_patch_digest(*patch);
            if (const auto* error = std::get_if<refusal>(&digest))
                reject(*error);
            patches_->rows.push_back({patch.get(), std::get<digest256>(digest)});
            patches_->payloads.push_back(std::move(patch));
        }
    }

    void chunks(const folder_file& name, const file_ref& file) {
        const auto& layer = settings_.layers().at(layer_at(std::to_string(name.n)));
        const auto piece =
            read_plants_piece(bytes_of_text(files_.text(name, file)), name.place, start_.map_id, layer, budget_);
        for (const auto& row : piece.chunks) {
            facts_.add(check_kind::square,
                       {canonical_decoded(layer.id), "plantChunk", std::to_string(row.x), std::to_string(row.z)},
                       values_of(name.place));
            const void* digest = row.sha256.data();
            facts_.add(check_kind::plant_chunk,
                       {canonical_decoded(layer.id), std::to_string(row.x).append(",").append(std::to_string(row.z))},
                       fact_values{}.add(std::string_view(static_cast<const char*>(digest), row.sha256.size())));
        }
    }

    reopened_map finish() {
        std::ranges::sort(patches_->rows, [](const auto& a, const auto& b) {
            return key_compare(a.patch->data().key, b.patch->data().key) < 0;
        });
        auto text = root_text();
        reopened_map result{admitted(open_map::from_memory(text)), {}};
        text = {};
        auto input = std::make_shared<map_expansion_input>(result.map->lease());
        input->tiles = std::move(tiles_);
        input->patches = std::move(patches_);
        result.input = std::move(input);
        return result;
    }

    /// The root of format 9 without its tiles and patches, which stand beside it.
    [[nodiscard]] std::string root_text() {
        constexpr std::array<std::string_view, 9> made_here{"formatVersion",  "squareMetres", "regionSquares",
                                                            "surfaces",       "water",        "prefabs",
                                                            "buildingIntent", "foliage",      "tileSize"};
        const auto& members = settings_.members();
        auto text = opened(members, made_here);
        add_member(text, "formatVersion", "9");
        // A map of format 9 has to name the generated height field, and format 10 has none.
        const auto known = members_of(type_named("MapDocument"));
        add_member(text, "terrain", std::ranges::find(known, "terrain", &table_member::name)->fallback);
        add_member(text, "tileSize", members.find("tileSize").value_or("16"));
        for (const auto row : settings_.surfaces())
            add_surface(row);
        add_member(text, "surfaces", surfaces_.list());
        if (const auto water = members.find("water"))
            add_member(text, "water", opened(canonical_object(*water)) + R"(,"bodies":)" + water_.list() + "}");
        if (const auto prefabs = members.find("prefabs"))
            add_member(text, "prefabs",
                       opened(canonical_object(*prefabs)) + R"(,"instances":)" + instances_.list() +
                           R"(,"transfers":)" + transfers_.list() + R"(,"attachments":)" + attachments_.list() + "}");
        if (const auto intent = members.find("buildingIntent"))
            add_member(text, "buildingIntent",
                       opened(canonical_object(*intent)) + R"(,"roofLinks":)" + roof_links_.list() +
                           R"(,"roofGroups":)" + roof_groups_.list() + R"(,"lights":)" + lights_.list() +
                           R"(,"markers":)" + markers_.list() + R"(,"roofs":)" + roofs_.list() + R"(,"storeys":)" +
                           storeys_.list() + "}");
        // The bare list already asks for a resolver, which a map without models does not have.
        if (!transforms_.empty())
            add_member(text, "nativeResourceTransforms", transforms_.list());
        if (const auto foliage = members.find("foliage"))
            add_member(text, "foliage", foliage_text(*foliage));
        row_list areas;
        for (const auto& [order, row] : areas_)
            areas.add(row);
        add_member(text, "regions", areas.list());
        return text.append("}");
    }

    [[nodiscard]] std::string foliage_text(std::string_view foliage) {
        constexpr std::array<std::string_view, 4> own{"number", "firstX", "firstZ", "ownerSupports"};
        row_list layers;
        std::size_t at = 0;
        for (const auto row : canonical_items(canonical_object(foliage).at("layers"))) {
            auto& rows = layers_.at(at++);
            const canonical_object layer(row);
            for (const auto owner : canonical_items(layer.find("ownerSupports").value_or("[]")))
                rows.owners.add(owner);
            layers.add(opened(layer, own) + R"(,"exceptionMasks":)" + rows.masks.list() + R"(,"ownerSupports":)" +
                       rows.owners.list() + R"(,"chunks":[]})");
        }
        return opened(canonical_object(foliage), std::array<std::string_view, 1>{"layers"}) + R"(,"layers":)" +
               layers.list() + "}";
    }

    finished_files& files_;
    fact_list& facts_;
    folder_places& places_;
    const verified_assets* models_;
    folder_budget& budget_;
    start_page start_;
    folder_settings settings_;
    row_form form_;
    std::vector<tile_cell::content> tiles_;
    std::shared_ptr<map_expansion_patches> patches_;
    std::map<std::int64_t, std::string> areas_;
    std::vector<layer_rows> layers_;
    row_list instances_, transfers_, attachments_, transforms_, lights_, markers_, roofs_, roof_links_, roof_groups_,
        storeys_, surfaces_, water_;
};

} // namespace

text_sizes::text_sizes(std::span<const written_file> files) noexcept {
    for (const auto& file : files) {
        const auto size = file.text.size();
        all += size;
        commas += static_cast<std::uint64_t>(std::ranges::count(file.text, ','));
        largest = std::max(largest, std::uint64_t{size});
        if (file.name.kind == folder_kind::things || file.name.kind == folder_kind::settings)
            rows += size;
    }
}

finished_files::finished_files(std::span<const written_file> files, folder_budget& budget) {
    if (!budget.charge(files.size() * sizeof(entry)))
        throw budget_exceeded{};
    rows_.reserve(files.size());
    for (const auto& file : files)
        rows_.push_back({&file});
    std::ranges::sort(rows_, {}, [](const entry& row) { return order_of(row.file->name); });
}

std::string_view finished_files::text(const folder_file& name, const std::optional<file_ref>& expected) {
    const auto found =
        std::ranges::lower_bound(rows_, order_of(name), {}, [](const entry& row) { return order_of(row.file->name); });
    if (found == rows_.end() || !(found->file->name == name))
        throw folder_refused({folder_fault::missing, name, expected});
    const std::string_view text = found->file->text;
    if (expected) {
        const auto actual = file_ref_of(text);
        if (actual != *expected)
            throw folder_refused(
                {actual.bytes == expected->bytes ? folder_fault::wrong_hash : folder_fault::wrong_length, name,
                 expected, actual.bytes, actual.sha256});
    }
    found->read = true;
    return text;
}

void finished_files::require_all_read() const {
    const auto lost = std::ranges::find(rows_, false, &entry::read);
    if (lost != rows_.end())
        throw folder_refused({folder_fault::other_owner, lost->file->name});
}

reopened_map reopen(finished_files& files, fact_list& facts, folder_places& places, const verified_assets* models,
                    folder_budget& budget) {
    return old_form(files, facts, places, models, budget).read();
}

std::optional<square_place> square_of(std::span<const written_file> files, std::string_view id,
                                      std::span<const std::string_view> kinds) {
    std::optional<square_place> first;
    for (const auto& file : files) {
        if (file.name.kind != folder_kind::ids)
            continue;
        std::string_view rest = file.text;
        while (!rest.empty()) {
            const auto end = std::min(rest.find('\n'), rest.size());
            const auto line = rest.substr(0, end);
            rest.remove_prefix(std::min(end + 1, rest.size()));
            std::array<std::string_view, 5> cells{};
            if (!line.starts_with('[') || canonical_cells(line, cells) < 4 || canonical_decoded(cells[0]) != id)
                continue;
            const auto x = canonical_int64(cells[2]), z = canonical_int64(cells[3]);
            if (!x || !z)
                continue;
            const square_place square{static_cast<std::int32_t>(*x), static_cast<std::int32_t>(*z)};
            if (std::ranges::find(kinds, canonical_inside(cells[1])) != kinds.end())
                return square;
            first = first.value_or(square);
        }
    }
    return first;
}

} // namespace khaoz::worlddata::map::check
