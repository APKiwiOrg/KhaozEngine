#include "plant_raster.hpp"

#include "plant_chunk_axis.hpp"
#include "scene_foliage_kernel.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

/// Nothing for a sample of a chunk that is advertised and not resident.
std::optional<float> sample(const plant_chunk_view& chunk, std::int32_t x, std::int32_t z) noexcept {
    const foliage::coord key{x / foliage::chunk_size, z / foliage::chunk_size};
    const auto local_x = static_cast<std::size_t>(x % foliage::chunk_size);
    const auto local_z = static_cast<std::size_t>(z % foliage::chunk_size);
    const auto index = local_z * foliage::chunk_size + local_x;
    if (chunk.kernel != nullptr) {
        const auto* layer = chunk.kernel->captured_layer(chunk.layer->id);
        if (layer == nullptr)
            return std::nullopt;
        const auto found = std::ranges::lower_bound(layer->advertised, key, foliage::before, &foliage::chunk::key);
        if (found == layer->advertised.end() || (*found)->key != key)
            return 0.0F;
        const auto& read = layer->densities[static_cast<std::size_t>(found - layer->advertised.begin())];
        if (!read.chunk)
            return std::nullopt;
        return static_cast<float>(std::to_integer<std::uint8_t>(read.chunk->values[index]));
    }
    const auto& rows = chunk.layer->chunks;
    const auto found = std::ranges::lower_bound(rows, key, foliage::before, &foliage::chunk::key);
    if (found == rows.end() || found->key != key)
        return 0.0F;
    const auto* samples = chunk.densities[static_cast<std::size_t>(found - rows.begin())];
    if (samples == nullptr)
        return std::nullopt;
    return static_cast<float>(std::to_integer<std::uint8_t>((*samples)[index]));
}

float lerp(float a, float b, float t) noexcept { return a + (b - a) * t; }

float raster_coordinate(float world, float origin, float cell_size) noexcept { return (world - origin) / cell_size; }

bool on_raster(const foliage::layer& layer, float u, float v) noexcept {
    return !(u < 0.0F || v < 0.0F || u > static_cast<float>(layer.width - 1) ||
             v > static_cast<float>(layer.depth - 1));
}

std::optional<std::pair<std::int32_t, std::int32_t>> sample_axis(std::int32_t length, plant_chunk_axis axis,
                                                                 std::int32_t key) noexcept {
    const auto first = axis.edge(key);
    const auto last =
        std::nextafter(axis.edge(static_cast<std::int64_t>(key) + 1), -std::numeric_limits<float>::infinity());
    if (!std::isfinite(first) || !std::isfinite(last) || first > last)
        return {};
    const auto low = axis.coordinate(first);
    const auto high = axis.coordinate(last);
    const auto end = length - 1;
    if (!(high >= 0 && low <= static_cast<float>(end)))
        return {};
    const auto minimum = static_cast<std::int32_t>(std::floor(std::max(0.0F, low)));
    const auto maximum =
        std::min(static_cast<std::int32_t>(std::floor(std::min(static_cast<float>(end), high))) + 1, end);
    return std::pair(minimum, maximum);
}

} // namespace

std::optional<plant_density_rect> plant_density_samples(const fp::FpScope&, const foliage::layer& layer,
                                                        foliage::coord chunk) noexcept {
    const auto xs = sample_axis(layer.width, {layer, plant_axis::x}, chunk.x);
    const auto zs = sample_axis(layer.depth, {layer, plant_axis::z}, chunk.z);
    if (!xs || !zs)
        return {};
    return plant_density_rect{{xs->first, zs->first}, {xs->second, zs->second}};
}

std::optional<plant_density_rect> plant_density_dependencies(const fp::FpScope& scope, const foliage::layer& layer,
                                                             foliage::coord chunk) noexcept {
    auto read = plant_density_samples(scope, layer, chunk);
    if (read)
        for (auto* corner : {&read->minimum, &read->maximum}) {
            corner->x /= foliage::chunk_size;
            corner->z /= foliage::chunk_size;
        }
    return read;
}

std::optional<plant_rect> plant_chunk_rectangle(const fp::FpScope&, const plant_chunk_view& chunk) noexcept {
    const auto& layer = *chunk.layer;
    const auto x = std::int64_t{chunk.chunk.x}, z = std::int64_t{chunk.chunk.z};
    const plant_chunk_axis xs(layer, plant_axis::x), zs(layer, plant_axis::z);
    const plant_rect rectangle{xs.edge(x), zs.edge(z), xs.edge(x + 1), zs.edge(z + 1)};
    if (!std::isfinite(rectangle.min_x) || !std::isfinite(rectangle.min_z) || !std::isfinite(rectangle.max_x) ||
        !std::isfinite(rectangle.max_z))
        return std::nullopt;
    return rectangle;
}

bool plant_on_raster(const fp::FpScope&, const foliage::layer& layer, float x, float z) noexcept {
    return on_raster(layer, raster_coordinate(x, layer.origin_x, layer.cell_size),
                     raster_coordinate(z, layer.origin_z, layer.cell_size));
}

bool plant_known_off_raster(const fp::FpScope&, const foliage::layer& layer, const plant_rect& rectangle) noexcept {
    if (!(layer.cell_size > 0.0F))
        return false;
    constexpr auto down = -std::numeric_limits<float>::infinity();
    const auto last_x = std::nextafter(rectangle.max_x, down), last_z = std::nextafter(rectangle.max_z, down);
    if (!(rectangle.min_x <= last_x && rectangle.min_z <= last_z))
        return false;
    return raster_coordinate(last_x, layer.origin_x, layer.cell_size) < 0.0F ||
           raster_coordinate(rectangle.min_x, layer.origin_x, layer.cell_size) > static_cast<float>(layer.width - 1) ||
           raster_coordinate(last_z, layer.origin_z, layer.cell_size) < 0.0F ||
           raster_coordinate(rectangle.min_z, layer.origin_z, layer.cell_size) > static_cast<float>(layer.depth - 1);
}

std::optional<float> plant_raster_density(const fp::FpScope&, const plant_chunk_view& chunk, float x,
                                          float z) noexcept {
    const auto& layer = *chunk.layer;
    const float u = raster_coordinate(x, layer.origin_x, layer.cell_size);
    const float v = raster_coordinate(z, layer.origin_z, layer.cell_size);
    if (!on_raster(layer, u, v))
        return 0.0F;
    const auto end_x = layer.width - 1, end_z = layer.depth - 1;
    const auto x0 = std::min(static_cast<std::int32_t>(std::floor(u)), end_x);
    const auto z0 = std::min(static_cast<std::int32_t>(std::floor(v)), end_z);
    const auto x1 = std::min(x0 + 1, end_x), z1 = std::min(z0 + 1, end_z);
    const float fx = u - static_cast<float>(x0), fz = v - static_cast<float>(z0);
    const auto south_west = sample(chunk, x0, z0), south_east = sample(chunk, x1, z0);
    const auto north_west = sample(chunk, x0, z1), north_east = sample(chunk, x1, z1);
    if (!south_west || !south_east || !north_west || !north_east)
        return std::nullopt;
    return lerp(lerp(*south_west, *south_east, fx), lerp(*north_west, *north_east, fx), fz) / 255.0F;
}

} // namespace khaoz::worlddata::map
