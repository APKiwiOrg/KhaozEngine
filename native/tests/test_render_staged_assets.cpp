#include "khaoz/khaoz_assets.h"
#include "render/renderer_state.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <vector>

namespace {
using khaoz::gpu::test::ok;
using namespace khaoz::render::test;

using token = khaoz_render_resource_token;
using byte_view = std::span<const std::byte>;
using values = std::array<uint64_t, 2>;

constexpr uint64_t staged_key = (uint64_t{4} << 32u) | 9u;
constexpr std::size_t vertex_lanes = 16;

// Three vertices off the origin. The tangent is the last lane, so only the end of the stream decides about it.
auto model_vertices(float tangent) {
    std::array<float, vertex_lanes * 3> lanes{};
    constexpr std::array<std::array<float, 3>, 3> corners{{{1, 2, -3}, {-4, 5.5F, 6}, {7, -8, 0.25F}}};
    for (std::size_t vertex = 0; vertex < corners.size(); ++vertex)
        std::ranges::copy(corners.at(vertex), lanes.begin() + static_cast<std::ptrdiff_t>(vertex * vertex_lanes));
    lanes.back() = tangent;
    return lanes;
}

constexpr std::array<float, 16> water_triangle{1, 1, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 4, 0, 0};
constexpr std::array<float, 4> glow{0.5F, 0.25F, 2, 0};

constexpr auto texels = [] {
    std::array<uint32_t, 8> result{};
    for (uint32_t index = 0; index < result.size(); ++index)
        result[index] = 0xff000000u | (index * 0x001f0d07u);
    return result;
}();

khaoz_assets_texture_desc texture_request(uint32_t policy = KHAOZ_ASSETS_MIPS_FULL) {
    return {sizeof(khaoz_assets_texture_desc),
            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            4,
            2,
            KHAOZ_GPU_FORMAT_RGBA8_UNORM,
            policy,
            texels.data(),
            sizeof(texels)};
}

template <class Lanes> khaoz_assets_mesh_desc mesh_of(const Lanes& lanes, token material) {
    auto desc = mesh_request(material);
    desc.vertices = lanes.data();
    desc.vertex_bytes = sizeof(lanes);
    return desc;
}

khaoz_assets_staged_desc request(uint32_t kind) {
    khaoz_assets_staged_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_ASSETS_DESCRIPTOR_VERSION;
    desc.kind = kind;
    return desc;
}

khaoz_assets_publish_desc publication(uint64_t key, token first) {
    return {sizeof(khaoz_assets_publish_desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, key, {first}};
}

class staged_scene {
  public:
    staged_scene(khaoz_gpu_handle device, bool metal)
        : scene(device, metal ? KHAOZ_GPU_BACKEND_METAL : KHAOZ_GPU_BACKEND_VULKAN) {
        register_rigid(scene.renderer, metal, rigid_reflection());
    }

    [[nodiscard]] khaoz::render::renderer_state& state() const { return resolve(scene.renderer); }

    [[nodiscard]] token begin(const khaoz_assets_staged_desc& desc) const {
        token result{};
        ok(khaoz_assets_staged_begin(scene.renderer, &desc, &result, nullptr));
        return result;
    }

    [[nodiscard]] token begin_texture(khaoz_assets_texture_desc desc) const {
        desc.pixels = nullptr;
        auto staged = request(KHAOZ_ASSETS_TEXTURE);
        staged.texture = &desc;
        return begin(staged);
    }

    [[nodiscard]] token begin_material(const khaoz_assets_material_desc& desc) const {
        auto staged = request(KHAOZ_ASSETS_MATERIAL);
        staged.material = &desc;
        return begin(staged);
    }

    [[nodiscard]] token begin_mesh(const khaoz_assets_mesh_desc& plain, uint32_t water_bytes = 0) const {
        const auto desc = without_streams(plain);
        auto staged = request(KHAOZ_ASSETS_MESH);
        staged.mesh = &desc;
        staged.water_domain_bytes = water_bytes;
        return begin(staged);
    }

    [[nodiscard]] khaoz_status write(token asset, khaoz_assets_stream stream, uint64_t offset, byte_view bytes,
                                     khaoz_render_refusal* refusal = nullptr) const {
        const khaoz_assets_write_desc range{sizeof(range),
                                            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                            static_cast<uint32_t>(stream),
                                            static_cast<uint32_t>(bytes.size()),
                                            offset,
                                            bytes.data()};
        return khaoz_assets_staged_write(scene.renderer, asset, &range, refusal);
    }

    void write_all(token asset, khaoz_assets_stream stream, byte_view bytes, std::size_t piece) const {
        for (std::size_t offset = 0; offset < bytes.size(); offset += piece)
            ok(write(asset, stream, offset, bytes.subspan(offset, std::min(piece, bytes.size() - offset))));
    }

    void write_mesh(token mesh, const khaoz_assets_mesh_desc& desc, std::size_t piece) const {
        const auto bytes = [](const void* data, uint32_t size) {
            return byte_view{static_cast<const std::byte*>(data), size};
        };
        write_all(mesh, KHAOZ_ASSETS_STREAM_INDICES, bytes(desc.indices, desc.index_bytes), piece);
        write_all(mesh, KHAOZ_ASSETS_STREAM_VERTICES, bytes(desc.vertices, desc.vertex_bytes), piece);
        write_all(mesh, KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, bytes(desc.outline_normals, desc.outline_bytes), piece);
    }

    [[nodiscard]] khaoz_status publish(token asset, const khaoz_assets_publish_desc& desc,
                                       khaoz_render_refusal* refusal = nullptr) const {
        return khaoz_assets_staged_publish(scene.renderer, asset, &desc, refusal);
    }

    [[nodiscard]] khaoz_status submit(token transfer, std::span<const token> textures,
                                      khaoz_render_refusal* refusal = nullptr) const {
        return khaoz_assets_staged_submit(scene.renderer, transfer, textures.data(),
                                          static_cast<uint32_t>(textures.size()), refusal);
    }

    [[nodiscard]] bool ready(token transfer) const {
        uint32_t result = 2;
        ok(khaoz_assets_staged_ready(scene.renderer, transfer, &result, nullptr));
        return result == 1;
    }

    [[nodiscard]] token create_material(const khaoz_assets_material_desc& desc = material_request()) const {
        token result{};
        ok(khaoz_assets_material_create(scene.renderer, &desc, &result, nullptr));
        return result;
    }

    [[nodiscard]] std::vector<std::byte> read(token asset, uint32_t stream, std::size_t size) const {
        std::vector<std::byte> bytes(size);
        ok(khaoz_assets_stream_read(scene.renderer, asset, stream, bytes.data(), static_cast<uint32_t>(size), nullptr));
        return bytes;
    }

    void release(std::initializer_list<token> assets) const {
        REQUIRE(state().gpu.drain());
        for (const auto asset : assets)
            ok(khaoz_assets_release(scene.renderer, asset, nullptr));
    }

    const assets_fixture scene;
};

template <class Test> void on_vulkan(Test test) {
    khaoz::gpu::test::headless device;
    {
        const staged_scene scene(device.id, false);
        test(scene);
    }
    device.verify_and_close();
}

values refused(const khaoz_render_refusal& refusal, khaoz_assets_reason reason, uint32_t field) {
    CHECK(refusal.reason == reason);
    CHECK(refusal.block_index == field);
    return {refusal.expected, refusal.actual};
}

values field_refused(const khaoz_render_refusal& refusal, khaoz_assets_field field) {
    return refused(refusal, KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, static_cast<uint32_t>(field));
}

auto bits(const khaoz::render::mesh_shadow_bounds& bounds) {
    return std::array{std::bit_cast<uint32_t>(bounds.center[0]), std::bit_cast<uint32_t>(bounds.center[1]),
                      std::bit_cast<uint32_t>(bounds.center[2]), std::bit_cast<uint32_t>(bounds.radius)};
}

void check_staged_equals_plain(const staged_scene& stage) {
    auto& assets = stage.state().assets;
    const auto renderer = stage.scene.renderer;
    // 20 bytes end inside a vertex, a normal and a row of texels.
    for (const std::size_t piece : {std::size_t{20}, std::size_t{4096}}) {
        for (const float tangent : {0.0F, 1.0F}) {
            const auto lanes = model_vertices(tangent);
            const auto material = stage.create_material();
            const auto desc = mesh_of(lanes, material);
            token plain{};
            ok(khaoz_assets_mesh_create(renderer, &desc, &plain, nullptr));

            const auto staged = stage.begin_mesh(desc, sizeof(water_triangle));
            stage.write_mesh(staged, desc, piece);
            stage.write_all(staged, KHAOZ_ASSETS_STREAM_WATER_DOMAIN, std::as_bytes(std::span{water_triangle}), piece);
            CHECK_FALSE(assets.mesh(staged));
            CHECK_FALSE(assets.mesh_for_packet(staged_key));
            ok(stage.publish(staged, publication(staged_key, material)));

            const auto expected = present(assets.mesh(plain));
            const auto actual = present(assets.mesh_for_packet(staged_key));
            CHECK(actual.token == staged);
            CHECK(actual.index_count == expected.index_count);
            CHECK(actual.index_format == expected.index_format);
            CHECK(actual.material_set.id() == expected.material_set.id());
            CHECK(bits(actual.shadow_bounds) == bits(expected.shadow_bounds));
            CHECK(actual.shadow_bounds.radius > 0);
            CHECK(actual.opaque_foliage == (tangent == 0.0F));
            CHECK(actual.opaque_foliage == expected.opaque_foliage);
            CHECK(actual.water_domain.range_bytes == sizeof(water_triangle));
            for (const auto& [stream, size] : {std::pair{KHAOZ_ASSETS_STREAM_VERTICES, desc.vertex_bytes},
                                               std::pair{KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, desc.outline_bytes},
                                               std::pair{KHAOZ_ASSETS_STREAM_INDICES, desc.index_bytes}})
                CHECK(stage.read(staged, stream, size) == stage.read(plain, stream, size));
            CHECK(std::ranges::equal(stage.read(staged, KHAOZ_ASSETS_STREAM_VERTICES, sizeof(lanes)),
                                     std::as_bytes(std::span{lanes})));
            CHECK(std::ranges::equal(stage.read(staged, KHAOZ_ASSETS_STREAM_WATER_DOMAIN, sizeof(water_triangle)),
                                     std::as_bytes(std::span{water_triangle})));
            stage.release({staged, plain, material});
            expect_stale_release(stage.scene, KHAOZ_ASSETS_MESH, staged);
        }
    }
}

void check_staged_material(const staged_scene& stage) {
    auto& state = stage.state();
    const auto renderer = stage.scene.renderer;
    const auto image = texture_request();
    token plain{};
    ok(khaoz_assets_texture_create(renderer, &image, &plain, nullptr));
    const auto staged = stage.begin_texture(image);
    const auto single = stage.begin_texture(texture_request(KHAOZ_ASSETS_MIPS_NONE));
    const auto transfer = stage.begin(request(KHAOZ_ASSETS_TRANSFER));
    const auto pixels = std::as_bytes(std::span{texels});
    stage.write_all(staged, KHAOZ_ASSETS_STREAM_TEXELS, pixels, 12);
    stage.write_all(single, KHAOZ_ASSETS_STREAM_TEXELS, pixels, pixels.size());
    CHECK_FALSE(stage.ready(transfer));
    ok(stage.submit(transfer, std::array{staged}));
    REQUIRE(state.gpu.drain());
    CHECK(stage.ready(transfer));

    const auto actual = present(state.assets.texture(staged));
    CHECK(actual.description.mip_levels == 3);
    CHECK(present(state.assets.texture(single)).description.mip_levels == 1);
    // Eight texels, then two, then one.
    constexpr std::size_t chain_bytes = 11 * sizeof(uint32_t);
    const auto chain = stage.read(staged, KHAOZ_ASSETS_STREAM_TEXELS, chain_bytes);
    CHECK(chain == stage.read(plain, KHAOZ_ASSETS_STREAM_TEXELS, chain_bytes));
    CHECK(std::ranges::equal(std::span{chain}.first(pixels.size()), pixels));
    CHECK(std::ranges::equal(stage.read(single, KHAOZ_ASSETS_STREAM_TEXELS, pixels.size()), pixels));

    auto surface = material_request(0, 0.25F);
    std::ranges::copy(std::span{glow}.first<3>(), surface.emissive_factor);
    const auto material = stage.begin_material(surface);
    stage.write_all(material, KHAOZ_ASSETS_STREAM_PARAMS, std::as_bytes(std::span{glow}), 8);
    auto named = publication(0, staged);
    named.references[1] = single;
    named.references[2] = plain;
    ok(stage.publish(material, named));
    const auto lanes = model_vertices(0);
    const auto desc = mesh_of(lanes, material);
    token mesh{};
    ok(khaoz_assets_mesh_create(renderer, &desc, &mesh, nullptr));
    const auto drawn = present(state.assets.mesh(mesh));
    CHECK(drawn.albedo.id() == actual.image.id());
    CHECK(drawn.material.alpha_cutoff == 0.25F);
    CHECK(drawn.material.emissive == glow);
    CHECK_FALSE(drawn.opaque_foliage);
    khaoz_render_refusal refusal{};
    for (const auto texture : {staged, single, plain}) {
        CHECK(khaoz_assets_release(renderer, texture, &refusal) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(refusal.reason == KHAOZ_ASSETS_REASON_IN_USE);
    }
    stage.release({mesh, material, staged, single, plain, transfer});
    expect_stale_release(stage.scene, KHAOZ_ASSETS_TRANSFER, transfer);
}

TEST_SUITE("RenderStagedAssets") {
    TEST_CASE("AStagedMeshEqualsItsPlainLoad") { on_vulkan(check_staged_equals_plain); }

    TEST_CASE("StagedTexturesAndGlowMakeAnOrdinaryMaterial") { on_vulkan(check_staged_material); }

    TEST_CASE("AStreamTakesOnlyItsNextBytesAndARefusalLeavesIt") {
        on_vulkan([](const staged_scene& stage) {
            const auto lanes = model_vertices(1);
            const auto bytes = std::as_bytes(std::span{lanes});
            const auto material = stage.create_material();
            const auto desc = mesh_of(lanes, material);
            const auto mesh = stage.begin_mesh(desc);
            khaoz_render_refusal refusal{};
            const auto refuses = [&](khaoz_assets_stream stream, uint64_t offset, byte_view range,
                                     khaoz_assets_field field) {
                CHECK(stage.write(mesh, stream, offset, range, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.block_kind == KHAOZ_ASSETS_MESH);
                return field_refused(refusal, field);
            };
            constexpr auto stream = KHAOZ_ASSETS_STREAM_VERTICES;
            const auto piece = bytes.first(64);
            CHECK(refuses(stream, 64, piece, KHAOZ_ASSETS_OFFSET) == values{0, 64});
            ok(stage.write(mesh, stream, 0, piece));
            CHECK(refuses(stream, 0, piece, KHAOZ_ASSETS_OFFSET) == values{64, 0});
            CHECK(refuses(stream, 128, piece, KHAOZ_ASSETS_OFFSET) == values{64, 128});
            CHECK(refuses(stream, 64, {bytes.data(), std::size_t{0}}, KHAOZ_ASSETS_BYTE_COUNT) == values{128, 0});
            CHECK(refuses(stream, 64, bytes.first(62), KHAOZ_ASSETS_BYTE_COUNT) == values{128, 62});
            CHECK(refuses(stream, 64, bytes.first(132), KHAOZ_ASSETS_BYTE_COUNT) == values{128, 132});
            CHECK(refuses(stream, 64, {static_cast<const std::byte*>(nullptr), std::size_t{64}}, KHAOZ_ASSETS_BYTES) ==
                  values{1, 0});
            CHECK(refuses(KHAOZ_ASSETS_STREAM_TEXELS, 0, piece, KHAOZ_ASSETS_STREAM) ==
                  values{0, KHAOZ_ASSETS_STREAM_TEXELS});
            CHECK(refuses(KHAOZ_ASSETS_STREAM_WATER_DOMAIN, 0, piece, KHAOZ_ASSETS_STREAM) ==
                  values{0, KHAOZ_ASSETS_STREAM_WATER_DOMAIN});

            ok(stage.write(mesh, stream, 64, bytes.subspan(64)));
            stage.write_all(mesh, KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, normals, normals.size());
            // Six bytes of indices end the stream.
            stage.write_all(mesh, KHAOZ_ASSETS_STREAM_INDICES, std::as_bytes(std::span{indices16}), 4);
            ok(stage.publish(mesh, publication(staged_key, material)));
            CHECK(std::ranges::equal(stage.read(mesh, stream, bytes.size()), bytes));
            CHECK(stage.write(mesh, stream, bytes.size(), piece, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
            stage.release({mesh, material});
        });
    }

    TEST_CASE("AnnouncedContentsAreHeldToTheirBytes") {
        on_vulkan([](const staged_scene& stage) {
            const auto lanes = model_vertices(0);
            const auto mesh = stage.begin_mesh(mesh_of(lanes, 0), sizeof(water_triangle));
            khaoz_render_refusal refusal{};
            auto water = water_triangle;
            const auto header = [&](khaoz_assets_field field) {
                CHECK(stage.write(mesh, KHAOZ_ASSETS_STREAM_WATER_DOMAIN, 0, std::as_bytes(std::span{water}),
                                  &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                return field_refused(refusal, field);
            };
            water[0] = 2;
            CHECK(header(KHAOZ_ASSETS_FORMAT) == values{std::bit_cast<uint32_t>(1.0F), std::bit_cast<uint32_t>(2.0F)});
            water = water_triangle;
            water[1] = 3;
            CHECK(header(KHAOZ_ASSETS_VERTEX_COUNT) ==
                  values{std::bit_cast<uint32_t>(1.0F), std::bit_cast<uint32_t>(3.0F)});
            // The second lane alone still belongs to the header.
            ok(stage.write(mesh, KHAOZ_ASSETS_STREAM_WATER_DOMAIN, 0, std::as_bytes(std::span{water}).first(4)));
            CHECK(stage.write(mesh, KHAOZ_ASSETS_STREAM_WATER_DOMAIN, 4, std::as_bytes(std::span{water}).subspan(4, 4),
                              &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.block_index == KHAOZ_ASSETS_VERTEX_COUNT);

            auto surface = material_request();
            std::ranges::copy(std::span{glow}.first<3>(), surface.emissive_factor);
            const auto material = stage.begin_material(surface);
            auto other = glow;
            other[2] = 3;
            CHECK(stage.write(material, KHAOZ_ASSETS_STREAM_PARAMS, 0, std::as_bytes(std::span{other}), &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_EMISSIVE_FACTOR) ==
                  values{std::bit_cast<uint32_t>(2.0F), std::bit_cast<uint32_t>(3.0F)});
            stage.release({mesh, material});
        });
    }

    TEST_CASE("NothingFinishesBeforeItsLastByteAndItsSmallerLevels") {
        on_vulkan([](const staged_scene& stage) {
            const auto renderer = stage.scene.renderer;
            const auto lanes = model_vertices(0);
            const auto material = stage.create_material();
            const auto desc = mesh_of(lanes, material);
            const auto mesh = stage.begin_mesh(desc);
            stage.write_mesh(mesh, desc, 32);
            const auto short_mesh = stage.begin_mesh(desc);
            ok(stage.write(short_mesh, KHAOZ_ASSETS_STREAM_VERTICES, 0, std::as_bytes(std::span{lanes})));
            ok(stage.write(short_mesh, KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS, 0, std::span{normals}.first<16>()));
            khaoz_render_refusal refusal{};
            CHECK(stage.publish(short_mesh, publication(staged_key, material), &refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refused(refusal, KHAOZ_ASSETS_REASON_INCOMPLETE, KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS) ==
                  values{sizeof(normals), 16});
            CHECK_FALSE(stage.state().assets.mesh_for_packet(staged_key));
            ok(stage.publish(mesh, publication(staged_key, material)));

            const auto texture = stage.begin_texture(texture_request());
            const auto transfer = stage.begin(request(KHAOZ_ASSETS_TRANSFER));
            const auto pixels = std::as_bytes(std::span{texels});
            const auto surface = material_request(texture);
            const auto incomplete = [&](khaoz_status status, uint64_t written) {
                CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refused(refusal, KHAOZ_ASSETS_REASON_INCOMPLETE, KHAOZ_ASSETS_STREAM_TEXELS) ==
                      values{sizeof(texels), written});
            };
            token textured = 1;
            const auto bind = [&] { return khaoz_assets_material_create(renderer, &surface, &textured, &refusal); };
            incomplete(stage.submit(transfer, std::array{texture}, &refusal), 0);
            ok(stage.write(texture, KHAOZ_ASSETS_STREAM_TEXELS, 0, pixels.first(16)));
            incomplete(bind(), 16);
            ok(stage.write(texture, KHAOZ_ASSETS_STREAM_TEXELS, 16, pixels.subspan(16)));
            incomplete(bind(), sizeof(texels));
            incomplete(khaoz_assets_stream_read(renderer, texture, KHAOZ_ASSETS_STREAM_TEXELS, nullptr, 0, &refusal),
                       sizeof(texels));
            CHECK(textured == 0);
            CHECK_FALSE(stage.ready(transfer));
            ok(stage.submit(transfer, std::array{texture}));
            CHECK(stage.submit(transfer, {}, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refused(refusal, KHAOZ_ASSETS_REASON_SUBMITTED, 0) == values{0, transfer});
            ok(bind());
            stage.release({mesh, short_mesh, textured, texture, transfer, material});
        });
    }

    TEST_CASE("ARefusedBeginOrPublicationNamesItsField") {
        on_vulkan([](const staged_scene& stage) {
            const auto renderer = stage.scene.renderer;
            const auto lanes = model_vertices(0);
            const auto material = stage.create_material();
            const auto plain_desc = mesh_of(lanes, material);
            khaoz_render_refusal refusal{};
            token begun = 1;
            const auto begin_refuses = [&](const khaoz_assets_staged_desc& desc, khaoz_assets_field field) {
                CHECK(khaoz_assets_staged_begin(renderer, &desc, &begun, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(begun == 0);
                CHECK(refusal.block_kind == desc.kind);
                return field_refused(refusal, field);
            };
            const auto mesh_refuses = [&](auto edit, khaoz_assets_field field) {
                auto desc = without_streams(plain_desc);
                auto staged = request(KHAOZ_ASSETS_MESH);
                staged.mesh = &desc;
                edit(desc, staged);
                return begin_refuses(staged, field);
            };
            CHECK(mesh_refuses([&](auto& desc, auto&) { desc.vertices = lanes.data(); }, KHAOZ_ASSETS_VERTICES) ==
                  values{0, 1});
            CHECK(mesh_refuses([](auto& desc, auto&) { desc.vertex_bytes -= 4; }, KHAOZ_ASSETS_VERTEX_BYTES) ==
                  values{sizeof(lanes), sizeof(lanes) - 4});
            CHECK(mesh_refuses([](auto& desc, auto&) { desc.caller_key = 5; }, KHAOZ_ASSETS_CALLER_KEY) ==
                  values{0, 5});
            CHECK(mesh_refuses([&](auto& desc, auto&) { desc.material = material; }, KHAOZ_ASSETS_REFERENCE) ==
                  values{0, material});
            CHECK(mesh_refuses([](auto& desc, auto&) { desc.program = KHAOZ_ASSETS_PROGRAM_GROUND_TILE; },
                               KHAOZ_ASSETS_PROGRAM) == values{0, KHAOZ_ASSETS_PROGRAM_GROUND_TILE});
            CHECK(mesh_refuses([](auto&, auto& staged) { staged.water_domain_bytes = 60; },
                               KHAOZ_ASSETS_WATER_DOMAIN_BYTES) == values{64, 60});
            auto wet = request(KHAOZ_ASSETS_TRANSFER);
            wet.water_domain_bytes = 64;
            CHECK(begin_refuses(wet, KHAOZ_ASSETS_WATER_DOMAIN_BYTES) == values{0, 64});
            auto surface = material_request();
            auto staged = request(KHAOZ_ASSETS_MATERIAL);
            staged.material = &surface;
            surface.roughness = 7;
            CHECK(begin_refuses(staged, KHAOZ_ASSETS_REFERENCE) == values{0, 7});
            surface.roughness = 0;
            surface.alpha_cutoff = std::numeric_limits<float>::infinity();
            begin_refuses(staged, KHAOZ_ASSETS_ALPHA_CUTOFF);
            CHECK(begin_refuses(request(KHAOZ_ASSETS_SKINNED_MESH), KHAOZ_ASSETS_KIND) ==
                  values{KHAOZ_ASSETS_TRANSFER, KHAOZ_ASSETS_SKINNED_MESH});
            const auto bare = request(KHAOZ_ASSETS_MESH);
            CHECK(khaoz_assets_staged_begin(renderer, &bare, &begun, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE);
            CHECK(refusal.expected == sizeof(khaoz_assets_mesh_desc));

            token plain{};
            ok(khaoz_assets_mesh_create(renderer, &plain_desc, &plain, nullptr));
            const auto mesh = stage.begin_mesh(plain_desc);
            stage.write_mesh(mesh, plain_desc, 64);
            const auto publish_refuses = [&](const khaoz_assets_publish_desc& desc, khaoz_status status) {
                CHECK(stage.publish(mesh, desc, &refusal) == status);
                CHECK_FALSE(stage.state().assets.mesh(mesh));
            };
            publish_refuses(publication(0, material), KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_CALLER_KEY) == values{1, 0});
            publish_refuses(publication(first_mesh_key, material), KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DUPLICATE_KEY);
            CHECK(refusal.actual == first_mesh_key);
            publish_refuses(publication(staged_key, 0), KHAOZ_ERROR_STALE_HANDLE);
            publish_refuses(publication(staged_key, plain), KHAOZ_ERROR_WRONG_KIND);
            auto crowded = publication(staged_key, material);
            crowded.references[3] = material;
            publish_refuses(crowded, KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(field_refused(refusal, KHAOZ_ASSETS_REFERENCE) == values{0, material});
            CHECK_FALSE(stage.state().assets.mesh_for_packet(staged_key));
            ok(stage.publish(mesh, publication(staged_key, material)));

            surface = material_request();
            std::ranges::copy(std::span{glow}.first<3>(), surface.emissive_factor);
            const auto glowing = stage.begin_material(surface);
            stage.write_all(glowing, KHAOZ_ASSETS_STREAM_PARAMS, std::as_bytes(std::span{glow}), sizeof(glow));
            CHECK(stage.publish(glowing, publication(staged_key, 0), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.block_index == KHAOZ_ASSETS_CALLER_KEY);
            CHECK(stage.publish(glowing, publication(0, mesh), &refusal) == KHAOZ_ERROR_WRONG_KIND);
            ok(stage.publish(glowing, publication(0, 0)));
            stage.release({mesh, plain, material, glowing});
        });
    }

    TEST_CASE("ACancelledAssetGoesAtEveryPoint") {
        on_vulkan([](const staged_scene& stage) {
            const auto lanes = model_vertices(0);
            const auto desc = mesh_of(lanes, 0);
            const auto pixels = std::as_bytes(std::span{texels});
            const auto untouched = stage.begin_mesh(desc, sizeof(water_triangle));
            const auto half = stage.begin_mesh(desc);
            ok(stage.write(half, KHAOZ_ASSETS_STREAM_VERTICES, 0, std::as_bytes(std::span{lanes}).first(100)));
            const auto texture = stage.begin_texture(texture_request());
            ok(stage.write(texture, KHAOZ_ASSETS_STREAM_TEXELS, 0, pixels.first(20)));
            const auto levels = stage.begin_texture(texture_request());
            ok(stage.write(levels, KHAOZ_ASSETS_STREAM_TEXELS, 0, pixels));
            const auto submitted = stage.begin(request(KHAOZ_ASSETS_TRANSFER));
            const auto idle = stage.begin(request(KHAOZ_ASSETS_TRANSFER));
            ok(stage.submit(submitted, std::array{levels}));
            stage.release({untouched, half, texture, idle, submitted, levels});
            for (const auto& [kind, asset] :
                 {std::pair{KHAOZ_ASSETS_MESH, untouched}, std::pair{KHAOZ_ASSETS_MESH, half},
                  std::pair{KHAOZ_ASSETS_TEXTURE, texture}, std::pair{KHAOZ_ASSETS_TEXTURE, levels},
                  std::pair{KHAOZ_ASSETS_TRANSFER, idle}, std::pair{KHAOZ_ASSETS_TRANSFER, submitted}})
                expect_stale_release(stage.scene, kind, asset);

            // The renderer goes with these open.
            ok(stage.write(stage.begin_mesh(desc), KHAOZ_ASSETS_STREAM_INDICES, 0,
                           std::as_bytes(std::span{indices16}).first(4)));
            const auto open = stage.begin_texture(texture_request());
            ok(stage.write(open, KHAOZ_ASSETS_STREAM_TEXELS, 0, pixels));
            ok(stage.submit(stage.begin(request(KHAOZ_ASSETS_TRANSFER)), std::array{open}));
        });
    }
}

#if defined(__APPLE__)
TEST_SUITE("RenderAssetsMetal") {
    TEST_CASE("MetalStagesTheSameMeshAndMaterial") {
        metal_test_device device;
        {
            const staged_scene scene(device.id, true);
            check_staged_equals_plain(scene);
            check_staged_material(scene);
        }
        device.close();
    }
}
#endif
} // namespace
