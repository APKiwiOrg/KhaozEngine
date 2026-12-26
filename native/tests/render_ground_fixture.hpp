#pragma once

#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::render::test {

inline void register_ground(khaoz_renderer_token renderer, std::string_view id, bool metal,
                            std::span<const uint32_t> kinds) {
    std::vector<khaoz_gpu_shader_binding_v2> bindings;
    bindings.reserve(kinds.size());
    std::array<uint32_t, 3> slots{};
    for (uint32_t index = 0; index < kinds.size(); ++index)
        bindings.push_back(reflected_binding(index, kinds[index], KHAOZ_GPU_SHADER_FRAGMENT, slots));
    for (auto& binding : bindings)
        binding.set = 1;
    register_model(renderer, id, metal, bindings);
}

inline void register_ground_programs(khaoz_renderer_token renderer, bool metal = false) {
    constexpr uint32_t params = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    constexpr uint32_t image = KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY;
    constexpr uint32_t sampler = KHAOZ_GPU_RESOURCE_SAMPLER;
    register_ground(renderer, "ground.tile", metal, std::array{params, image, sampler, image, sampler, image, image});
    for (const std::string_view id : {"ground.relief", "ground.splat"})
        register_ground(renderer, id, metal, std::array{params, image, image, sampler, image, sampler, image, image});
}

struct array_shape {
    uint32_t layers;
    uint32_t supplied{1}; // The levels that come with it.
};

// The pixels of an array of four by two texels, one shade for each image it takes.
struct array_source {
    array_shape shape;
    std::vector<std::vector<std::byte>> pixels;
    std::vector<khaoz_assets_image> images;

    explicit array_source(array_shape wanted) : shape(wanted) {
        for (uint32_t index = 0; index < shape.layers * shape.supplied; ++index) {
            const auto level = index % shape.supplied;
            const auto texels = size_t{std::max(4U >> level, 1U)} * std::max(2U >> level, 1U);
            pixels.emplace_back(texels * 4, static_cast<std::byte>(0x11 + index));
        }
        for (const auto& image : pixels)
            images.push_back({image.data(), static_cast<uint32_t>(image.size()), 0});
    }

    [[nodiscard]] khaoz_assets_texture_array_desc request(uint32_t levels) const {
        return {.size = sizeof(khaoz_assets_texture_array_desc),
                .version = KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                .width = 4,
                .height = 2,
                .format = KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                .layer_count = shape.layers,
                .level_count = levels,
                .supplied_levels = shape.supplied,
                .images = images.data(),
                .image_count = static_cast<uint32_t>(images.size())};
    }
};

inline khaoz_render_resource_token create_array(khaoz_renderer_token renderer, array_shape shape) {
    const array_source source{shape};
    const auto desc = source.request(1);
    khaoz_render_resource_token array{};
    ok(khaoz_assets_texture_array_create(renderer, &desc, &array, nullptr));
    return array;
}

constexpr std::array<uint32_t, KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES / 4> ground_params{0x3f800000, 7, 9};

inline khaoz_assets_ground_material_desc ground_request(uint64_t key, khaoz_render_resource_token albedo,
                                                        khaoz_render_resource_token surface = 0) {
    return {.size = sizeof(khaoz_assets_ground_material_desc),
            .version = KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            .caller_key = key,
            .family = static_cast<uint32_t>(surface == 0 ? KHAOZ_ASSETS_FAMILY_TILE : KHAOZ_ASSETS_FAMILY_RELIEF),
            .reserved = 0,
            .albedo = albedo,
            .surface = surface,
            .params = ground_params.data(),
            .params_bytes =
                surface == 0 ? KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES : KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES,
            .sampler_filter = KHAOZ_GPU_FILTER_ANISOTROPIC,
            .max_anisotropy = 16,
            .mip_lod_bias = 1};
}

} // namespace khaoz::render::test
