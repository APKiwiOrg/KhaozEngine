#pragma once

#include "map_folder_copy.hpp"
#include "map_prefab_inventory_trace.hpp"

#include "worlddata/map/folder_page_set.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/verified_assets.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <map>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

inline folder_bytes folder_bytes_of(std::string_view text) {
    const auto bytes = std::as_bytes(std::span(text));
    return {{bytes.begin(), bytes.end()}};
}

/// The pieces of a map, found by their names in the folder and read without a single page.
class loose_pieces {
  public:
    explicit loose_pieces(const std::filesystem::path& folder)
        : settings_bytes_(folder_bytes_of(read_bytes(folder / "map.json"))),
          id_(value_of(canonical_line(settings_bytes_.text()), "id")), settings_(settings_bytes_, id_, budget_),
          form_(settings_.members()) {
        const auto less = [](square_place a, square_place b) { return place_order(a, b) < 0; };
        std::map<square_place, square_pieces, decltype(less)> squares(less);
        for (const auto& entry : std::filesystem::directory_iterator(folder / "pieces")) {
            const auto name = entry.path().filename().string();
            const auto parts = split(std::string_view(name).substr(2, name.find('.') - 2), '_');
            const square_place at{number(parts[0]), number(parts[1])};
            auto file = folder_bytes_of(read_bytes(entry.path()));
            if (name.ends_with(".plants.jsonl")) {
                const auto n = number(split(name, '.')[1].substr(1));
                const auto layers = std::span(settings_.layers());
                const auto layer = std::ranges::find(layers, n, &settings_layer::number);
                REQUIRE(layer != layers.end());
                plants_.push_back({at, n, read_plants_piece(std::move(file), at, id_, *layer, budget_)});
                continue;
            }
            auto& square = squares[at];
            square.place = at;
            if (name.ends_with(".things.jsonl"))
                square.things = read_things_piece(std::move(file), at, id_, form_, budget_);
            else
                square.ground = read_ground_piece(std::move(file), at, id_, budget_);
        }
        for (auto& [at, square] : squares)
            squares_.push_back(std::move(square));
        std::ranges::sort(plants_, [](const region_plants& a, const region_plants& b) {
            return a.region != b.region ? place_order(a.region, b.region) < 0 : a.layer < b.layer;
        });
    }

    [[nodiscard]] map_pieces pieces() const {
        return {settings_, {sha256(settings_bytes_.bytes), settings_bytes_.bytes.size()}, squares_, plants_};
    }

  private:
    folder_budget budget_;
    folder_bytes settings_bytes_;
    std::string id_;
    folder_settings settings_;
    row_form form_;
    std::vector<square_pieces> squares_;
    std::vector<region_plants> plants_;
};

inline std::string hash_of(std::string_view text) { return hex_text(sha256(std::as_bytes(std::span(text)))); }

/// The checked models that a map names, out of the folder of a public map.
inline std::shared_ptr<const verified_assets> models_for(const open_map_result& opened, std::string_view name) {
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
    auto verified = verify_assets(map_prefab_inventory_trace::source(*lease.picture().root, name));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    return std::get<std::shared_ptr<const verified_assets>>(std::move(verified));
}

/// The checked models of a public map.
inline std::shared_ptr<const verified_assets> models_of(std::string_view name) {
    return models_for(open_map::from_folder(std::string("fixtures/map/maps/").append(name).append("/tiled")), name);
}
inline std::shared_ptr<const verified_assets> models_named_by(const std::string& whole, std::string_view folder) {
    return models_for(open_map::from_memory(whole), folder);
}

/// The models of the yard after somebody has edited these files, or the manifest itself, and has put their hashes into
/// the manifest again. A new file needs a manifest that has it already.
inline std::shared_ptr<const verified_assets>
yard_models_with(const std::map<std::string_view, std::string>& edited_files) {
    const auto place = [](std::string_view path) { return std::filesystem::path("fixtures/map/maps/yard") / path; };
    const auto file = [&](std::string_view path) { return read_bytes(place(path)); };
    constexpr std::string_view root = "assets/manifest";
    const auto rows = edited_files.find(root);
    auto manifest = rows == edited_files.end() ? file(root) : rows->second;
    for (const auto& [path, text] : edited_files)
        if (path != root && std::filesystem::exists(place(path)))
            manifest = changed(std::move(manifest), {hash_of(file(path)), hash_of(text)});
    const auto manifest_hash = hash_of(manifest);
    const std::array roots{std::optional(asset_reference_input{"manifest", root, manifest_hash, 1})};
    auto verified = verify_assets(map_prefab_inventory_trace::graph(roots, [&](const asset_reference& row) {
        const auto edited = edited_files.find(row.path);
        return row.path == root ? manifest : edited == edited_files.end() ? file(row.path) : edited->second;
    }));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(verified));
    return std::get<std::shared_ptr<const verified_assets>>(std::move(verified));
}

