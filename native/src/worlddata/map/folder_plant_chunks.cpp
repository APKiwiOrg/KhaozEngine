#include "folder_plant_chunks.hpp"

#include "answer_errors.hpp"
#include "canonical_text.hpp"
#include "folder_refusal.hpp"
#include "root_surfaces.hpp"
#include "scene_bounds.hpp"
#include "scene_capture_checks.hpp"

#include <algorithm>
#include <limits>
#include <ranges>
#include <tuple>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::string chunk_id(std::string_view layer, foliage::coord key) {
    return std::string(layer).append("/").append(std::to_string(key.x)).append("/").append(std::to_string(key.z));
}

constexpr auto by_place = [](const plant_row& row) { return std::pair(row.z, row.x); };

} // namespace

std::uint64_t folder_plant_chunks::bytes_of(const foliage::layer& layer) noexcept {
    return sizeof(foliage::layer) + layer.models.size() * sizeof(foliage::model) +
           layer.allowed_materials.size() * sizeof(std::uint16_t) + layer.materials.size() * sizeof(foliage::material) +
           layer.ordinals.size() * sizeof(foliage::compatibility_ordinal) + layer.rules.size() * sizeof(foliage::rule) +
           layer.masks.size() * sizeof(foliage::mask) + layer.owners.size() * sizeof(foliage::owner_support);
}

folder_plant_chunks::folder_plant_chunks(const map_folder& map, const map_root& root, const asset_graph& assets,
                                         folder_reading& reading, folder_budget& budget)
    : map_(map), assets_(assets), reading_(reading), budget_(budget) {
    const auto* foliage = root.foliage();
    if (foliage == nullptr)
        return;
    const auto& settings = map.settings().layers();
    std::uint64_t bytes = foliage->layers.size() * sizeof(known_layer);
    for (const auto& layer : foliage->layers)
        bytes += bytes_of(layer);
    budget_scope kept(budget_);
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    layers_.reserve(foliage->layers.size());
    for (const auto& layer : foliage->layers) {
        const auto row = std::ranges::find_if(
            settings, [&](const settings_layer& one) { return canonical_decoded(one.id) == layer.id; });
        if (row == settings.end())
            throw folder_refused({folder_fault::malformed, {folder_kind::settings}});
        layers_.emplace_back(known_layer{layer, &*row, std::nullopt}).raster.number = row->number;
    }
    kept.keep(bytes);
    charged_ = bytes;
}

void folder_plant_chunks::charge(std::uint64_t bytes) {
    if (!budget_.charge(bytes))
        throw budget_exceeded{};
    charged_ += bytes;
}

folder_plant_chunks::known_layer* folder_plant_chunks::known(std::string_view id) noexcept {
    const auto at = std::ranges::find(layers_, id, [](const known_layer& layer) { return layer.raster.id; });
    return at != layers_.end() ? &*at : nullptr;
}

const foliage::layer* folder_plant_chunks::layer(std::string_view id) const noexcept {
    const auto at = std::ranges::find(layers_, id, [](const known_layer& layer) { return layer.raster.id; });
    return at != layers_.end() ? &at->raster : nullptr;
}

std::optional<std::size_t> folder_plant_chunks::place_of(std::int64_t number) const noexcept {
    const auto at = std::ranges::find(layers_, number, [](const known_layer& layer) { return layer.raster.number; });
    return at != layers_.end() ? std::optional(static_cast<std::size_t>(at - layers_.begin())) : std::nullopt;
}

double folder_plant_chunks::reach_of(known_layer& layer) const {
    if (!layer.reach)
        layer.reach = scene_value(scene_foliage_radius(layer.raster, assets_));
    return *layer.reach;
}

row_answer<const plants_piece*> folder_plant_chunks::piece(const known_layer& layer, square_place region) const {
    constexpr const plants_piece* nobody = nullptr;
    if (map_.start().region(region) == nullptr)
        return nobody;
    const auto number = layer.settings->number;
    const auto* page = reading_.region(region);
    if (page != nullptr && page->damage)
        throw folder_refused(*page->damage);
    if (page != nullptr && std::ranges::find(page->page->plants, number, &numbered_file::n) == page->page->plants.end())
        return nobody;
    if (page != nullptr)
        if (const auto at = std::ranges::find(page->plants, number, &loaded_region::layer_plants::layer);
            at != page->plants.end())
            return at->piece.get();
    return not_loaded{.plants = {{region, number}}};
}

