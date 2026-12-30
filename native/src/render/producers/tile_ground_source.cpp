#include "tile_ground_source.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>

namespace khaoz::render::producers {
namespace {

namespace tiles = worlddata::tiles;

constexpr std::int32_t corner_side = tile_region_edge + 1;

/// Tile coordinates wrap as the managed arithmetic does.
std::int32_t wrapped(std::int32_t origin, std::int32_t local) noexcept {
    return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(origin) + static_cast<std::uint32_t>(local));
}

std::size_t corner_index(std::int32_t x, std::int32_t z) noexcept {
    return static_cast<std::size_t>(z) * static_cast<std::size_t>(corner_side) + static_cast<std::size_t>(x);
}

} // namespace

tile_ground_source::tile_ground_source(const fp::FpScope&, const tiles::ground_channel& ground,
                                       const tiles::height_channel& height, const tiles::materials_channel& materials,
                                       const tile_ground_settings& settings, std::int32_t plane)
    : ground_(ground), height_(height), settings_(settings), plane_(plane) {
    for (const auto& row : materials.materials)
        materials_.emplace(row.key, &row);
    corners_.reserve(corner_index(0, corner_side));
    for (std::int32_t z = 0; z < corner_side; ++z)
        for (std::int32_t x = 0; x < corner_side; ++x)
            corners_.push_back(read_corner(x, z));
}

// NOLINTBEGIN(bugprone-easily-swappable-parameters): x comes before z in every lattice call.
const tiles::cell_desc& tile_ground_source::cell(std::int32_t x, std::int32_t z) const noexcept {
    constexpr auto halo = tiles::ground_channel::halo;
    const auto at = static_cast<std::size_t>(z + halo) * tiles::ground_channel::stride;
    return ground_.cells[at + static_cast<std::size_t>(x + halo)];
}

float tile_ground_source::metres(std::int32_t x, std::int32_t z) const noexcept {
    constexpr auto halo = tiles::height_channel::halo;
    const auto at = static_cast<std::size_t>(z + halo) * tiles::height_channel::stride;
    return height_.corners[at + static_cast<std::size_t>(x + halo)].legacy.height_metres;
}

std::int16_t tile_ground_source::height_cm(std::int32_t x, std::int32_t z) const noexcept {
    constexpr auto halo = tiles::height_channel::halo;
    const auto at = static_cast<std::size_t>(z + halo) * tiles::height_channel::stride;
    return height_.corners[at + static_cast<std::size_t>(x + halo)].legacy.height_cm;
}

// NOLINTEND(bugprone-easily-swappable-parameters)

/// The underlay that a neighbour sees. A drawn full overlay without a feather hides it.
std::uint16_t tile_ground_source::visible_underlay(std::int32_t x, std::int32_t z) const noexcept {
    const auto& at = cell(x, z);
    constexpr std::uint8_t exposing = tiles::tile_setting::NoDraw | tiles::tile_setting::FeatherOverlay;
    const bool hidden = (at.settings & exposing) == 0 && at.overlay != 0 && at.authored_shape == tiles::tile_cut::Full;
    return hidden ? std::uint16_t{0} : at.underlay;
}

float tile_ground_source::jitter_of(std::int32_t x, std::int32_t z) const noexcept {
    const auto world_x = static_cast<std::uint32_t>(wrapped(ground_.origin.x, x));
    const auto world_z = static_cast<std::uint32_t>(wrapped(ground_.origin.z, z));
    std::uint32_t h = world_x * 73856093U ^ world_z * 19349663U ^ static_cast<std::uint32_t>(plane_) * 83492791U;
    h ^= h >> 13U;
    h *= 0x5bd1e995U;
    h ^= h >> 15U;
    return 1.0F + settings_.jitter_amplitude * (static_cast<float>(h & 0xFFFFU) / 65535.0F * 2.0F - 1.0F);
}

tile_ground_source::corner tile_ground_source::read_corner(std::int32_t x, std::int32_t z) const noexcept {
    const float size = tile_size();
    corner result{};
    // Negating after the conversion keeps the managed negative zero on the southern row.
    result.position = {static_cast<float>(x) * size, metres(x, z), -static_cast<float>(z) * size};
    // World z runs against tile z, so ground rising to the north tilts its normal south.
    if (settings_.smooth_normals) {
        const float east = metres(x + 1, z) - metres(x - 1, z);
        const float north = metres(x, z + 1) - metres(x, z - 1);
        const float span = 2.0F * size;
        result.normal = normalize(xyz{-east / span, 1.0F, north / span});
    } else {
        result.normal = {0.0F, 1.0F, 0.0F};
    }

    std::array<std::uint16_t, 4> ids{};
    std::array<int, 4> counts{};
    std::size_t distinct = 0;
    float sum = 0.0F;
    int visible = 0;
    for (std::int32_t dz = -1; dz <= 0; ++dz)
        for (std::int32_t dx = -1; dx <= 0; ++dx) {
            const auto underlay = visible_underlay(x + dx, z + dz);
            if (underlay == 0)
                continue;
            sum += jitter_of(x + dx, z + dz);
            ++visible;
            std::size_t at = 0;
            while (at < distinct && ids[at] != underlay)
                ++at;
            if (at == distinct)
                ids[distinct++] = underlay;
            ++counts[at];
        }
    result.jitter = visible == 0 ? 1.0F : sum / static_cast<float>(visible);

    // The most shared underlay, a tie to the lower id.
    int best_count = 0;
    for (std::size_t i = 0; i < distinct; ++i) {
        if (counts[i] < best_count || (counts[i] == best_count && ids[i] >= result.material))
            continue;
        result.material = ids[i];
        best_count = counts[i];
    }
    return result;
}

ground_point tile_ground_source::point(std::int32_t x, std::int32_t z, const corner_slots& slots,
                                       std::array<float, 4> weights) const noexcept {
    const auto& at = corners_[corner_index(x, z)];
    return {at.position, at.normal, slots, weights, at.jitter};
}

std::int32_t tile_ground_source::corner_slot(std::int32_t x, std::int32_t z) {
    auto& at = corners_[corner_index(x, z)];
    if (!at.slot)
        at.slot = slot_of(at.material);
    return *at.slot;
}

std::int32_t tile_ground_source::slot_of(std::uint16_t material) const {
    const auto found = std::ranges::lower_bound(settings_.slots, material, {}, &material_slot::material);
    if (found == settings_.slots.end() || found->material != material)
        throw missing_slot{material};
    return found->slot;
}

bool tile_ground_source::is_water(std::uint16_t material) const noexcept {
    const auto found = materials_.find(material);
    return found != materials_.end() && found->second->kind == tiles::material_kind::water;
}

float tile_ground_source::feather_width(std::uint16_t material) const noexcept {
    float width = settings_.feather_width_metres;
    if (const auto found = materials_.find(material); found != materials_.end()) {
        const auto& row = *found->second;
        const auto authored = row.feather_width_metres;
        if (row.has_feather && authored.present && std::isfinite(authored.value) && authored.value > 0.0F)
            width = authored.value;
    }
    return managed_min(width, tile_size() * 0.5F);
}

} // namespace khaoz::render::producers
