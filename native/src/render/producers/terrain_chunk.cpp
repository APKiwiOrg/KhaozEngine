#include "terrain_chunk.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <limits>

namespace khaoz::render::producers {
namespace {

using worlddata::terrain::clamp_unit;
using worlddata::terrain::max_dotnet;
using worlddata::terrain::smooth_step;

// Math.Min and Vector3.Min of .NET keep a NaN and order the zeros, which std::min does not.
float min_dotnet(float left, float right) noexcept { return -max_dotnet(-left, -right); }

// The next four repeat the arithmetic of TerrainSplatWeights, BiomeSplatBias and TerrainRamp in their order.
khaoz_producers_splat_bias blend_bias(const khaoz_terrain_biome_weights& biomes,
                                      const khaoz_producers_splat_bias (&table)[KHAOZ_PRODUCERS_BIOMES]) noexcept {
    khaoz_producers_splat_bias sum{};
    for (uint32_t biome = 0; biome < KHAOZ_PRODUCERS_BIOMES; ++biome) {
        const float share = biomes.shares[biome];
        if (share == 0.0f)
            continue;
        sum.dirt += share * table[biome].dirt;
        sum.rock += share * table[biome].rock;
        sum.sand += share * table[biome].sand;
        sum.snow += share * table[biome].snow;
    }
    return sum;
}

struct splat_inputs {
    float height;
    float slope01;
    float water_level;
    float snow_line;
};

khaoz_producers_splat_weights physical_mix(const fp::FpScope& scope, const splat_inputs& at) noexcept {
    const float slope = clamp_unit(at.slope01);
    khaoz_producers_splat_weights w{};
    w.rock = smooth_step(scope, 0.45f, 0.85f, slope);
    w.snow = (1.0f - w.rock) * smooth_step(scope, at.snow_line - 12.0f, at.snow_line + 8.0f, at.height);
    w.sand = (1.0f - w.rock) * (1.0f - w.snow) *
             (1.0f - smooth_step(scope, at.water_level + 0.2f, at.water_level + 2.5f, at.height));
    w.dirt = (1.0f - w.rock) * (1.0f - w.snow) * (1.0f - w.sand) * smooth_step(scope, 0.15f, 0.5f, slope) * 0.5f;
    w.grass = max_dotnet(0.0f, 1.0f - w.rock - w.snow - w.sand - w.dirt);
    return w;
}

void tilt_and_normalize(khaoz_producers_splat_weights& w, const khaoz_producers_splat_bias& bias) noexcept {
    if (!(bias.dirt == 0.0f && bias.rock == 0.0f && bias.sand == 0.0f && bias.snow == 0.0f)) {
        const float moved = w.grass;
        w.dirt += moved * bias.dirt;
        w.rock += moved * bias.rock;
        w.sand += moved * bias.sand;
        w.snow += moved * bias.snow;
        w.grass = max_dotnet(0.0f, moved * (1.0f - (bias.dirt + bias.rock + bias.sand + bias.snow)));
    }
    const float sum = w.grass + w.dirt + w.rock + w.sand + w.snow;
    if (sum > 1e-6f) {
        w.grass /= sum;
        w.dirt /= sum;
        w.rock /= sum;
        w.sand /= sum;
        w.snow /= sum;
    } else {
        w.grass = 1.0f;
    }
}

void paint(khaoz_producers_model_vertex& vertex, const khaoz_producers_splat_weights& w,
           const khaoz_producers_rgb (&ramp)[KHAOZ_PRODUCERS_SPLAT_CHANNELS]) noexcept {
    const auto& [grass, dirt, rock, sand, snow] = ramp;
    vertex.color[0] = grass.r * w.grass + dirt.r * w.dirt + rock.r * w.rock + sand.r * w.sand + snow.r * w.snow;
    vertex.color[1] = grass.g * w.grass + dirt.g * w.dirt + rock.g * w.rock + sand.g * w.sand + snow.g * w.snow;
    vertex.color[2] = grass.b * w.grass + dirt.b * w.dirt + rock.b * w.rock + sand.b * w.sand + snow.b * w.snow;
    vertex.color[3] = 1.0f;
}

class chunk_writer {
  public:
    chunk_writer(const khaoz_producers_terrain_chunk_buffers& buffers,
                 khaoz_producers_terrain_chunk_result& result) noexcept
        : buffers_(buffers), result_(result) {
        std::ranges::fill(result_.bounds_min, std::numeric_limits<float>::max());
        std::ranges::fill(result_.bounds_max, std::numeric_limits<float>::lowest());
    }

    void vertex(uint32_t at, const khaoz_producers_model_vertex& value,
                const khaoz_producers_splat_weights& weights) noexcept {
        buffers_.vertices[at] = value;
        buffers_.weights[at] = weights;
        if (buffers_.packed_vertices) {
            auto packed = value;
            packed.color[0] = weights.grass;
            packed.color[1] = weights.dirt;
            packed.color[2] = weights.rock;
            packed.color[3] = weights.sand;
            buffers_.packed_vertices[at] = packed;
        }
        for (std::size_t axis = 0; axis < 3; ++axis) {
            result_.bounds_min[axis] = min_dotnet(result_.bounds_min[axis], value.position[axis]);
            result_.bounds_max[axis] = max_dotnet(result_.bounds_max[axis], value.position[axis]);
        }
    }

