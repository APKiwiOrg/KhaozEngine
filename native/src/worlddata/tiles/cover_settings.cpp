#include "cover_settings.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "manifest.hpp"
#include "version_facts.hpp"

#include <algorithm>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int64_t most_samples = 16'777'216, most_candidates = 4'000'000;
// On smaller tiles a smooth normal can point down, where the managed build throws. The steepest corner here has a Y of
// 2.16e-5, and a sample may weigh each of the other two by as little as -1e-5.
constexpr float smallest_tile = 0.01F;

bool is_positive(float value) noexcept { return std::isfinite(value) && value > 0.0F; }
bool is_not_negative(float value) noexcept { return std::isfinite(value) && value >= 0.0F; }

/// As char.IsWhiteSpace.
bool is_space(char16_t unit) noexcept {
    return (unit >= u'\t' && unit <= u'\r') || unit == u' ' || unit == 0x85 || unit == 0xa0 || unit == 0x1680 ||
           (unit >= 0x2000 && unit <= 0x200a) || unit == 0x2028 || unit == 0x2029 || unit == 0x202f || unit == 0x205f ||
           unit == 0x3000;
}

bool is_named(const nullable_manifest_text& text) {
    if (!text)
        return false;
    if (const auto* units = std::get_if<std::u16string>(&*text))
        return !std::ranges::all_of(*units, is_space);
    return !manifest_blank(file_text(*text));
}

/// By ordinal, whichever form either text arrived in. It copies none of them.
bool same_text(const manifest_text& left, const manifest_text& right) {
    const auto *raw = std::get_if<std::u16string>(&left), *other = std::get_if<std::u16string>(&right);
    if ((raw == nullptr) == (other == nullptr))
        return left == right;
    return raw ? utf8_key{file_text(right)} == std::u16string_view(*raw)
               : utf8_key{file_text(left)} == std::u16string_view(*other);
}

bool has_sound_raster(const manifest_foliage& layer) {
    const auto samples = std::int64_t{layer.width} * layer.height;
    return std::isfinite(layer.origin_x) && std::isfinite(layer.origin_z) && is_positive(layer.cell_size) &&
           layer.width >= 1 && layer.height >= 1 && samples <= most_samples && layer.density &&
           layer.density->size() == static_cast<std::size_t>(samples);
}

bool has_sound_plants(const manifest_foliage& layer) {
    return is_positive(layer.spacing) && is_positive(layer.scale_min) && std::isfinite(layer.scale_max) &&
           layer.scale_max >= layer.scale_min && std::isfinite(layer.root_offset);
}

bool has_sound_models(const manifest_foliage& layer) {
    if (!layer.archetypes || layer.archetypes->empty())
        return false;
    const std::span models(*layer.archetypes);
    float total = 0.0F;
    for (std::size_t i = 0; i < models.size(); ++i) {
        const auto& model = models[i];
        if (!model || !is_named(model->id) || !is_positive(model->weight))
            return false;
        // The ones before it are named by now. Layers have few models, so a search needs no table.
        if (std::ranges::any_of(models.first(i),
                                [&](const auto& earlier) { return same_text(*earlier->id, *model->id); }))
            return false;
        total += model->weight;
    }
    return std::isfinite(total);
}

/// What the constructor of TileFoliageLayer accepts, on a plane of the world.
bool is_sound(const std::optional<manifest_foliage>& layer, std::int32_t plane_count) {
    return layer && is_named(layer->id) && layer->plane >= 0 &&
           static_cast<std::uint32_t>(layer->plane) < static_cast<std::uint32_t>(plane_count) &&
           has_sound_raster(*layer) && has_sound_plants(*layer) && is_not_negative(layer->door_clearance) &&
           is_not_negative(layer->edge_fade) && has_sound_models(*layer) &&
           std::ranges::find(layer->allowed_underlays, std::uint16_t{0}) == layer->allowed_underlays.end();
}

/// The same for every layer, which a version has to prove once. It depends on no region.
bool are_sound(const version& snapshot, const foliage_rows& layers, std::int32_t plane_count) {
    if (snapshot.remembers(version_fact::foliage_sound))
        return true;
    if (!std::ranges::all_of(layers, [&](const auto& layer) { return is_sound(layer, plane_count); }))
        return false;
    snapshot.remember(version_fact::foliage_sound);
    return true;
}

struct address_run {
    std::int32_t first, last;

    [[nodiscard]] std::int64_t count() const noexcept { return std::int64_t{last} - first + 1; }
};

struct edge_pair {
    float low, high;
};

std::optional<address_run> addresses_over(edge_pair edges, float spacing) noexcept {
    const double first = std::floor(double{edges.low / spacing - 0.5F}),
                 last = std::ceil(double{edges.high / spacing + 0.5F});
    const auto fits = [](double address) {
        return address >= std::numeric_limits<std::int32_t>::min() &&
               address <= std::numeric_limits<std::int32_t>::max();
    };
    if (!fits(first) || !fits(last))
        return std::nullopt;
    return address_run{static_cast<std::int32_t>(first), static_cast<std::int32_t>(last)};
}

} // namespace

const foliage_rows& foliage_of(const version& snapshot) {
    static const foliage_rows none{};
    const auto* settings = tile_part<manifest>(snapshot, foliage_kind);
    return settings && settings->foliage_layers ? *settings->foliage_layers : none;
}

std::optional<cover_lattice> lattice_over(const fp::FpScope&, const cover_area& area, float spacing) noexcept {
    if (area.empty())
        return cover_lattice{};
    const auto x = addresses_over({area.min_x, area.max_x}, spacing),
               z = addresses_over({area.min_z, area.max_z}, spacing);
    if (!x || !z || z->count() > most_candidates / x->count())
        return std::nullopt;
    return cover_lattice{x->first, x->last, z->first, z->last};
}

std::optional<block_key> refused_setting(const fp::FpScope& scope, const product_view& view, region_coord region) {
    const auto& layers = foliage_of(*view.snapshot);
    if (layers.empty())
        return std::nullopt;
    if (!is_bounded_tile(view.geometry.tile_size) || view.geometry.tile_size < smallest_tile)
        return tile_key(geometry_kind);
    const auto origin = region_origin(view, region);
    // The managed far edge of the last region wraps, so its area ends before it starts.
    const bool ends = far_edge(origin.x, region_edge) && far_edge(origin.z, region_edge);
    const auto area = area_of(scope, view, region);
    const auto has_lattice = [&](const auto& layer) {
        return lattice_over(scope, area, required_row(layer).spacing).has_value();
    };
    if (!ends || !are_sound(*view.snapshot, layers, view.geometry.plane_count) ||
        !std::ranges::all_of(layers, has_lattice))
        return tile_key(foliage_kind);
    return std::nullopt;
}

} // namespace khaoz::worlddata::tiles