const folder_chunk* folder_plant_chunks::made(known_layer& layer, const plant_row& row) {
    const auto place = std::tuple(layer.raster.number, row.z, row.x);
    const auto place_of = [](const std::unique_ptr<const folder_chunk>& chunk) {
        return std::tuple(chunk->layer->number, chunk->chunk.key.z, chunk->chunk.key.x);
    };
    const auto at = std::ranges::lower_bound(chunks_, place, {}, place_of);
    if (at != chunks_.end() && place_of(*at) == place)
        return at->get();
    const foliage::coord key{row.x, row.z};
    auto id = chunk_id(layer.raster.id, key);
    charge(sizeof(folder_chunk) + 3 * sizeof(std::unique_ptr<folder_chunk>) + id.capacity() + 1 +
           2 * sizeof(digest256) + 1);
    auto chunk = std::make_unique<folder_chunk>(
        folder_chunk{std::move(id), &layer.raster, {key, row.sha256, 0}, row.density, {}});
    chunk->resource.key = {"Foliage", chunk->id};
    chunk->resource.bounds = scene_value(scene_foliage_bounds(layer.raster, key, reach_of(layer)));
    chunk->resource.digest = hex_text(row.sha256);
    return chunks_.insert(at, std::move(chunk))->get();
}

row_answer<const folder_chunk*> folder_plant_chunks::chunk(std::string_view id, foliage::coord key) {
    constexpr const folder_chunk* nobody = nullptr;
    auto* layer = known(id);
    if (layer == nullptr)
        return nobody;
    const plant_row wanted{key.x, key.z, {}, {}};
    const auto home = square_of_chunk(*layer->settings, wanted);
    const auto found = piece(*layer, region_of(home));
    if (const auto* missing = std::get_if<not_loaded>(&found))
        return *missing;
    reading_.look({home, home}, square_part::plants);
    const auto* plants = std::get<const plants_piece*>(found);
    if (plants == nullptr)
        return nobody;
    const auto row = std::ranges::lower_bound(plants->chunks, by_place(wanted), {}, by_place);
    return row != plants->chunks.end() && by_place(*row) == by_place(wanted) ? made(*layer, *row) : nobody;
}

row_answer<const folder_chunk*> folder_plant_chunks::named(std::string_view id) {
    constexpr const folder_chunk* nobody = nullptr;
    const auto z = id.rfind('/');
    const auto x = z == std::string_view::npos || z == 0 ? std::string_view::npos : id.rfind('/', z - 1);
    if (x == std::string_view::npos)
        return nobody;
    const auto key_x = canonical_int64(id.substr(x + 1, z - x - 1)), key_z = canonical_int64(id.substr(z + 1));
    if (!key_x || !key_z || !std::in_range<std::int32_t>(*key_x) || !std::in_range<std::int32_t>(*key_z))
        return nobody;
    return chunk(id.substr(0, x), {static_cast<std::int32_t>(*key_x), static_cast<std::int32_t>(*key_z)});
}

row_answer<std::vector<const folder_chunk*>> folder_plant_chunks::touching(const scene_box& box) {
    not_loaded missing;
    std::vector<std::pair<known_layer*, const plants_piece*>> pieces;
    for (auto& layer : layers_) {
        // A chunk stands in the region of its first corner, and its plants can reach into the next one.
        const auto wider = double{foliage::chunk_size} * layer.raster.cell_size + reach_of(layer);
        const auto squares = squares_touched(
            {box.min_x - wider, box.min_y, box.min_z - wider, box.max_x + wider, box.max_y, box.max_z + wider});
        const auto first = region_of(squares.first), last = region_of(squares.last);
        for (const auto& entry : map_.start().regions) {
            const auto at = entry.place;
            if (at.x < first.x || at.x > last.x || at.z < first.z || at.z > last.z)
                continue;
            const auto found = piece(layer, at);
            if (const auto* more = std::get_if<not_loaded>(&found))
                missing.add(*more);
            else if (const auto* plants = std::get<const plants_piece*>(found))
                pieces.emplace_back(&layer, plants);
        }
    }
    if (missing.any())
        return missing;
    reading_.look(squares_touched(box), square_part::plants);
    std::vector<const folder_chunk*> chunks;
    for (const auto& [layer, plants] : pieces) {
        const auto reach = reach_of(*layer);
        for (const auto& row : plants->chunks) {
            if (!touches(box, scene_value(scene_foliage_bounds(layer->raster, {row.x, row.z}, reach))))
                continue;
            const auto lists = 3 * (chunks.size() + 1) * sizeof(const folder_chunk*);
            if (lists > lists_) {
                charge(lists - lists_);
                lists_ = lists;
            }
            chunks.push_back(made(*layer, row));
        }
    }
    return chunks;
}

} // namespace khaoz::worlddata::map