    void triangle(const std::array<uint32_t, 3>& corners) noexcept {
        for (const uint32_t corner : corners)
            buffers_.indices[index_++] = corner;
    }

  private:
    const khaoz_producers_terrain_chunk_buffers& buffers_;
    khaoz_producers_terrain_chunk_result& result_;
    uint32_t index_ = 0;
};

void write_surface(const fp::FpScope& scope, const khaoz_producers_terrain_chunk_desc& desc,
                   const worlddata::terrain::chunk_sample_grid& samples, float water_level,
                   const khaoz_producers_terrain_chunk_buffers& buffers, chunk_writer& out) noexcept {
    const uint32_t res = desc.resolution;
    const uint32_t cols = res + 1;
    const auto steps = static_cast<float>(res);
    for (uint32_t iz = 0; iz <= res; ++iz) {
        for (uint32_t ix = 0; ix <= res; ++ix) {
            const uint32_t at = iz * cols + ix;
            const float height = samples.heights()[at];
            const auto normal = samples.normals()[at];
            const auto& biomes = samples.weights()[at];
            const splat_inputs inputs{height, 1.0f - normal.y, water_level, desc.snow_line};
            auto weights = physical_mix(scope, inputs);
            tilt_and_normalize(weights, blend_bias(biomes, desc.biome_bias));

            const float u = static_cast<float>(ix) / steps;
            const float v = static_cast<float>(iz) / steps;
            khaoz_producers_model_vertex vertex{{u * desc.metres_per_cell, height, v * desc.metres_per_cell},
                                                {normal.x, normal.y, normal.z},
                                                {},
                                                {u, v},
                                                {}};
            paint(vertex, weights, desc.ramp);
            out.vertex(at, vertex, weights);
            if (buffers.biomes)
                buffers.biomes[at] = biomes.dominant;
        }
    }
    for (uint32_t iz = 0; iz < res; ++iz) {
        for (uint32_t ix = 0; ix < res; ++ix) {
            const uint32_t i0 = iz * cols + ix;
            const uint32_t i1 = i0 + 1;
            const uint32_t i2 = i0 + cols;
            const uint32_t i3 = i2 + 1;
            out.triangle({i0, i2, i3});
            out.triangle({i0, i3, i1});
        }
    }
}

struct skirt_edge {
    uint32_t first;
    uint32_t stride;
    bool flip;
};

// Each skirt is a dropped copy of one edge and a vertical strip to it, in the order -Z, +Z, -X, +X.
void write_skirts(const khaoz_producers_terrain_chunk_desc& desc, const khaoz_producers_terrain_chunk_buffers& buffers,
                  chunk_writer& out) noexcept {
    const uint32_t res = desc.resolution;
    const uint32_t cols = res + 1;
    const std::array<skirt_edge, 4> edges{{{0, 1, false}, {res * cols, 1, true}, {0, cols, true}, {res, cols, false}}};
    uint32_t lower = cols * cols;
    for (const auto& edge : edges) {
        for (uint32_t k = 0; k < cols; ++k) {
            const uint32_t top = edge.first + k * edge.stride;
            auto vertex = buffers.vertices[top];
            vertex.position[1] -= desc.skirt_depth;
            out.vertex(lower + k, vertex, buffers.weights[top]);
        }
        for (uint32_t k = 0; k < res; ++k) {
            const uint32_t t0 = edge.first + k * edge.stride;
            const uint32_t t1 = t0 + edge.stride;
            const uint32_t b0 = lower + k;
            const uint32_t b1 = b0 + 1;
            if (!edge.flip) {
                out.triangle({t0, b0, b1});
                out.triangle({t0, b1, t1});
            } else {
                out.triangle({t0, b1, b0});
                out.triangle({t0, t1, b1});
            }
        }
        lower += cols;
    }
}

} // namespace

std::optional<terrain_chunk_shape> shape_of_terrain_chunk(uint32_t resolution) noexcept {
    constexpr uint64_t limit = std::numeric_limits<int32_t>::max();
    // The cap comes first, so that the squares below cannot wrap.
    if (resolution == 0 || resolution > (1u << 15u))
        return std::nullopt;
    const uint64_t res = resolution;
    const uint64_t cols = res + 1;
    const uint64_t indices = res * res * 6 + res * 24;
    if (indices > limit)
        return std::nullopt;
    return terrain_chunk_shape{static_cast<uint32_t>(cols * cols), static_cast<uint32_t>(cols * cols + cols * 4),
                               static_cast<uint32_t>(indices)};
}

void mesh_terrain_chunk(const fp::FpScope& scope, const khaoz_producers_terrain_chunk_desc& desc,
                        const worlddata::terrain::chunk_sample_grid& samples, float water_level,
                        const khaoz_producers_terrain_chunk_buffers& buffers,
                        khaoz_producers_terrain_chunk_result& result) noexcept {
    chunk_writer out(buffers, result);
    write_surface(scope, desc, samples, water_level, buffers, out);
    write_skirts(desc, buffers, out);
}

} // namespace khaoz::render::producers
