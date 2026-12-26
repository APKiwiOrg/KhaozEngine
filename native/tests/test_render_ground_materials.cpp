#include "render/asset_checks.hpp"
#include "render/directional_shadow_casters.hpp"
#include "render/point_shadow_casters.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <span>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::render;
using namespace khaoz::render::test;

constexpr uint32_t cascade_map_slot = 7;
constexpr uint32_t water_slot = 15;

void register_ground(khaoz_renderer_token renderer, std::string_view id, std::span<const uint32_t> kinds) {
    std::vector<khaoz_gpu_shader_binding_v2> bindings;
    bindings.reserve(kinds.size());
    std::array<uint32_t, 3> slots{};
    for (uint32_t index = 0; index < kinds.size(); ++index)
        bindings.push_back(reflected_binding(index, kinds[index], KHAOZ_GPU_SHADER_FRAGMENT, slots));
    for (auto& binding : bindings)
        binding.set = 1;
    register_model(renderer, id, false, bindings);
}

void register_ground_programs(khaoz_renderer_token renderer) {
    constexpr uint32_t params = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    constexpr uint32_t image = KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY;
    constexpr uint32_t sampler = KHAOZ_GPU_RESOURCE_SAMPLER;
    register_ground(renderer, "ground.tile", std::array{params, image, sampler, image, sampler, image, image});
    for (const std::string_view id : {"ground.relief", "ground.splat"})
        register_ground(renderer, id, std::array{params, image, image, sampler, image, sampler, image, image});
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

khaoz_render_resource_token create_array(khaoz_renderer_token renderer, array_shape shape) {
    const array_source source{shape};
    const auto desc = source.request(1);
    khaoz_render_resource_token array{};
    ok(khaoz_assets_texture_array_create(renderer, &desc, &array, nullptr));
    return array;
}

constexpr std::array<uint32_t, KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES / 4> params{0x3f800000, 7, 9};

khaoz_assets_ground_material_desc ground_request(uint64_t key, khaoz_render_resource_token albedo,
                                                 khaoz_render_resource_token surface = 0) {
    return {.size = sizeof(khaoz_assets_ground_material_desc),
            .version = KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            .caller_key = key,
            .family = static_cast<uint32_t>(surface == 0 ? KHAOZ_ASSETS_FAMILY_TILE : KHAOZ_ASSETS_FAMILY_RELIEF),
            .reserved = 0,
            .albedo = albedo,
            .surface = surface,
            .params = params.data(),
            .params_bytes =
                surface == 0 ? KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES : KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES,
            .sampler_filter = KHAOZ_GPU_FILTER_ANISOTROPIC,
            .max_anisotropy = 16,
            .mip_lod_bias = 1};
}

khaoz_assets_ground_material_desc splat_request(uint64_t key, khaoz_render_resource_token albedo,
                                                khaoz_render_resource_token normal_map) {
    auto desc = ground_request(key, albedo, normal_map);
    desc.family = KHAOZ_ASSETS_FAMILY_SPLAT;
    desc.params_bytes = KHAOZ_ASSETS_GROUND_SPLAT_PARAMS_BYTES;
    return desc;
}

khaoz_render_resource_token create_ground(khaoz_renderer_token renderer,
                                          const khaoz_assets_ground_material_desc& desc) {
    khaoz_render_resource_token material{};
    ok(khaoz_assets_ground_material_create(renderer, &desc, &material, nullptr));
    return material;
}

struct mesh_ground {
    khaoz_render_resource_token material;
    uint32_t program;
    uint64_t key{first_mesh_key};
};

khaoz_assets_mesh_desc ground_mesh(const mesh_ground& ground) {
    auto desc = mesh_request(ground.material);
    desc.program = ground.program;
    desc.caller_key = ground.key;
    return desc;
}

khaoz_render_resource_token create_mesh(khaoz_renderer_token renderer, const khaoz_assets_mesh_desc& desc) {
    khaoz_render_resource_token mesh{};
    ok(khaoz_assets_mesh_create(renderer, &desc, &mesh, nullptr));
    return mesh;
}

using bounds = std::array<uint64_t, 2>;

// The bounds of the field that a create call refuses in a changed descriptor.
template <typename Desc, typename Edit>
bounds refused_field(khaoz_renderer_token renderer, auto create, Desc desc, Edit edit, khaoz_assets_field field) {
    edit(desc);
    khaoz_render_resource_token token = 1;
    khaoz_render_refusal refusal{};
    CHECK(create(renderer, &desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(token == 0);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
    CHECK(refusal.block_index == field);
    return {refusal.expected, refusal.actual};
}

TEST_SUITE("RenderGroundMaterials") {
    TEST_CASE("AnArrayTakesItsSmallerLevelsFromTheCallerOrTheGpu") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto read = [&](const array_source& source, uint32_t levels) {
                const auto desc = source.request(levels);
                khaoz_render_resource_token array{};
                ok(khaoz_assets_texture_array_create(scene.renderer, &desc, &array, nullptr));
                // Eight texels, then two and one, for each layer.
                std::vector<std::byte> bytes(size_t{source.shape.layers} * (levels == 1 ? 32 : 44));
                ok(khaoz_assets_ground_read(scene.renderer, array, bytes.data(), static_cast<uint32_t>(bytes.size()),
                                            nullptr));
                ok(khaoz_assets_release(scene.renderer, array, nullptr));
                expect_stale_release(scene, KHAOZ_ASSETS_TEXTURE_ARRAY, array);
                return bytes;
            };
            const auto images_in_turn = [](const array_source& source) {
                std::vector<std::byte> bytes;
                for (const auto& image : source.pixels)
                    bytes.insert(bytes.end(), image.begin(), image.end());
                return bytes;
            };

            const array_source supplied{{.layers = 3, .supplied = 3}};
            CHECK(read(supplied, 3) == images_in_turn(supplied));
            const array_source flat{{.layers = 2, .supplied = 1}};
            CHECK(read(flat, 1) == images_in_turn(flat));
            // A generated level of a layer in one shade has that shade.
            const array_source generated{{.layers = 3, .supplied = 1}};
            const auto chain = read(generated, 3);
            for (size_t layer = 0; layer < 3; ++layer)
                CHECK(std::ranges::count(std::span{chain}.subspan(layer * 44, 44), generated.pixels[layer].front()) ==
                      44);
        }
        device.verify_and_close();
    }

    TEST_CASE("OneLevelOfOneLayerReadsAlone") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const array_source source{{.layers = 3, .supplied = 3}};
            const auto desc = source.request(3);
            khaoz_render_resource_token array{};
            ok(khaoz_assets_texture_array_create(scene.renderer, &desc, &array, nullptr));
            for (uint32_t index = 0; index < source.pixels.size(); ++index) {
                const auto& expected = source.pixels[index];
                std::vector<std::byte> bytes(expected.size());
                ok(khaoz_assets_texture_array_read_level(scene.renderer, array, index % 3, index / 3, bytes.data(),
                                                         static_cast<uint32_t>(bytes.size()), nullptr));
                CHECK(bytes == expected);
            }

            std::array<std::byte, 32> pixels{};
            const auto refused = [&](uint32_t level, uint32_t layer, uint32_t size, khaoz_assets_field field) {
                khaoz_render_refusal refusal{};
                CHECK(khaoz_assets_texture_array_read_level(scene.renderer, array, level, layer, pixels.data(), size,
                                                            &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_TEXTURE_ARRAY);
                CHECK(refusal.block_index == field);
                return bounds{refusal.expected, refusal.actual};
            };
            CHECK(refused(3, 0, 4, KHAOZ_ASSETS_LEVEL_COUNT) == bounds{3, 3});
            CHECK(refused(0, 3, 32, KHAOZ_ASSETS_LAYER_COUNT) == bounds{3, 3});
            CHECK(refused(1, 0, 32, KHAOZ_ASSETS_PIXEL_BYTES) == bounds{8, 32});
        }
        device.verify_and_close();
    }

    TEST_CASE("AnArrayRefusesALayoutItsImagesDoNotFill") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const array_source source{{.layers = 2, .supplied = 3}};
            const auto refused = [&](auto edit, khaoz_assets_field field) {
                return refused_field(scene.renderer, khaoz_assets_texture_array_create, source.request(3), edit, field);
            };
            CHECK(refused([](auto& desc) { desc.width = 0; }, KHAOZ_ASSETS_WIDTH) == bounds{1, 0});
            CHECK(refused([](auto& desc) { desc.height = 0; }, KHAOZ_ASSETS_HEIGHT) == bounds{1, 0});
            CHECK(refused([](auto& desc) { desc.format = KHAOZ_GPU_FORMAT_R8_UNORM; }, KHAOZ_ASSETS_FORMAT) ==
                  bounds{KHAOZ_GPU_FORMAT_RGBA8_UNORM, KHAOZ_GPU_FORMAT_R8_UNORM});
            CHECK(refused([](auto& desc) { desc.layer_count = 0; }, KHAOZ_ASSETS_LAYER_COUNT) == bounds{1, 0});
            for (const uint32_t levels : {0U, 4U})
                CHECK(refused([=](auto& desc) { desc.level_count = levels; }, KHAOZ_ASSETS_LEVEL_COUNT) ==
                      bounds{3, levels});
            for (const uint32_t levels : {0U, 2U})
                CHECK(refused([=](auto& desc) { desc.supplied_levels = levels; }, KHAOZ_ASSETS_SUPPLIED_LEVELS) ==
                      bounds{3, levels});
            CHECK(refused([](auto& desc) { desc.images = nullptr; }, KHAOZ_ASSETS_PIXELS) == bounds{1, 0});
            CHECK(refused([](auto& desc) { desc.image_count = 5; }, KHAOZ_ASSETS_IMAGE_COUNT) == bounds{6, 5});

            auto images = source.images;
            const auto refused_image = [&](auto edit, khaoz_assets_field field) {
                images = source.images;
                edit(images[4]);
                return refused([&](auto& desc) { desc.images = images.data(); }, field);
            };
            CHECK(refused_image([](auto& image) { image.pixels = nullptr; }, KHAOZ_ASSETS_PIXELS) == bounds{1, 0});
            CHECK(refused_image([](auto& image) { image.pixel_bytes = 32; }, KHAOZ_ASSETS_PIXEL_BYTES) ==
                  bounds{8, 32});
            CHECK(refused_image([](auto& image) { image.reserved = 7; }, KHAOZ_ASSETS_RESERVED) == bounds{0, 7});
        }
        device.verify_and_close();
    }

    TEST_CASE("AMaterialRefusesArraysParamsAndProgramsThatDoNotFitItsFamily") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto renderer = scene.renderer;
            const auto albedo = create_array(renderer, {.layers = 3});
            const auto wide = create_array(renderer, {.layers = KHAOZ_ASSETS_GROUND_MAX_LAYERS + 1});
            const auto plain = ground_request(5, albedo);
            const auto relief = ground_request(6, albedo, albedo);

            khaoz_render_resource_token material = 1;
            khaoz_render_refusal refusal{};
            CHECK(khaoz_assets_ground_material_create(renderer, &plain, &material, &refusal) ==
                  KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_GROUND_MATERIAL);
            register_ground_programs(renderer);

            const auto refused = [&](const auto& base, auto edit, khaoz_assets_field field) {
                return refused_field(renderer, khaoz_assets_ground_material_create, base, edit, field);
            };
            CHECK(refused(plain, [](auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            for (const uint32_t family : {0U, 4U})
                CHECK(refused(
                          plain, [=](auto& desc) { desc.family = family; }, KHAOZ_ASSETS_FAMILY) == bounds{3, family});
            CHECK(refused(plain, [](auto& desc) { desc.reserved = 7; }, KHAOZ_ASSETS_RESERVED) == bounds{0, 7});
            CHECK(
                refused(plain, [&](auto& desc) { desc.surface = albedo; }, KHAOZ_ASSETS_SURFACE) == bounds{0, albedo});
            CHECK(refused(relief, [](auto& desc) { desc.surface = 0; }, KHAOZ_ASSETS_SURFACE) == bounds{1, 0});
            const auto five = create_array(renderer, {.layers = KHAOZ_ASSETS_GROUND_SPLAT_LAYERS});
            const auto splat = splat_request(7, five, five);
            CHECK(refused(splat, [](auto& desc) { desc.surface = 0; }, KHAOZ_ASSETS_SURFACE) == bounds{1, 0});
            CHECK(refused(splat, [&](auto& desc) { desc.albedo = albedo; }, KHAOZ_ASSETS_LAYER_COUNT) == bounds{5, 3});
            CHECK(refused(splat, [&](auto& desc) { desc.surface = albedo; }, KHAOZ_ASSETS_LAYER_COUNT) == bounds{5, 3});
            CHECK(refused(
                      splat, [](auto& desc) { desc.params_bytes = 4144; }, KHAOZ_ASSETS_PARAMS_BYTES) ==
                  bounds{112, 4144});
            CHECK(refused(plain, [&](auto& desc) { desc.albedo = wide; }, KHAOZ_ASSETS_LAYER_COUNT) == bounds{64, 65});
            CHECK(refused(relief, [&](auto& desc) { desc.surface = wide; }, KHAOZ_ASSETS_LAYER_COUNT) == bounds{3, 65});
            CHECK(refused(plain, [](auto& desc) { desc.params = nullptr; }, KHAOZ_ASSETS_PARAMS) == bounds{1, 0});
            CHECK(refused(
                      plain, [](auto& desc) { desc.params_bytes = 4144; }, KHAOZ_ASSETS_PARAMS_BYTES) ==
                  bounds{2080, 4144});
            CHECK(refused(
                      relief, [](auto& desc) { desc.params_bytes = 2080; }, KHAOZ_ASSETS_PARAMS_BYTES) ==
                  bounds{4144, 2080});
            CHECK(refused(
                      plain, [](auto& desc) { desc.sampler_filter = 3; }, KHAOZ_ASSETS_SAMPLER_FILTER) == bounds{2, 3});

            const auto tile = create_ground(renderer, plain);
            CHECK(khaoz_assets_ground_material_create(renderer, &plain, &material, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == plain.caller_key);
            CHECK(refused_field(
                      renderer, khaoz_assets_mesh_create, ground_mesh({.material = tile, .program = 5}), [](auto&) {},
                      KHAOZ_ASSETS_PROGRAM) == bounds{4, 5});
            CHECK(refused_field(
                      renderer, khaoz_assets_mesh_create,
                      ground_mesh({.material = tile, .program = KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF}), [](auto&) {},
                      KHAOZ_ASSETS_PROGRAM) == bounds{1, 2});
            CHECK(refused_field(
                      renderer, khaoz_assets_mesh_create,
                      ground_mesh({.material = tile, .program = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT}), [](auto&) {},
                      KHAOZ_ASSETS_PROGRAM) == bounds{1, 4});
            CHECK(refused_field(
                      renderer, khaoz_assets_mesh_create,
                      ground_mesh(
                          {.material = create_ground(renderer, splat), .program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE}),
                      [](auto&) {}, KHAOZ_ASSETS_PROGRAM) == bounds{4, 1});
            for (const auto& [token, program, expected] :
                 {std::array<uint64_t, 3>{tile, KHAOZ_ASSETS_PROGRAM_MODEL, KHAOZ_ASSETS_MATERIAL},
                  std::array<uint64_t, 3>{albedo, KHAOZ_ASSETS_PROGRAM_GROUND_TILE, KHAOZ_ASSETS_GROUND_MATERIAL}}) {
                const auto desc = ground_mesh({.material = token, .program = static_cast<uint32_t>(program)});
                CHECK(khaoz_assets_mesh_create(renderer, &desc, &material, &refusal) == KHAOZ_ERROR_WRONG_KIND);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_KIND);
                CHECK(refusal.expected == expected);
            }

            std::array<uint32_t, KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES / 4> held{};
            ok(khaoz_assets_ground_read(renderer, tile, held.data(), sizeof(held), nullptr));
            CHECK(std::ranges::equal(held, std::span{params}.first(held.size())));
            CHECK(khaoz_assets_ground_read(renderer, tile, held.data(), sizeof(held) - 4, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.expected == sizeof(held));
        }
        device.verify_and_close();
    }

    TEST_CASE("GroundLosesItsSurfaceWithTheMaterialAndKeepsItsMesh") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto renderer = scene.renderer;
            register_ground_programs(renderer);
            const auto& assets = resolve(renderer).assets;
            const auto surface_of = [&](khaoz_render_resource_token mesh) { return present(assets.mesh(mesh)).ground; };
            const auto albedo = create_array(renderer, {.layers = 2});
            const auto normals_and_heights = create_array(renderer, {.layers = 1});
            const auto request = ground_request(9, albedo, normals_and_heights);
            const auto material = create_ground(renderer, request);
            const auto tile = create_mesh(
                renderer, ground_mesh({.material = material, .program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE, .key = 1}));
            const auto relief = create_mesh(
                renderer, ground_mesh({.material = material, .program = KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF, .key = 2}));
            const auto hex = create_mesh(
                renderer,
                ground_mesh({.material = material, .program = KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX, .key = 3}));
            const auto bare = create_mesh(
                renderer, ground_mesh({.material = 0, .program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE, .key = 4}));

            REQUIRE(surface_of(tile).set.id() != 0);
            REQUIRE(surface_of(relief).set.id() != 0);
            CHECK(surface_of(tile).set.id() != surface_of(relief).set.id());
            CHECK(surface_of(hex).set.id() == surface_of(relief).set.id());
            CHECK(surface_of(hex).program == KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF_HEX);
            CHECK(surface_of(relief).material_key == request.caller_key);
            CHECK(surface_of(bare).is_ground());
            CHECK(surface_of(bare).set.id() == 0);

            khaoz_render_refusal refusal{};
            for (const auto array : {albedo, normals_and_heights}) {
                CHECK(khaoz_assets_release(renderer, array, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
            }

            ok(khaoz_assets_ground_material_unpublish(renderer, material, nullptr));
            for (const auto mesh : {tile, relief, hex}) {
                CHECK(surface_of(mesh).is_ground());
                CHECK(surface_of(mesh).set.id() == 0);
            }
            // The next owner of the key takes nothing over and loses nothing when the old material goes.
            const auto next = create_ground(renderer, request);
            CHECK(surface_of(tile).set.id() == 0);
            ok(khaoz_assets_release(renderer, material, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_GROUND_MATERIAL, material);
            khaoz_render_resource_token duplicate{};
            CHECK(khaoz_assets_ground_material_create(renderer, &request, &duplicate, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);

            CHECK(present(assets.mesh(tile)).vertices.id() != 0);
            for (const auto token : {tile, relief, hex, bare, next, albedo, normals_and_heights})
                ok(khaoz_assets_release(renderer, token, nullptr));

            const auto layers = create_array(renderer, {.layers = KHAOZ_ASSETS_GROUND_SPLAT_LAYERS});
            const auto terrain = create_ground(renderer, splat_request(9, layers, layers));
            const auto chunk = create_mesh(
                renderer, ground_mesh({.material = terrain, .program = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, .key = 1}));
            CHECK(surface_of(chunk).set.id() != 0);
            ok(khaoz_assets_ground_material_unpublish(renderer, terrain, nullptr));
            CHECK(surface_of(chunk).program == KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT);
            CHECK(surface_of(chunk).set.id() == 0);
            for (const auto token : {terrain, chunk, layers})
                ok(khaoz_assets_release(renderer, token, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("TerrainCastsOnlyWhereTheSceneLetsIt") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto renderer = scene.renderer;
            register_ground_programs(renderer);
            const auto layers = create_array(renderer, {.layers = KHAOZ_ASSETS_GROUND_SPLAT_LAYERS});
            const auto splat = create_ground(renderer, splat_request(1, layers, layers));
            const auto tile = create_ground(renderer, ground_request(2, layers));
            create_mesh(renderer,
                        ground_mesh({.material = tile, .program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE, .key = 1}));
            create_mesh(renderer,
                        ground_mesh({.material = splat, .program = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, .key = 2}));
            create_mesh(renderer, ground_mesh({.material = 0, .program = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, .key = 3}));
            std::array<khaoz_render_rigid_instance, 3> drawn{};
            for (uint64_t key = 1; auto& instance : drawn) {
                instance.mesh_key = key++;
                instance.flags = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
                for (const size_t diagonal : {0, 5, 10, 15})
                    instance.transform[diagonal] = 1;
            }
            packed_rigid_instances rigid;
            rigid.pack(std::as_bytes(std::span{drawn}), {}, {}, true);
            // A foliage patch that names ground neither draws nor casts.
            for (const auto& instance : drawn) {
                CHECK(resolve(renderer).assets.mesh_for_packet(instance.mesh_key));
                CHECK_FALSE(resolve(renderer).assets.plant_mesh(instance.mesh_key));
            }

            directional_shadow_casters cascades;
            point_shadow_casters faces;
            const point_shadow_source light{};
            const auto counted = [&](bool terrain_casts) {
                khaoz_render_shadow_settings settings{};
                settings.terrain_casts_shadows = terrain_casts ? 1 : 0;
                const auto& assets = resolve(renderer).assets;
                cascades.collect(rigid, assets, settings);
                faces.collect(rigid, {}, assets, {.terrain_casts = terrain_casts});
                std::vector<point_caster_span> spans;
                faces.append_spans({.radius = 10}, point_caster_layer::all, spans);
                return std::array<size_t, 2>{cascades.candidates(), spans.size()};
            };
            const auto signature = [&] {
                point_shadow_request request{.source = &light, .absolute = {.radius = 10}, .relative = {}};
                faces.classify(request);
                return request.signature;
            };
            CHECK(counted(false) == std::array<size_t, 2>{1, 1});
            const auto without = signature();
            cascades.commit();
            CHECK(counted(false) == std::array<size_t, 2>{1, 1});
            CHECK_FALSE(cascades.changed());
            CHECK(signature() == without);

            CHECK(counted(true) == std::array<size_t, 2>{3, 3});
            CHECK(cascades.changed());
            CHECK(signature() != without);
            cascades.commit();
            CHECK(counted(false) == std::array<size_t, 2>{1, 1});
            CHECK(cascades.changed());
            CHECK(signature() == without);
        }
        device.verify_and_close();
    }

    TEST_CASE("OnlyAMovedShadowRowReplacesTheGroundSets") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto renderer = scene.renderer;
            register_ground_programs(renderer);
            auto& state = resolve(renderer);
            const auto material = create_ground(renderer, ground_request(9, create_array(renderer, {.layers = 1}),
                                                                         create_array(renderer, {.layers = 1})));
            const auto tile = create_mesh(
                renderer, ground_mesh({.material = material, .program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE, .key = 1}));
            const auto relief = create_mesh(
                renderer, ground_mesh({.material = material, .program = KHAOZ_ASSETS_PROGRAM_GROUND_RELIEF, .key = 2}));
            const auto layers = create_array(renderer, {.layers = KHAOZ_ASSETS_GROUND_SPLAT_LAYERS});
            const auto terrain = create_ground(renderer, splat_request(10, layers, layers));
            const auto chunk = create_mesh(
                renderer, ground_mesh({.material = terrain, .program = KHAOZ_ASSETS_PROGRAM_GROUND_SPLAT, .key = 3}));
            const auto sets = [&] {
                return std::array{present(state.assets.mesh(tile)).ground.set.id(),
                                  present(state.assets.mesh(relief)).ground.set.id(),
                                  present(state.assets.mesh(chunk)).ground.set.id()};
            };
            const auto first = sets();
            state.assets.ensure_material_sets();
            CHECK(sets() == first);

            const auto volumes = state.gpu.create_buffer(1024, gfx::buffer_usage::structured_read);
            state.rigid.bindings().publish(rigid_binding_owner::water, water_slot, {volumes.borrow().id(), 0, 1024});
            state.assets.ensure_material_sets();
            CHECK(sets() == first);

            using enum gfx::texture_usage;
            const auto atlas = state.gpu.create_texture({4, 4, gfx::pixel_format::r32_float, render_target | sampled});
            state.rigid.bindings().publish(rigid_binding_owner::cascade, cascade_map_slot, {atlas.borrow().id()});
            state.assets.ensure_material_sets();
            const auto second = sets();
            for (size_t set = 0; set < second.size(); ++set)
                CHECK(second.at(set) != first.at(set));
            state.assets.ensure_material_sets();
            CHECK(sets() == second);
        }
        device.verify_and_close();
    }
}

} // namespace
