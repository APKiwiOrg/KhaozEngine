#include "khaoz/khaoz_assets.h"
#include "render/asset_checks.hpp"
#include "render_ground_fixture.hpp"
#include "render_staged_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace {
using khaoz::gpu::test::ok;
using namespace khaoz::render::test;

constexpr uint64_t ground_key = 11;
constexpr uint64_t staged_key = (uint64_t{4} << 32u) | 9u;

// Every texel of an array in the order of its stream.
std::vector<std::byte> stream_of(const array_source& source) {
    std::vector<std::byte> bytes;
    for (const auto& image : source.pixels)
        bytes.insert(bytes.end(), image.begin(), image.end());
    // Texels of their own, so that one in the wrong row or level shows.
    for (std::size_t index = 0; index < bytes.size(); ++index)
        bytes[index] = static_cast<std::byte>(index * 7);
    return bytes;
}

token begin_array(const staged_scene& stage, khaoz_assets_texture_array_desc desc) {
    desc.images = nullptr;
    auto staged = staged_request(KHAOZ_ASSETS_TEXTURE_ARRAY);
    staged.texture_array = &desc;
    return stage.begin(staged);
}

khaoz_assets_ground_material_desc without_params(khaoz_assets_ground_material_desc desc) {
    desc.caller_key = desc.albedo = desc.surface = 0;
    desc.params = nullptr;
    return desc;
}

token begin_ground(const staged_scene& stage, const khaoz_assets_ground_material_desc& plain) {
    const auto desc = without_params(plain);
    auto staged = staged_request(KHAOZ_ASSETS_GROUND_MATERIAL);
    staged.ground_material = &desc;
    return stage.begin(staged);
}

khaoz_assets_mesh_desc ground_mesh(token material) {
    auto desc = mesh_request(material);
    desc.program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE;
    return desc;
}

std::vector<std::byte> read_ground(const staged_scene& stage, token asset, std::size_t size) {
    std::vector<std::byte> bytes(size);
    ok(khaoz_assets_ground_read(stage.scene.renderer, asset, bytes.data(), static_cast<uint32_t>(size), nullptr));
    return bytes;
}

