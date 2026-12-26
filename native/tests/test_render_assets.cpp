#include "khaoz/khaoz_assets.h"
#include "render/gfx/recorder.hpp"
#include "render/renderer_state.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstring>
#include <limits>
#include <stdexcept>
#include <tuple>
#include <vector>

namespace {
using khaoz::gpu::test::ok;

using namespace khaoz::render::test;

constexpr std::array<uint32_t, 8> rgba{0xffce4517, 0xffce4517, 0xffce4517, 0xffce4517,
                                       0xffce4517, 0xffce4517, 0xffce4517, 0xffce4517};

khaoz_assets_texture_desc image(uint32_t levels = 3) {
    return {sizeof(khaoz_assets_texture_desc),
            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            4,
            2,
            KHAOZ_GPU_FORMAT_RGBA8_UNORM,
            levels,
            rgba.data(),
            sizeof(rgba),
            1};
}

namespace gfx = khaoz::render::gfx;
void check_incompatible_layout(const assets_fixture& scene, bool metal) {
    auto reflected = rigid_reflection();
    auto wrong_kind = std::ranges::find(reflected, 1u, &khaoz_gpu_shader_binding_v2::binding);
    REQUIRE(wrong_kind != reflected.end());
    wrong_kind->kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    register_rigid(scene.renderer, metal, reflected);

    const auto desc = material_request();
    khaoz_render_resource_token material = 1;
    khaoz_render_refusal refusal{};
    CHECK(khaoz_assets_material_create(scene.renderer, &desc, &material, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_PROGRAM_LAYOUT);
    CHECK(refusal.renderer == scene.renderer);
    CHECK(refusal.device == resolve(scene.renderer).gpu.borrow().id());
    CHECK(refusal.block_kind == KHAOZ_ASSETS_MATERIAL);
    CHECK(refusal.descriptor_value == 0);
    CHECK(material == 0);
}

template <typename T, size_t N>
void expect_texel(khaoz::render::renderer_state& state, uint32_t binding, gfx::pixel_format format,
                  const std::array<T, N>& texel) {
    const auto image = state.rigid.placeholder(binding);
    REQUIRE(image.id() != 0);
    const auto bytes = read_texels(state.gpu, image, {1, 1, format, gfx::texture_usage::sampled}, {0, sizeof(texel)});
    CHECK(std::ranges::equal(bytes, std::as_bytes(std::span{texel})));
}

void check_textures(const assets_fixture& scene) {
    auto& state = resolve(scene.renderer);
    const auto renderer = scene.renderer;
    for (const auto levels : {1U, 2U, 3U}) {
        const auto desc = image(levels);
        khaoz_render_resource_token token{};
        ok(khaoz_assets_texture_create(renderer, &desc, &token, nullptr));
        const auto view = present(state.assets.texture(token));
        CHECK(view.description.mip_levels == levels);
        const auto level_zero = read_texels(state.gpu, view.image, view.description, {0, 4});
        CHECK(std::ranges::equal(level_zero, std::as_bytes(std::span{rgba})));
        if (levels > 1) {
            const auto last_mip = read_texels(state.gpu, view.image, view.description, {levels - 1, 4});
            CHECK(std::ranges::equal(last_mip, std::as_bytes(std::span{rgba}).first(last_mip.size())));
        }
        ok(khaoz_assets_release(renderer, token, nullptr));
        expect_stale_release(scene, KHAOZ_ASSETS_TEXTURE, token);
    }
}

void check_placeholders(khaoz::render::renderer_state& state) {
    using enum gfx::pixel_format;
    REQUIRE(state.rigid.frame_uniform().id() != 0);
    expect_texel(state, 4, rgba8_unorm, std::array<uint8_t, 4>{128, 128, 255, 255});
    expect_texel(state, 9, r32_float, std::array{1.0f});
    expect_texel(state, 10, r32_float, std::array{1.0f});
    expect_texel(state, 14, rgba8_unorm, std::array<uint32_t, 1>{0});
    expect_texel(state, 16, rgba16_float, std::array<uint16_t, 4>{0x3c00, 0x3c00, 0x3c00, 0x3c00});
}

void check_materials(const assets_fixture& scene, bool metal) {
    auto& state = resolve(scene.renderer);
    const auto renderer = scene.renderer;
    const auto reflected = rigid_reflection();
    register_rigid(renderer, metal, reflected);
    const auto desc = image(1);
    khaoz_render_resource_token texture{}, material{};
    ok(khaoz_assets_texture_create(renderer, &desc, &texture, nullptr));
    const auto material_desc = material_request(texture, .5F);
    ok(khaoz_assets_material_create(renderer, &material_desc, &material, nullptr));
    const auto layout = state.rigid.layout_elements();
    for (const auto& binding : reflected) {
        CHECK(static_cast<uint32_t>(layout[binding.binding].kind) == binding.kind);
        CHECK(static_cast<uint32_t>(layout[binding.binding].stages) == binding.stages);
        CHECK_FALSE(layout[binding.binding].dynamic_offset);
    }
    for (const auto format : {KHAOZ_GPU_INDEX_UINT16, KHAOZ_GPU_INDEX_UINT32}) {
        khaoz_render_resource_token mesh{};
        khaoz_render_refusal refusal{};
        const auto geometry = mesh_request(material, format);
        ok(khaoz_assets_mesh_create(renderer, &geometry, &mesh, nullptr));
        const auto draw = present(state.assets.mesh_for_packet(geometry.caller_key));
        CHECK(draw.vertices.id() != 0);
        CHECK(draw.outline_normals.id() != 0);
        CHECK(draw.indices.id() != 0);
        CHECK(draw.index_count == geometry.index_count);
        CHECK(static_cast<uint32_t>(draw.index_format) == format);
        CHECK(draw.material.alpha_cutoff == .5f);
        CHECK(draw.material_set.id() != 0);
        expect_buffer(state.gpu, draw.vertices, vertices);
        expect_buffer(state.gpu, draw.outline_normals, normals);
        expect_buffer(state.gpu, draw.indices,
                      std::span{static_cast<const std::byte*>(geometry.indices), geometry.index_bytes});
        CHECK(khaoz_assets_release(renderer, material, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
        CHECK(refusal.actual == material);
        CHECK(refusal.expected == 1);
        if (format == KHAOZ_GPU_INDEX_UINT32) {
            khaoz_render_resource_token retirement{};
            ok(khaoz_assets_set_anisotropy(renderer, 0, &retirement, nullptr));
            const auto replacement = present(state.assets.mesh_for_packet(geometry.caller_key));
            if (state.gpu.supports_sampler_anisotropy()) {
                CHECK(replacement.material_set.id() != draw.material_set.id());
                REQUIRE(retirement != 0);
                ok(khaoz_assets_release(renderer, retirement, nullptr));
                expect_stale_release(scene, KHAOZ_ASSETS_SAMPLING_RETIREMENT, retirement);
            } else {
                CHECK(replacement.material_set.id() == draw.material_set.id());
                CHECK(retirement == 0);
            }
            CHECK(replacement.vertices.id() == draw.vertices.id());
        }
        ok(khaoz_assets_release(renderer, mesh, nullptr));
        CHECK_FALSE(state.assets.mesh(mesh));
        expect_stale_release(scene, KHAOZ_ASSETS_MESH, mesh);
    }
    khaoz_render_refusal refusal{};
    CHECK(khaoz_assets_release(renderer, texture, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
    CHECK(refusal.actual == texture);

    for (const auto slot : {&khaoz_assets_material_desc::albedo, &khaoz_assets_material_desc::normal,
                            &khaoz_assets_material_desc::roughness, &khaoz_assets_material_desc::emissive}) {
        auto invalid = material_desc;
        invalid.*slot = material;
        khaoz_render_resource_token invalid_material = 1;
        CHECK(khaoz_assets_material_create(renderer, &invalid, &invalid_material, &refusal) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(refusal.reason == KHAOZ_ASSETS_REASON_KIND);
        CHECK(refusal.expected == KHAOZ_ASSETS_TEXTURE);
        CHECK(refusal.actual == material);
        CHECK(invalid_material == 0);
    }

    auto all_discard = material_desc;
    all_discard.alpha_cutoff = 1.25F;
    khaoz_render_resource_token clipped{};
    ok(khaoz_assets_material_create(renderer, &all_discard, &clipped, nullptr));
    ok(khaoz_assets_release(renderer, clipped, nullptr));

    auto mapped = material_desc;
    mapped.albedo = 0;
    mapped.normal = mapped.roughness = mapped.emissive = texture;
    mapped.emissive_factor[1] = 1.75F;
    khaoz_render_resource_token shared{};
    ok(khaoz_assets_material_create(renderer, &mapped, &shared, nullptr));
    CHECK(khaoz_assets_release(renderer, texture, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(refusal.expected == 4);
    ok(khaoz_assets_release(renderer, shared, nullptr));
    CHECK(khaoz_assets_release(renderer, texture, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
    CHECK(refusal.expected == 1);
    ok(khaoz_assets_release(renderer, material, nullptr));
    expect_stale_release(scene, KHAOZ_ASSETS_MATERIAL, material);

    for (const auto& [token, reason, status] :
         {std::tuple{texture, KHAOZ_ASSETS_REASON_KIND, KHAOZ_ERROR_WRONG_KIND},
          std::tuple{material, KHAOZ_ASSETS_REASON_STALE, KHAOZ_ERROR_STALE_HANDLE}}) {
        const auto mesh = mesh_request(token);
        khaoz_render_resource_token invalid = 1;
        CHECK(khaoz_assets_mesh_create(renderer, &mesh, &invalid, &refusal) == status);
        CHECK(invalid == 0);
        CHECK(refusal.reason == reason);
        CHECK(refusal.expected == KHAOZ_ASSETS_MATERIAL);
        CHECK(refusal.actual == token);
    }
    ok(khaoz_assets_release(renderer, texture, nullptr));
    khaoz_render_resource_token invalid_material = 1;
    CHECK(khaoz_assets_material_create(renderer, &material_desc, &invalid_material, &refusal) ==
          KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
    CHECK(refusal.expected == KHAOZ_ASSETS_TEXTURE);
    CHECK(refusal.actual == texture);
    CHECK(invalid_material == 0);
}

void check_submitted_mesh_reader(const assets_fixture& scene, bool metal) {
    auto& state = resolve(scene.renderer);
    const auto reflected = rigid_reflection();
    register_rigid(scene.renderer, metal, reflected);
    const auto white = material_request();
    khaoz_render_resource_token material{}, mesh{};
    ok(khaoz_assets_material_create(scene.renderer, &white, &material, nullptr));
    const auto geometry = mesh_request(material);
    ok(khaoz_assets_mesh_create(scene.renderer, &geometry, &mesh, nullptr));
    const auto published = present(state.assets.mesh_for_packet(geometry.caller_key));

    const auto staging = state.gpu.create_buffer(sizeof(normals), gfx::buffer_usage::staging);
    const auto commands = state.gpu.create_commands();
    const auto fence = state.gpu.create_fence();
    const gfx::recorder recorder{state.gpu.borrow(), commands.borrow()};
    recorder.begin();
    ok(khaoz_gpu_commands_copy_buffer(state.gpu.borrow().id(), commands.borrow().id(), published.outline_normals.id(),
                                      0, staging.borrow().id(), 0, sizeof(normals), nullptr));
    recorder.end();
    CHECK_FALSE(state.gpu.fence_signaled(fence.borrow()));
    state.gpu.submit(commands.borrow(), fence.borrow());

    ok(khaoz_assets_mesh_unpublish(scene.renderer, mesh, nullptr));
    CHECK_FALSE(state.assets.mesh_for_packet(geometry.caller_key));
    const auto retained = present(state.assets.mesh(mesh));
    CHECK(retained.outline_normals.id() == published.outline_normals.id());
    REQUIRE(state.gpu.drain());
    REQUIRE(state.gpu.fence_signaled(fence.borrow()));
    ok(khaoz_assets_release(scene.renderer, mesh, nullptr));
    CHECK_FALSE(state.assets.mesh(mesh));

    expect_mapped_buffer(state.gpu, staging.borrow(), normals);
    ok(khaoz_assets_release(scene.renderer, material, nullptr));
}

TEST_SUITE("RenderAssets") {
    TEST_CASE("UploadsBothMipPoliciesAndTheDefaultTexels") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& state = resolve(scene.renderer);
            check_textures(scene);
            check_placeholders(state);
        }
        device.verify_and_close();
    }

    TEST_CASE("GradeLookKeysResolveOnlyWhilePublishedAndOldReleasePreservesReplacement") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& assets = resolve(scene.renderer).assets;
            const std::vector<uint16_t> image(KHAOZ_ASSETS_GRADE_ATLAS_BYTES / sizeof(uint16_t), 0x3c00);
            const khaoz_assets_grade_look_desc desc{sizeof(khaoz_assets_grade_look_desc),
                                                    KHAOZ_ASSETS_DESCRIPTOR_VERSION, 42, image.data(),
                                                    KHAOZ_ASSETS_GRADE_ATLAS_BYTES};
            khaoz_render_resource_token first{}, second{};
            khaoz_render_refusal refusal{};
            auto short_desc = desc;
            short_desc.pixel_bytes -= 8;
            CHECK(khaoz_assets_grade_look_create(scene.renderer, &short_desc, &first, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(first == 0);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_GRADE_LOOK);
            CHECK(refusal.block_index == KHAOZ_ASSETS_PIXEL_BYTES);
            CHECK(refusal.expected == KHAOZ_ASSETS_GRADE_ATLAS_BYTES);
            CHECK(refusal.actual == short_desc.pixel_bytes);
            ok(khaoz_assets_grade_look_create(scene.renderer, &desc, &first, nullptr));
            const auto initial_atlas = assets.grade_atlas(desc.caller_key);
            REQUIRE(initial_atlas.id() != 0);
            CHECK(khaoz_assets_grade_look_create(scene.renderer, &desc, &second, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == desc.caller_key);
            CHECK(second == 0);

            ok(khaoz_assets_grade_look_unpublish(scene.renderer, first, nullptr));
            CHECK(assets.grade_atlas(desc.caller_key).id() == 0);
            std::vector<uint16_t> atlas(image.size());
            ok(khaoz_assets_grade_look_read_atlas(scene.renderer, first, atlas.data(), KHAOZ_ASSETS_GRADE_ATLAS_BYTES,
                                                  nullptr));
            CHECK(atlas == image);
            ok(khaoz_assets_grade_look_create(scene.renderer, &desc, &second, nullptr));
            const auto new_atlas = assets.grade_atlas(desc.caller_key);
            REQUIRE(new_atlas.id() != initial_atlas.id());
            ok(khaoz_assets_release(scene.renderer, first, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_GRADE_LOOK, first);
            CHECK(assets.grade_atlas(desc.caller_key).id() == new_atlas.id());
            ok(khaoz_assets_release(scene.renderer, second, nullptr));
            CHECK(assets.grade_atlas(desc.caller_key).id() == 0);
        }
        device.verify_and_close();
    }

    TEST_CASE("WaterFieldKeysResolvePerKindWhilePublishedAndKeepTheirTexels") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto& store = resolve(scene.renderer).assets.water_fields();
            const std::array<float, 6> depths{2.5F, -1.0F, 0.0F, 4.0F, 1e-30F, 8.0F};
            const std::array<uint16_t, 16> shore{0x3c00, 0, 0, 0, 0xc000, 0, 0, 0, 0x5640, 0, 0, 0, 0x0001, 0, 0, 0};
            const khaoz_assets_water_optics_desc optics{sizeof(khaoz_assets_water_optics_desc),
                                                        KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                        42,
                                                        depths.data(),
                                                        sizeof(depths),
                                                        3,
                                                        2,
                                                        KHAOZ_ASSETS_WATER_OPTICS_BILINEAR};
            const khaoz_assets_water_bathymetry_desc bathymetry{sizeof(khaoz_assets_water_bathymetry_desc),
                                                                KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                                42,
                                                                shore.data(),
                                                                sizeof(shore),
                                                                2};
            khaoz_render_resource_token first{}, second{}, floor{};
            khaoz_render_refusal refusal{};
            using bounds = std::array<uint64_t, 2>;
            const auto refuses = [&](auto create, auto change, khaoz_assets_kind kind, khaoz_assets_field field) {
                auto desc = change;
                refusal = {};
                CHECK(create(scene.renderer, &desc, &first, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(first == 0);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_kind == kind);
                CHECK(refusal.block_index == field);
                return bounds{refusal.expected, refusal.actual};
            };
            const auto bad_optics = [&](auto edit, khaoz_assets_field field) {
                auto desc = optics;
                edit(desc);
                return refuses(khaoz_assets_water_optics_create, desc, KHAOZ_ASSETS_WATER_OPTICS, field);
            };
            const auto bad_bathymetry = [&](auto edit, khaoz_assets_field field) {
                auto desc = bathymetry;
                edit(desc);
                return refuses(khaoz_assets_water_bathymetry_create, desc, KHAOZ_ASSETS_WATER_BATHYMETRY, field);
            };
            constexpr uint64_t past = KHAOZ_ASSETS_WATER_FIELD_MAX_SIDE + 1;
            CHECK(bad_optics([](auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            CHECK(bad_optics([](auto& desc) { desc.width = 1; }, KHAOZ_ASSETS_WIDTH) == bounds{2, 1});
            CHECK(bad_optics([](auto& desc) { desc.height = past; }, KHAOZ_ASSETS_HEIGHT) == bounds{past - 1, past});
            CHECK(bad_optics([](auto& desc) { desc.mode = 3; }, KHAOZ_ASSETS_MODE) == bounds{2, 3});
            CHECK(bad_optics([](auto& desc) { desc.mode = 0; }, KHAOZ_ASSETS_MODE) == bounds{2, 0});
            CHECK(bad_optics([](auto& desc) { desc.pixels = nullptr; }, KHAOZ_ASSETS_PIXELS) == bounds{1, 0});
            CHECK(bad_optics([](auto& desc) { desc.pixel_bytes -= 4; }, KHAOZ_ASSETS_PIXEL_BYTES) == bounds{24, 20});
            CHECK(bad_bathymetry([](auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            CHECK(bad_bathymetry([](auto& desc) { desc.resolution = past; }, KHAOZ_ASSETS_WIDTH) ==
                  bounds{past - 1, past});
            CHECK(bad_bathymetry([](auto& desc) { desc.pixel_bytes *= 2; }, KHAOZ_ASSETS_PIXEL_BYTES) ==
                  bounds{32, 64});

            const std::vector<float> waves(size_t{32} * 32 * 2 * 4, 1.5F);
            const khaoz_assets_water_spectrum_desc spectrum{.size = sizeof(khaoz_assets_water_spectrum_desc),
                                                            .version = KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                                            .caller_key = 42,
                                                            .pixels = waves.data(),
                                                            .pixel_bytes = 32768,
                                                            .resolution = 32,
                                                            .cascade_count = 2,
                                                            .tile_metres = {250, 60, 0},
                                                            .slope_variance = {0.5F, 0.25F, 0},
                                                            .mean_wave_number = {0.125F, 2, 0},
                                                            .significant_height = 3};
            const auto bad_spectrum = [&](auto edit, khaoz_assets_field field) {
                auto desc = spectrum;
                edit(desc);
                return refuses(khaoz_assets_water_spectrum_create, desc, KHAOZ_ASSETS_WATER_SPECTRUM, field);
            };
            CHECK(bad_spectrum([](auto& desc) { desc.caller_key = 0; }, KHAOZ_ASSETS_CALLER_KEY) == bounds{1, 0});
            for (const uint32_t side : {16U, 48U, 512U})
                CHECK(bad_spectrum([=](auto& desc) { desc.resolution = side; }, KHAOZ_ASSETS_WIDTH) ==
                      bounds{256, side});
            for (const uint32_t count : {0U, 4U})
                CHECK(bad_spectrum([=](auto& desc) { desc.cascade_count = count; }, KHAOZ_ASSETS_CASCADE_COUNT) ==
                      bounds{3, count});
            CHECK(bad_spectrum([](auto& desc) { desc.cascade_count = 1; }, KHAOZ_ASSETS_PIXEL_BYTES) ==
                  bounds{16384, 32768});

            // One key names a field of each kind.
            ok(khaoz_assets_water_optics_create(scene.renderer, &optics, &first, nullptr));
            ok(khaoz_assets_water_bathymetry_create(scene.renderer, &bathymetry, &floor, nullptr));
            khaoz_render_resource_token sea{};
            ok(khaoz_assets_water_spectrum_create(scene.renderer, &spectrum, &sea, nullptr));
            const auto swell = store.find_spectrum(42).value_or(khaoz::render::water_spectrum{});
            CHECK(swell.token == sea);
            CHECK(swell.facts.resolution == 32);
            CHECK(swell.facts.cascades == 2);
            CHECK(swell.facts.tile_metres == std::array{250.0F, 60.0F, 0.0F});
            CHECK(swell.facts.slope_variance == std::array{0.5F, 0.25F, 0.0F});
            CHECK(swell.facts.mean_wave_number == std::array{0.125F, 2.0F, 0.0F});
            CHECK(swell.facts.significant_height == 3.0F);
            using identity = std::tuple<khaoz_render_resource_token, uint32_t, uint32_t, uint32_t>;
            const auto live = [&](khaoz_assets_kind kind) {
                const auto field = store.find(kind, 42);
                return field ? identity{field->token, field->facts.width, field->facts.height, field->facts.mode}
                             : identity{};
            };
            constexpr uint32_t bilinear = KHAOZ_ASSETS_WATER_OPTICS_BILINEAR;
            CHECK(live(KHAOZ_ASSETS_WATER_OPTICS) == identity{first, 3U, 2U, bilinear});
            CHECK(live(KHAOZ_ASSETS_WATER_BATHYMETRY) == identity{floor, 2U, 2U, 0U});
            CHECK(khaoz_assets_water_optics_create(scene.renderer, &optics, &second, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(second == 0);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == 42);

            ok(khaoz_assets_water_field_unpublish(scene.renderer, first, nullptr));
            CHECK_FALSE(store.find(KHAOZ_ASSETS_WATER_OPTICS, 42));
            CHECK(store.find(KHAOZ_ASSETS_WATER_BATHYMETRY, 42));
            auto read_depths = depths;
            read_depths.fill(0);
            ok(khaoz_assets_water_field_read(scene.renderer, first, read_depths.data(), sizeof(read_depths), nullptr));
            CHECK(read_depths == depths);
            auto read_shore = shore;
            read_shore.fill(0);
            ok(khaoz_assets_water_field_read(scene.renderer, floor, read_shore.data(), sizeof(read_shore), nullptr));
            CHECK(read_shore == shore);
            CHECK(khaoz_assets_water_field_read(scene.renderer, floor, read_shore.data(), sizeof(read_shore) - 8,
                                                &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_WATER_BATHYMETRY);
            CHECK(refusal.expected == sizeof(read_shore));

            ok(khaoz_assets_water_field_unpublish(scene.renderer, sea, nullptr));
            CHECK_FALSE(store.find_spectrum(42));
            std::vector<float> read_waves(waves.size());
            ok(khaoz_assets_water_field_read(scene.renderer, sea, read_waves.data(), spectrum.pixel_bytes, nullptr));
            CHECK(read_waves == waves);
            ok(khaoz_assets_release(scene.renderer, sea, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_WATER_SPECTRUM, sea);

            ok(khaoz_assets_water_optics_create(scene.renderer, &optics, &second, nullptr));
            ok(khaoz_assets_release(scene.renderer, first, nullptr));
            expect_stale_release(scene, KHAOZ_ASSETS_WATER_OPTICS, first);
            CHECK(live(KHAOZ_ASSETS_WATER_OPTICS) == identity{second, 3U, 2U, bilinear});
            ok(khaoz_assets_release(scene.renderer, second, nullptr));
            CHECK_FALSE(store.find(KHAOZ_ASSETS_WATER_OPTICS, 42));
            CHECK(khaoz_assets_water_field_unpublish(scene.renderer, first, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
        }
        device.verify_and_close();
    }

    TEST_CASE("RigidBindingsUseReflectionAndKeepDependenciesLive") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            check_materials(scene, false);
        }
        device.verify_and_close();
    }

    TEST_CASE("CompleteRigidReflectionWithTheWrongKindRefusesTheMaterial") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            check_incompatible_layout(scene, false);
        }
        device.verify_and_close();
    }

    TEST_CASE("SubmittedMeshReaderSurvivesUnpublishingUntilCompletion") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            check_submitted_mesh_reader(scene, false);
        }
        device.verify_and_close();
    }

    TEST_CASE("AnisotropyUsesWrapAndClampsOrFallsBackToTrilinear") {
        using khaoz::render::asset_store;
        const auto high = asset_store::material_sampling(32, true);
        CHECK(high.filter == gfx::sampler_filter::anisotropic);
        CHECK(high.max_anisotropy == 16);
        CHECK(high.address_u == gfx::sampler_address::wrap);
        CHECK(high.address_v == gfx::sampler_address::wrap);
        CHECK(high.address_w == gfx::sampler_address::wrap);
        CHECK(high.mip_lod_bias == 0);
        CHECK(asset_store::material_sampling(0, true).filter == gfx::sampler_filter::linear);
        CHECK(asset_store::material_sampling(16, false).filter == gfx::sampler_filter::linear);
    }
    TEST_CASE("TextureUnpublishRemovesOnlyItsOwnKeyAndReleaseInvalidatesItsToken") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            khaoz_render_resource_token original{};
            const auto full = image();
            ok(khaoz_assets_texture_create(scene.renderer, &full, &original, nullptr));
            CHECK(original != 0);
            auto& store = resolve(scene.renderer).assets;
            const auto original_image = present(store.texture(original)).image;
            CHECK(store.texture_for_packet(full.caller_key).id() == original_image.id());
            khaoz_render_refusal refusal{};
            khaoz_render_resource_token replacement{};
            CHECK(khaoz_assets_texture_create(scene.renderer, &full, &replacement, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == full.caller_key);
            CHECK(replacement == 0);

            ok(khaoz_assets_texture_unpublish(scene.renderer, original, nullptr));
            CHECK(store.texture_for_packet(full.caller_key).id() == 0);
            CHECK(present(store.texture(original)).image.id() == original_image.id());
            const auto none = image(1);
            ok(khaoz_assets_texture_create(scene.renderer, &none, &replacement, nullptr));
            CHECK(replacement != original);
            const auto replacement_image = present(store.texture(replacement)).image;
            uint32_t completed{};
            ok(khaoz_gpu_device_wait(device.id, UINT64_MAX, &completed, nullptr));
            REQUIRE(completed == 1);
            ok(khaoz_assets_release(scene.renderer, original, nullptr));
            CHECK(store.texture_for_packet(full.caller_key).id() == replacement_image.id());
            const auto mesh_kind_token = khaoz::render::next_asset_token(KHAOZ_ASSETS_MESH);
            CHECK(khaoz_assets_texture_unpublish(scene.renderer, mesh_kind_token, &refusal) == KHAOZ_ERROR_WRONG_KIND);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_KIND);
            CHECK(refusal.actual == mesh_kind_token);
            CHECK(khaoz_assets_release(scene.renderer, original, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
            CHECK(refusal.actual == original);
            CHECK(refusal.renderer == scene.renderer);
            CHECK(refusal.device == device.id);
        }
        device.verify_and_close();
    }

    TEST_CASE("TextureRefusalsIdentifyTheFieldAndLeaveNoToken") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto desc = image();
            khaoz_render_resource_token token = 1;
            khaoz_render_refusal refusal{};
            const auto create = [&] { return khaoz_assets_texture_create(scene.renderer, &desc, &token, &refusal); };
            SUBCASE("size") {
                desc.size = sizeof(uint32_t);
                CHECK(create() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE);
                CHECK(refusal.actual == desc.size);
            }
            SUBCASE("version") {
                ++desc.version;
                CHECK(create() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION);
                CHECK(refusal.actual == desc.version);
            }
            SUBCASE("invalid descriptor field") {
                uint32_t field{};
                uint64_t expected{}, actual{};
                SUBCASE("width") {
                    desc.width = 0;
                    field = KHAOZ_ASSETS_WIDTH;
                    expected = 1;
                    actual = desc.width;
                }
                SUBCASE("height") {
                    desc.height = 0;
                    field = KHAOZ_ASSETS_HEIGHT;
                    expected = 1;
                    actual = desc.height;
                }
                SUBCASE("format") {
                    desc.format = KHAOZ_GPU_FORMAT_R32_FLOAT;
                    field = KHAOZ_ASSETS_FORMAT;
                    expected = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
                    actual = desc.format;
                }
                SUBCASE("zero levels") {
                    desc.level_count = 0;
                    field = KHAOZ_ASSETS_LEVEL_COUNT;
                    expected = 1;
                    actual = desc.level_count;
                }
                SUBCASE("levels beyond the chain") {
                    ++desc.level_count;
                    field = KHAOZ_ASSETS_LEVEL_COUNT;
                    expected = desc.level_count - 1;
                    actual = desc.level_count;
                }
                SUBCASE("zero caller key") {
                    desc.caller_key = 0;
                    field = KHAOZ_ASSETS_CALLER_KEY;
                    expected = 1;
                    actual = desc.caller_key;
                }
                SUBCASE("pixels") {
                    desc.pixels = nullptr;
                    field = KHAOZ_ASSETS_PIXELS;
                    expected = 1;
                    actual = 0;
                }
                SUBCASE("bytes") {
                    --desc.pixel_bytes;
                    field = KHAOZ_ASSETS_PIXEL_BYTES;
                    expected = sizeof(rgba);
                    actual = desc.pixel_bytes;
                }
                REQUIRE(field != 0);
                CHECK(create() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_index == field);
                CHECK(refusal.expected == expected);
                CHECK(refusal.actual == actual);
            }
            CHECK(token == 0);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_TEXTURE);
        }
        device.verify_and_close();
    }

    TEST_CASE("PacketKeysAreIndependentOfTokensAndUnpublishBeforeRetirement") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflected = rigid_reflection();
            register_rigid(scene.renderer, false, reflected);
            auto& state = resolve(scene.renderer);
            const auto white = material_request();
            khaoz_render_resource_token material{}, first{}, replacement{};
            ok(khaoz_assets_material_create(scene.renderer, &white, &material, nullptr));
            auto desc = mesh_request(material);
            ok(khaoz_assets_mesh_create(scene.renderer, &desc, &first, nullptr));
            CHECK(first != desc.caller_key);

            khaoz_render_refusal refusal{};
            CHECK_FALSE(state.assets.mesh_for_packet(first));
            const auto first_draw = present(state.assets.mesh_for_packet(first_mesh_key));
            CHECK(first_draw.index_count == desc.index_count);

            CHECK(khaoz_assets_mesh_create(scene.renderer, &desc, &replacement, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == first_mesh_key);
            CHECK(replacement == 0);

            ok(khaoz_assets_mesh_unpublish(scene.renderer, first, nullptr));
            CHECK(state.assets.mesh(first));
            CHECK_FALSE(state.assets.mesh_for_packet(first_mesh_key));
            desc.caller_key += uint64_t{1} << 32u;
            ok(khaoz_assets_mesh_create(scene.renderer, &desc, &replacement, nullptr));
            REQUIRE(state.gpu.drain());
            ok(khaoz_assets_release(scene.renderer, first, nullptr));

            const auto replacement_draw = present(state.assets.mesh_for_packet(desc.caller_key));
            const auto replacement_asset = present(state.assets.mesh(replacement));
            CHECK(replacement_draw.vertices.id() == replacement_asset.vertices.id());
            ok(khaoz_assets_release(scene.renderer, replacement, nullptr));
            CHECK_FALSE(state.assets.mesh_for_packet(desc.caller_key));
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("AMeshTakesOneWaterDomainAndKeepsItUntilItsRelease") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflected = rigid_reflection();
            register_rigid(scene.renderer, false, reflected);
            auto& state = resolve(scene.renderer);
            const auto white = material_request();
            khaoz_render_resource_token material{}, mesh{};
            ok(khaoz_assets_material_create(scene.renderer, &white, &material, nullptr));
            const auto desc = mesh_request(material);
            ok(khaoz_assets_mesh_create(scene.renderer, &desc, &mesh, nullptr));
            const auto domain = [&] { return present(state.assets.mesh(mesh)).water_domain; };
            CHECK(domain() == gfx::resource_binding{});

            const std::array<float, 28> triangles{1, 2, 0,  0, 0.5F, 1, 0,  0, 3, 1, 0,  0,  1, 4,
                                                  0, 0, -1, 2, 0,    0, -3, 1, 0, 0, -1, -4, 0, 0};
            constexpr uint32_t bytes = sizeof(triangles);
            khaoz_render_refusal refusal{};
            using bounds = std::array<uint64_t, 2>;
            const auto refuses = [&](const void* data, uint32_t size, khaoz_assets_field field) {
                refusal = {};
                CHECK(khaoz_assets_mesh_attach_water_domain(scene.renderer, mesh, data, size, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_MESH);
                CHECK(refusal.block_index == field);
                CHECK(domain() == gfx::resource_binding{});
                return bounds{refusal.expected, refusal.actual};
            };
            constexpr uint32_t largest = KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES;
            CHECK(refuses(nullptr, bytes, KHAOZ_ASSETS_VERTICES) == bounds{1, 0});
            CHECK(refuses(triangles.data(), 16, KHAOZ_ASSETS_VERTEX_BYTES) == bounds{64, 16});
            CHECK(refuses(triangles.data(), bytes - 16, KHAOZ_ASSETS_VERTEX_BYTES) == bounds{64, 96});
            CHECK(refuses(triangles.data(), largest + 48, KHAOZ_ASSETS_VERTEX_BYTES) == bounds{largest, largest + 48});
            const auto lane = [&](std::size_t index, float value, khaoz_assets_field field) {
                auto edited = triangles;
                edited.at(index) = value;
                return refuses(edited.data(), bytes, field) ==
                       bounds{std::bit_cast<uint32_t>(triangles.at(index)), std::bit_cast<uint32_t>(value)};
            };
            CHECK(lane(0, 2, KHAOZ_ASSETS_FORMAT));
            CHECK(lane(1, 1, KHAOZ_ASSETS_VERTEX_COUNT));
            CHECK(lane(1, 3, KHAOZ_ASSETS_VERTEX_COUNT));
            CHECK(lane(2, 1, KHAOZ_ASSETS_FORMAT));
            CHECK(lane(3, 1, KHAOZ_ASSETS_FORMAT));
            CHECK(khaoz_assets_mesh_attach_water_domain(scene.renderer, material, triangles.data(), bytes, &refusal) ==
                  KHAOZ_ERROR_WRONG_KIND);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_KIND);

            ok(khaoz_assets_mesh_attach_water_domain(scene.renderer, mesh, triangles.data(), bytes, nullptr));
            const auto attached = domain();
            CHECK(attached.offset == 0);
            CHECK(attached.range_bytes == bytes);
            CHECK(present(state.assets.mesh_for_packet(desc.caller_key)).water_domain == attached);
            expect_buffer(state.gpu, gfx::buffer_handle{attached.resource}, std::as_bytes(std::span{triangles}));
            CHECK(khaoz_assets_mesh_attach_water_domain(scene.renderer, mesh, triangles.data(), bytes, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == desc.caller_key);
            CHECK(domain() == attached);

            ok(khaoz_assets_mesh_unpublish(scene.renderer, mesh, nullptr));
            CHECK(domain() == attached);
            REQUIRE(state.gpu.drain());
            ok(khaoz_assets_release(scene.renderer, mesh, nullptr));
            CHECK(khaoz_assets_mesh_attach_water_domain(scene.renderer, mesh, triangles.data(), bytes, &refusal) ==
                  KHAOZ_ERROR_STALE_HANDLE);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
            ok(khaoz_assets_release(scene.renderer, material, nullptr));
        }
        device.verify_and_close();
    }

    TEST_CASE("MeshDescriptorsRejectEachInvalidStreamField") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto check = [&](const khaoz_assets_mesh_desc& desc, khaoz_assets_reason reason, uint32_t field = 0) {
                khaoz_render_resource_token token = 1;
                khaoz_render_refusal refusal{};
                CHECK(khaoz_assets_mesh_create(scene.renderer, &desc, &token, &refusal) ==
                      KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == reason);
                CHECK(refusal.block_index == field);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_MESH);
                CHECK(token == 0);
            };
            auto desc = mesh_request(0);
            auto wrong_size = desc;
            wrong_size.size = sizeof(uint32_t);
            check(wrong_size, KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE);
            auto wrong_version = desc;
            ++wrong_version.version;
            check(wrong_version, KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION);
            uint32_t field{};
            SUBCASE("vertex count") {
                desc.vertex_count = 0;
                field = KHAOZ_ASSETS_VERTEX_COUNT;
            }
            SUBCASE("vertex stride") {
                --desc.vertex_stride;
                field = KHAOZ_ASSETS_VERTEX_STRIDE;
            }
            SUBCASE("vertex pointer") {
                desc.vertices = nullptr;
                field = KHAOZ_ASSETS_VERTICES;
            }
            SUBCASE("vertex bytes") {
                --desc.vertex_bytes;
                field = KHAOZ_ASSETS_VERTEX_BYTES;
            }
            SUBCASE("outline stride") {
                --desc.outline_stride;
                field = KHAOZ_ASSETS_OUTLINE_STRIDE;
            }
            SUBCASE("outline pointer") {
                desc.outline_normals = nullptr;
                field = KHAOZ_ASSETS_OUTLINE_NORMALS;
            }
            SUBCASE("outline bytes") {
                --desc.outline_bytes;
                field = KHAOZ_ASSETS_OUTLINE_BYTES;
            }
            SUBCASE("index format") {
                desc.index_format = UINT32_MAX;
                field = KHAOZ_ASSETS_INDEX_FORMAT;
            }
            SUBCASE("index count") {
                desc.index_count = 0;
                field = KHAOZ_ASSETS_INDEX_COUNT;
            }
            SUBCASE("index pointer") {
                desc.indices = nullptr;
                field = KHAOZ_ASSETS_INDICES;
            }
            SUBCASE("index bytes") {
                --desc.index_bytes;
                field = KHAOZ_ASSETS_INDEX_BYTES;
            }
            SUBCASE("caller key") {
                desc.caller_key = 0;
                field = KHAOZ_ASSETS_CALLER_KEY;
            }
            SUBCASE("reserved") {
                desc.reserved = 1;
                field = KHAOZ_ASSETS_RESERVED;
            }
            REQUIRE(field != 0);
            check(desc, KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, field);
        }
        device.verify_and_close();
    }

    TEST_CASE("MaterialDescriptorsRefuseAnInvalidCutoffOrHeader") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            auto desc = material_request();
            uint32_t reason{};
            uint32_t field{};
            SUBCASE("size") {
                desc.size = sizeof(uint32_t);
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE;
            }
            SUBCASE("version") {
                ++desc.version;
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION;
            }
            SUBCASE("nonfinite emissive") {
                desc.emissive_factor[2] = std::numeric_limits<float>::infinity();
                field = KHAOZ_ASSETS_EMISSIVE_FACTOR;
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD;
            }
            SUBCASE("nonfinite cutoff") {
                field = KHAOZ_ASSETS_ALPHA_CUTOFF;
                desc.alpha_cutoff = std::numeric_limits<float>::infinity();
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD;
            }
            SUBCASE("cutoff") {
                field = KHAOZ_ASSETS_ALPHA_CUTOFF;
                desc.alpha_cutoff = -1;
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD;
            }
            REQUIRE(reason != 0);
            khaoz_render_resource_token token = 1;
            khaoz_render_refusal refusal{};
            CHECK(khaoz_assets_material_create(scene.renderer, &desc, &token, &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == reason);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_MATERIAL);
            CHECK(token == 0);
            if (reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD)
                CHECK(refusal.block_index == field);
        }
        device.verify_and_close();
    }

    TEST_CASE("MaterialRequiresTheRigidProgram") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto desc = material_request();
            khaoz_render_resource_token token = 1;
            khaoz_render_refusal refusal{};
            CHECK(khaoz_assets_material_create(scene.renderer, &desc, &token, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_PROGRAM_REQUIRED);
            CHECK(refusal.block_kind == KHAOZ_ASSETS_MATERIAL);
            CHECK(token == 0);
        }
        device.verify_and_close();
    }
}
#if defined(__APPLE__)
template <class Test> void on_metal(Test test) {
    metal_test_device device;
    {
        const assets_fixture scene(device.id, KHAOZ_GPU_BACKEND_METAL);
        test(scene);
    }
    device.close();
}

TEST_SUITE("RenderAssetsMetal") {
    TEST_CASE("MetalCreatesRigidBindingsAndUploadsTheSameTexels") {
        on_metal([](const assets_fixture& scene) {
            check_textures(scene);
            check_placeholders(resolve(scene.renderer));
            check_materials(scene, true);
        });
    }

    TEST_CASE("CompleteRigidReflectionWithTheWrongKindRefusesTheMaterial") {
        on_metal([](const assets_fixture& scene) { check_incompatible_layout(scene, true); });
    }

    TEST_CASE("SubmittedMeshReaderSurvivesUnpublishingUntilCompletion") {
        on_metal([](const assets_fixture& scene) { check_submitted_mesh_reader(scene, true); });
    }
}
#endif
} // namespace