/// The text with every one of these parts replaced.
inline std::string changed_everywhere(std::string text, const text_change& change) {
    auto at = text.find(change.from);
    REQUIRE(at != std::string::npos);
    for (; at != std::string::npos; at = text.find(change.from, at + change.to.size()))
        text.replace(at, change.from.size(), change.to);
    return text;
}

/// The map with the digest that a save writes for each floor.
inline std::string with_floor_digests(std::string text) {
    const auto opened = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(opened));
    const auto lease = std::get<std::unique_ptr<open_map>>(opened)->lease();
    const auto& root = *lease.picture().root;
    const khaoz::fp::FpScope scope;
    std::size_t next = 0;
    for (const auto& surface : root.surfaces()) {
        const auto id = surface.id.value_or("");
        std::vector<patch_digest> patches;
        for (const auto& patch : root.patches())
            if (patch.data().key.surface_id == id)
                patches.push_back({patch.data().key, std::get<digest256>(surface_patch_digest(patch))});
        const auto digest = surface_digest(surface, patch_list_text(std::move(patches), scope), scope);
        constexpr std::string_view member = R"("semanticSha256":")";
        const auto row = text.find("{\"id\":\"" + id + "\",\"frame\":", next);
        REQUIRE(row != std::string::npos);
        const auto at = text.find(member, row) + member.size();
        text.replace(at, text.find('"', at) - at, digest.value_or(""));
        next = at;
    }
    return text;
}

using written_files = std::vector<written_file>;

/// The pages of the pieces as they stand in a folder now.
inline folder_answer<written_files> pages_of(const std::filesystem::path& folder,
                                             const std::shared_ptr<const verified_assets>& models) {
    const loose_pieces pieces(folder);
    folder_budget budget;
    return write_pages(pieces.pieces(), models, budget);
}

/// The pages that say where things reach and where names stand, by their paths. The others hold the digests of squares.
inline std::map<std::string, std::string> pages_without_digests(const folder_answer<written_files>& answer) {
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        FAIL(describe(*failure));
    std::map<std::string, std::string> pages;
    for (const auto& [name, text] : std::get<written_files>(answer))
        if (name.kind != folder_kind::world && name.kind != folder_kind::region)
            pages.emplace(folder_path(name).value_or(""), text);
    return pages;
}

/// The rows of a page that hold a text.
inline std::vector<std::string_view> rows_with(const folder_answer<written_files>& answer, folder_kind kind,
                                               std::string_view part) {
    const auto* files = std::get_if<written_files>(&answer);
    REQUIRE(files != nullptr);
    std::vector<std::string_view> rows;
    for (const auto& file : *files)
        if (file.name.kind == kind)
            for (const auto row : split(file.text, '\n'))
                if (row.find(part) != std::string_view::npos)
                    rows.push_back(row);
    return rows;
}

/// The support of the decks of the yard with a chain far to the west on a floor of the world.
inline std::string deck_with_beam(std::string_view floor) {
    const auto vertex = [&](std::string_view x) {
        return std::string(R"({"vertex":{"surfaceId":")")
            .append(floor)
            .append(R"(","address":{"x":")")
            .append(x)
            .append(R"(","z":"0","d":1}},"heightUnits":0})");
    };
    const auto slot = [&](std::string_view n) {
        return std::string(R"(,{"path":"/patches/0/records/0/vertices/)")
            .append(n)
            .append(R"(/vertex/surfaceId","target":{"scope":"World","kind":"Surface","id":")")
            .append(floor)
            .append("\"}}");
    };
    const auto beam = std::string(R"("records":[{"type":"chain","id":"beam","kind":1,"sourcePatch":null,"vertices":[)")
                          .append(vertex("-70"))
                          .append(",")
                          .append(vertex("-69"))
                          .append("]}]");
    auto text = changed(read_bytes("fixtures/map/maps/yard/assets/deck-support"), {R"("records":[])", beam});
    text.insert(text.rfind("]}"), slot("0") + slot("1"));
    return text;
}

} // namespace khaoz::worlddata::map::test_folder