void check_staged_ground(const staged_scene& stage) {
    const auto renderer = stage.scene.renderer;
    auto& assets = stage.state().assets;
    const array_source source{{.layers = 3, .supplied = 3}};
    const auto texels = stream_of(source);
    REQUIRE(texels.size() == std::size_t{3} * 44);
    const auto params = std::as_bytes(std::span{ground_params}).first<KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES>();
    // 20 bytes end inside a row, a level and a layer.
    for (const std::size_t piece : {std::size_t{20}, texels.size()}) {
        const auto array = begin_array(stage, source.request(3));
        stage.write_all(array, KHAOZ_ASSETS_STREAM_TEXELS, texels, piece);
        CHECK(read_ground(stage, array, texels.size()) == texels);

        const auto request = ground_request(ground_key, array);
        const auto material = begin_ground(stage, request);
        stage.write_all(material, KHAOZ_ASSETS_STREAM_PARAMS, params, 1000);
        ok(stage.publish(material, publication(ground_key, array)));
        CHECK(std::ranges::equal(read_ground(stage, material, params.size()), params));

        const auto shape = ground_mesh(material);
        const auto mesh = stage.begin_mesh(shape);
        stage.write_mesh(mesh, shape, 20);
        ok(stage.publish(mesh, publication(staged_key, material)));
        const auto drawn = present(assets.mesh_for_packet(staged_key));
        CHECK(drawn.token == mesh);
        CHECK(drawn.ground.program == KHAOZ_ASSETS_PROGRAM_GROUND_TILE);
        CHECK(drawn.ground.material_key == ground_key);
        CHECK(drawn.ground.set.id() != 0);
        CHECK_FALSE(drawn.opaque_foliage);
        // A plain load over the same material draws with the same set.
        token plain{};
        ok(khaoz_assets_mesh_create(renderer, &shape, &plain, nullptr));
        CHECK(present(assets.mesh(plain)).ground.set.id() == drawn.ground.set.id());

        khaoz_render_refusal refusal{};
        CHECK(khaoz_assets_release(renderer, array, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
        ok(khaoz_assets_ground_material_unpublish(renderer, material, nullptr));
        CHECK(present(assets.mesh_for_packet(staged_key)).ground.set.id() == 0);
        stage.release({mesh, plain, material, array});
        expect_stale_release(stage.scene, KHAOZ_ASSETS_GROUND_MATERIAL, material);
        expect_stale_release(stage.scene, KHAOZ_ASSETS_TEXTURE_ARRAY, array);
    }
}

template <class Test> void with_ground(Test test) {
    with_staged_scene([&](const staged_scene& stage) {
        register_ground_programs(stage.scene.renderer);
        test(stage);
    });
}

TEST_SUITE("RenderStagedGround") {
    TEST_CASE("GroundInPiecesDrawsAsItsPlainLoad") { with_ground(check_staged_ground); }

    TEST_CASE("NothingTakesAnArrayBeforeItsLastTexel") {
        with_ground([](const staged_scene& stage) {
            const auto renderer = stage.scene.renderer;
            const array_source source{{.layers = 2, .supplied = 3}};
            const auto texels = stream_of(source);
            const auto array = begin_array(stage, source.request(3));
            // The array lacks the last level of its last layer.
            ok(stage.write(array, KHAOZ_ASSETS_STREAM_TEXELS, 0, std::span{texels}.first(texels.size() - 4)));
            const auto request = ground_request(ground_key, array);
            const auto material = begin_ground(stage, request);
            const auto params = std::as_bytes(std::span{ground_params}).first<KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES>();
            stage.write_all(material, KHAOZ_ASSETS_STREAM_PARAMS, params, params.size());

            khaoz_render_refusal refusal{};
            const auto incomplete = [&](khaoz_status status) {
                CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refused(refusal, KHAOZ_ASSETS_REASON_INCOMPLETE, KHAOZ_ASSETS_STREAM_TEXELS) ==
                      values{texels.size(), texels.size() - 4});
            };
            std::vector<std::byte> bytes(texels.size());
            const auto size = static_cast<uint32_t>(bytes.size());
            token made{};
            incomplete(khaoz_assets_ground_material_create(renderer, &request, &made, &refusal));
            incomplete(khaoz_assets_ground_read(renderer, array, bytes.data(), size, &refusal));
            incomplete(khaoz_assets_texture_array_read_level(renderer, array, 0, 0, bytes.data(), 32, &refusal));
            incomplete(stage.publish(material, publication(ground_key, array), &refusal));

            // The refused publication left the params with their asset, and the key free.
            ok(stage.write(array, KHAOZ_ASSETS_STREAM_TEXELS, texels.size() - 4, std::span{texels}.last(4)));
            const auto holder = create_array(renderer, {.layers = 1});
            const auto taken = ground_request(ground_key, holder);
            ok(khaoz_assets_ground_material_create(renderer, &taken, &made, nullptr));
            CHECK(stage.publish(material, publication(ground_key, array), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            stage.release({made});
            ok(stage.publish(material, publication(ground_key, array)));
            CHECK(std::ranges::equal(read_ground(stage, material, params.size()), params));
            stage.release({material, holder, array});
        });
    }

    TEST_CASE("ARefusedGroundPublicationNamesItsField") {
        with_ground([](const staged_scene& stage) {
            const auto renderer = stage.scene.renderer;
            const array_source source{{.layers = 2, .supplied = 3}};
            khaoz_render_refusal refusal{};
            token begun = 1;
            const auto begin_refuses = [&](const khaoz_assets_staged_desc& desc, khaoz_assets_field field) {
                CHECK(khaoz_assets_staged_begin(renderer, &desc, &begun, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(begun == 0);
                return field_refused(refusal, field);
            };
            const auto array_refuses = [&](auto edit, khaoz_assets_field field) {
                auto desc = source.request(3);
                desc.images = nullptr;
                edit(desc);
                auto staged = staged_request(KHAOZ_ASSETS_TEXTURE_ARRAY);
                staged.texture_array = &desc;
                return begin_refuses(staged, field);
            };
            CHECK(array_refuses([&](auto& desc) { desc.images = source.images.data(); }, KHAOZ_ASSETS_PIXELS) ==
                  values{0, 1});
            CHECK(array_refuses([](auto& desc) { desc.image_count = 5; }, KHAOZ_ASSETS_IMAGE_COUNT) == values{6, 5});
            // The levels that the GPU makes have no transfer to come with.
            CHECK(array_refuses([](auto& desc) { desc.supplied_levels = 1, desc.image_count = 2; },
                                KHAOZ_ASSETS_SUPPLIED_LEVELS) == values{3, 1});
            // The bytes of these pass 64 bits in the layers, in the one level and in the sum of two.
            struct array_size {
                uint32_t width;
                uint32_t height;
                uint32_t levels;
                uint32_t layers;
            };
            const auto huge = [](array_size size) {
                return [=](auto& desc) {
                    desc.width = size.width;
                    desc.height = size.height;
                    desc.level_count = desc.supplied_levels = size.levels;
                    desc.layer_count = size.layers;
                    desc.image_count = size.layers * size.levels;
                };
            };
            constexpr uint32_t side = 1U << 31U;
            CHECK(array_refuses(huge({.width = side / 2, .height = side / 2, .levels = 1, .layers = 4}),
                                KHAOZ_ASSETS_LAYER_COUNT) == values{3, 4});
            CHECK(array_refuses(huge({.width = side, .height = side, .levels = 1, .layers = 1}),
                                KHAOZ_ASSETS_LAYER_COUNT) == values{0, 1});
            CHECK(array_refuses(huge({.width = side, .height = side - 1, .levels = 2, .layers = 1}),
                                KHAOZ_ASSETS_LAYER_COUNT) == values{0, 1});

            const auto albedo = create_array(renderer, {.layers = 2});
            const auto plain = ground_request(ground_key, albedo);
            const auto ground_refuses = [&](auto edit, khaoz_assets_field field) {
                auto desc = without_params(plain);
                edit(desc);
                auto staged = staged_request(KHAOZ_ASSETS_GROUND_MATERIAL);
                staged.ground_material = &desc;
                return begin_refuses(staged, field);
            };
            CHECK(ground_refuses([](auto& desc) { desc.caller_key = 5; }, KHAOZ_ASSETS_CALLER_KEY) == values{0, 5});
            CHECK(ground_refuses([&](auto& desc) { desc.albedo = albedo; }, KHAOZ_ASSETS_REFERENCE) ==
                  values{0, albedo});
            CHECK(ground_refuses([](auto& desc) { desc.params = ground_params.data(); }, KHAOZ_ASSETS_PARAMS) ==
                  values{0, 1});
            CHECK(ground_refuses([](auto& desc) { desc.params_bytes = KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES; },
                                 KHAOZ_ASSETS_PARAMS_BYTES) ==
                  values{KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES, KHAOZ_ASSETS_GROUND_RELIEF_PARAMS_BYTES});
            CHECK(ground_refuses([](auto& desc) { desc.sampler_filter = 3; }, KHAOZ_ASSETS_SAMPLER_FILTER) ==
                  values{2, 3});

            const auto material = begin_ground(stage, plain);
            const auto params = std::as_bytes(std::span{ground_params}).first<KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES>();
            stage.write_all(material, KHAOZ_ASSETS_STREAM_PARAMS, params, params.size());
            const auto shape = ground_mesh(0);
            const auto mesh = stage.begin_mesh(shape);
            stage.write_mesh(mesh, shape, 64);
            const auto surface = stage.create_material();
            const auto refuses = [&](token asset, const khaoz_assets_publish_desc& desc, khaoz_status status) {
                CHECK(stage.publish(asset, desc, &refusal) == status);
            };
            refuses(material, publication(0, albedo), KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_CALLER_KEY) == values{1, 0});
            refuses(material, publication(ground_key, surface), KHAOZ_ERROR_WRONG_KIND);
            auto surfaced = publication(ground_key, albedo);
            surfaced.references[1] = albedo;
            refuses(material, surfaced, KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_SURFACE) == values{0, albedo});
            auto crowded = publication(ground_key, albedo);
            crowded.references[2] = albedo;
            refuses(material, crowded, KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_REFERENCE) == values{0, albedo});
            refuses(mesh, publication(staged_key, surface), KHAOZ_ERROR_WRONG_KIND);
            CHECK(refusal.expected == KHAOZ_ASSETS_GROUND_MATERIAL);
            // Nothing names a material that still waits for its own publication.
            refuses(mesh, publication(staged_key, material), KHAOZ_ERROR_STALE_HANDLE);

            // A mesh whose material is gone casts and draws nothing else, as after a plain load.
            ok(stage.publish(mesh, publication(staged_key, 0)));
            CHECK(present(stage.state().assets.mesh(mesh)).ground.is_ground());
            CHECK(present(stage.state().assets.mesh(mesh)).ground.set.id() == 0);
            stage.release({mesh, material, surface, albedo});
        });
    }

    TEST_CASE("CancelledGroundGoesAtEveryPoint") {
        with_ground([](const staged_scene& stage) {
            const array_source source{{.layers = 2, .supplied = 3}};
            const auto texels = stream_of(source);
            const auto request = ground_request(ground_key, 0);
            const auto params = std::as_bytes(std::span{ground_params}).first<KHAOZ_ASSETS_GROUND_TILE_PARAMS_BYTES>();
            const auto untouched = begin_array(stage, source.request(3));
            const auto half = begin_array(stage, source.request(3));
            ok(stage.write(half, KHAOZ_ASSETS_STREAM_TEXELS, 0, std::span{texels}.first(40)));
            const auto finished = begin_array(stage, source.request(3));
            ok(stage.write(finished, KHAOZ_ASSETS_STREAM_TEXELS, 0, texels));
            const auto waiting = begin_ground(stage, request);
            const auto written = begin_ground(stage, request);
            ok(stage.write(written, KHAOZ_ASSETS_STREAM_PARAMS, 0, params));
            stage.release({untouched, half, finished, waiting, written});
            for (const auto array : {untouched, half, finished})
                expect_stale_release(stage.scene, KHAOZ_ASSETS_TEXTURE_ARRAY, array);
            for (const auto material : {waiting, written})
                expect_stale_release(stage.scene, KHAOZ_ASSETS_GROUND_MATERIAL, material);

            // The renderer goes with these open.
            ok(stage.write(begin_array(stage, source.request(3)), KHAOZ_ASSETS_STREAM_TEXELS, 0,
                           std::span{texels}.first(40)));
            ok(stage.write(begin_ground(stage, request), KHAOZ_ASSETS_STREAM_PARAMS, 0, params));
        });
    }
}

#if defined(__APPLE__)
TEST_SUITE("RenderAssetsMetal") {
    TEST_CASE("MetalStagesTheSameGround") {
        metal_test_device device;
        {
            const staged_scene stage(device.id, true);
            register_ground_programs(stage.scene.renderer, true);
            check_staged_ground(stage);
        }
        device.close();
    }
}
#endif
} // namespace
