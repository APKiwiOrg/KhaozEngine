#include "khaoz/khaoz_assets.h"
#include "render/gfx/recorder.hpp"
#include "render/renderer_state.hpp"
#include "render_program_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <stdexcept>
#include <tuple>
#include <vector>

namespace {
using khaoz::gpu::test::ok;

struct assets_fixture {
    khaoz_renderer_token renderer{};

    explicit assets_fixture(khaoz_gpu_handle device, uint32_t backend = KHAOZ_GPU_BACKEND_VULKAN) {
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device,
                                              backend,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1};
        ok(khaoz_render_renderer_create(&desc, &renderer, nullptr));
    }
    ~assets_fixture() { khaoz_render_renderer_destroy(renderer, nullptr); }
    assets_fixture(const assets_fixture&) = delete;
    assets_fixture& operator=(const assets_fixture&) = delete;
};

constexpr std::array<uint32_t, 8> rgba{0xffce4517, 0xffce4517, 0xffce4517, 0xffce4517,
                                       0xffce4517, 0xffce4517, 0xffce4517, 0xffce4517};

khaoz_assets_texture_desc image(uint32_t policy = KHAOZ_ASSETS_MIPS_FULL) {
    return {sizeof(khaoz_assets_texture_desc),
            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            4,
            2,
            KHAOZ_GPU_FORMAT_RGBA8_UNORM,
            policy,
            rgba.data(),
            sizeof(rgba)};
}

namespace gfx = khaoz::render::gfx;
using khaoz::render::test::program_fixture;

constexpr std::array<uint32_t, 23> expected_kinds{KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                                  KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                                  KHAOZ_GPU_RESOURCE_SAMPLER,
                                                  KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER};

auto rigid_reflection() {
    std::array<khaoz_gpu_shader_binding_v2, expected_kinds.size()> result{};
    std::array<uint32_t, 3> slots{};
    for (uint32_t index = 0; index < result.size(); ++index) {
        const auto kind = expected_kinds[index];
        const uint32_t space = kind == KHAOZ_GPU_RESOURCE_SAMPLER             ? KHAOZ_GPU_METAL_NAMESPACE_SAMPLER
                               : kind == KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY ? KHAOZ_GPU_METAL_NAMESPACE_TEXTURE
                                                                              : KHAOZ_GPU_METAL_NAMESPACE_BUFFER;
        const auto stages =
            index == 0 ? KHAOZ_GPU_SHADER_VERTEX | KHAOZ_GPU_SHADER_FRAGMENT : KHAOZ_GPU_SHADER_FRAGMENT;
        result[result.size() - 1 - index] = {sizeof(khaoz_gpu_shader_binding_v2),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             0,
                                             index,
                                             kind,
                                             static_cast<uint32_t>(stages),
                                             slots.at(space)++,
                                             space};
    }
    return result;
}

void register_rigid(khaoz_renderer_token renderer, bool metal, std::span<const khaoz_gpu_shader_binding_v2> reflected) {
    program_fixture program;
    constexpr std::string_view id = "model.rigid";
    program.record.key = {id.data(), nullptr, static_cast<uint32_t>(id.size()), 0};
    program.record.bindings = reflected.data();
    program.record.binding_count = static_cast<uint32_t>(reflected.size());
    auto table = khaoz::render::test::table(std::span{&program.record, 1});
    if (metal) {
        program.use_msl();
        table.payload_kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL;
    }
    ok(khaoz_render_programs_register(renderer, &table, nullptr, 0, nullptr));
}

khaoz::render::renderer_state& resolve(khaoz_renderer_token token) {
    khaoz::render::renderer_state* state{};
    ok(khaoz::render::resolve_renderer(token, state, nullptr));
    REQUIRE(state != nullptr);
    return *state;
}

template <typename T> T present(std::optional<T> view) {
    if (!view)
        throw std::runtime_error("The expected renderer asset is absent");
    return *view;
}

void expect_stale_release(const assets_fixture& scene, khaoz_assets_kind kind, khaoz_render_resource_token token) {
    khaoz_render_refusal refusal{};
    CHECK(khaoz_assets_release(scene.renderer, token, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
    CHECK(refusal.expected == 0);
    CHECK(refusal.actual == token);
    CHECK(refusal.block_kind == kind);
    CHECK(refusal.renderer == scene.renderer);
    CHECK(refusal.device == resolve(scene.renderer).gpu.borrow().id());
}

void check_incompatible_layout(const assets_fixture& scene, bool metal) {
    auto reflected = rigid_reflection();
    auto wrong_kind = std::ranges::find(reflected, 1u, &khaoz_gpu_shader_binding_v2::binding);
    REQUIRE(wrong_kind != reflected.end());
    wrong_kind->kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    register_rigid(scene.renderer, metal, reflected);

    const khaoz_assets_material_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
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

struct texel_readback {
    uint32_t mip;
    uint32_t bytes_per_texel;
};

std::vector<std::byte> read_texels(const gfx::device& gpu, gfx::texture_handle source, const gfx::texture_desc& desc,
                                   texel_readback request) {
    const auto width = std::max(1u, desc.width >> request.mip);
    const auto height = std::max(1u, desc.height >> request.mip);
    const auto staging = gpu.create_texture({width, height, desc.format, gfx::texture_usage::staging});
    const auto commands = gpu.create_commands();
    const gfx::recorder recording{gpu.borrow(), commands.borrow()};
    const gfx::texture_copy copy{width, height, request.mip};
    recording.begin();
    recording.copy_texture(source, staging.borrow(), &copy);
    recording.end();
    gpu.submit(commands.borrow());
    REQUIRE(gpu.drain());

    khaoz_gpu_texture_mapping mapping{};
    const auto owner = gpu.borrow().id();
    ok(khaoz_gpu_texture_try_map(owner, staging.borrow().id(), 0, KHAOZ_GPU_MAP_READ, &mapping, nullptr));
    REQUIRE(mapping.data != nullptr);
    const auto row_bytes = size_t{width} * request.bytes_per_texel;
    std::vector<std::byte> bytes(row_bytes * height);
    REQUIRE(mapping.row_pitch >= row_bytes);
    REQUIRE(mapping.size_bytes >= (size_t{height} - 1) * mapping.row_pitch + row_bytes);
    for (size_t row = 0; row < height; ++row)
        std::memcpy(bytes.data() + row * row_bytes,
                    static_cast<const std::byte*>(mapping.data) + row * mapping.row_pitch, row_bytes);
    ok(khaoz_gpu_texture_unmap(owner, staging.borrow().id(), nullptr));
    return bytes;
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
    for (const auto policy : {KHAOZ_ASSETS_MIPS_NONE, KHAOZ_ASSETS_MIPS_FULL}) {
        const auto desc = image(policy);
        khaoz_render_resource_token token{};
        ok(khaoz_assets_texture_create(renderer, &desc, &token, nullptr));
        const auto view = present(state.assets.texture(token));
        const auto levels = policy == KHAOZ_ASSETS_MIPS_FULL ? 3 : 1;
        CHECK(view.description.mip_levels == levels);
        const auto level_zero = read_texels(state.gpu, view.image, view.description, {0, 4});
        CHECK(std::ranges::equal(level_zero, std::as_bytes(std::span{rgba})));
        if (levels > 1) {
            const auto last_mip = read_texels(state.gpu, view.image, view.description, {2, 4});
            CHECK(std::ranges::equal(last_mip, std::as_bytes(std::span{rgba}).first<4>()));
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

constexpr auto vertices = [] {
    std::array<std::byte, size_t{64} * 3> bytes{};
    bytes.front() = std::byte{0x41};
    bytes.back() = std::byte{0x28};
    return bytes;
}();
constexpr auto normals = [] {
    std::array<std::byte, size_t{12} * 3> bytes{};
    bytes.front() = std::byte{0x73};
    bytes.back() = std::byte{0x59};
    return bytes;
}();
constexpr std::array<uint16_t, 3> indices16{0, 2, 1};
constexpr std::array<uint32_t, 3> indices32{0, 2, 1};
constexpr uint64_t first_mesh_key = (uint64_t{1} << 32u) | 3u;

khaoz_assets_mesh_desc mesh_request(khaoz_render_resource_token material, uint32_t format = KHAOZ_GPU_INDEX_UINT16) {
    const bool wide = format == KHAOZ_GPU_INDEX_UINT32;
    return {sizeof(khaoz_assets_mesh_desc),
            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            material,
            first_mesh_key,
            3,
            64,
            vertices.data(),
            sizeof(vertices),
            12,
            normals.data(),
            sizeof(normals),
            3,
            wide ? static_cast<const void*>(indices32.data()) : static_cast<const void*>(indices16.data()),
            static_cast<uint32_t>(wide ? sizeof(indices32) : sizeof(indices16)),
            format};
}

void expect_mapped_buffer(const gfx::device& gpu, gfx::buffer_handle staging, std::span<const std::byte> bytes) {
    const auto device = gpu.borrow().id();
    void* mapped{};
    ok(khaoz_gpu_buffer_map(device, staging.id(), KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped != nullptr);
    CHECK(std::ranges::equal(bytes, std::span{static_cast<const std::byte*>(mapped), bytes.size()}));
    ok(khaoz_gpu_buffer_unmap(device, staging.id(), nullptr));
}

void expect_buffer(const gfx::device& gpu, gfx::buffer_handle source, std::span<const std::byte> bytes) {
    const auto size = static_cast<uint32_t>(bytes.size());
    const auto staging = gpu.create_buffer(size, gfx::buffer_usage::staging);
    const auto commands = gpu.create_commands();
    const auto device = gpu.borrow().id();
    const gfx::recorder recording{gpu.borrow(), commands.borrow()};
    recording.begin();
    ok(khaoz_gpu_commands_copy_buffer(device, commands.borrow().id(), source.id(), 0, staging.borrow().id(), 0, size,
                                      nullptr));
    recording.end();
    gpu.submit(commands.borrow());
    REQUIRE(gpu.drain());

    expect_mapped_buffer(gpu, staging.borrow(), bytes);
}

void check_materials(const assets_fixture& scene, bool metal) {
    auto& state = resolve(scene.renderer);
    const auto renderer = scene.renderer;
    const auto reflected = rigid_reflection();
    register_rigid(renderer, metal, reflected);
    const auto desc = image(KHAOZ_ASSETS_MIPS_NONE);
    khaoz_render_resource_token texture{}, material{};
    ok(khaoz_assets_texture_create(renderer, &desc, &texture, nullptr));
    const khaoz_assets_material_desc material_desc{sizeof(material_desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, texture,
                                                   .5f};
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
        CHECK(draw.alpha_cutoff == .5f);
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

    auto invalid_albedo = material_desc;
    invalid_albedo.albedo = material;
    khaoz_render_resource_token invalid_material = 1;
    CHECK(khaoz_assets_material_create(renderer, &invalid_albedo, &invalid_material, &refusal) ==
          KHAOZ_ERROR_WRONG_KIND);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_KIND);
    CHECK(refusal.expected == KHAOZ_ASSETS_TEXTURE);
    CHECK(refusal.actual == material);
    CHECK(invalid_material == 0);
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
    const khaoz_assets_material_desc white{sizeof(white), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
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
    TEST_CASE("ValidTexturePublishesAndReleaseInvalidatesItsGeneration") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            khaoz_render_resource_token original{};
            const auto full = image();
            ok(khaoz_assets_texture_create(scene.renderer, &full, &original, nullptr));
            CHECK(original != 0);
            uint32_t completed{};
            ok(khaoz_gpu_device_wait(device.id, UINT64_MAX, &completed, nullptr));
            REQUIRE(completed == 1);
            ok(khaoz_assets_release(scene.renderer, original, nullptr));
            khaoz_render_resource_token replacement{};
            const auto none = image(KHAOZ_ASSETS_MIPS_NONE);
            ok(khaoz_assets_texture_create(scene.renderer, &none, &replacement, nullptr));
            CHECK(replacement != original);
            khaoz_render_refusal refusal{};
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
            if (desc.size == sizeof(desc) && desc.version == KHAOZ_ASSETS_DESCRIPTOR_VERSION) {
                uint32_t field{};
                SUBCASE("width") {
                    desc.width = 0;
                    field = KHAOZ_ASSETS_WIDTH;
                }
                SUBCASE("height") {
                    desc.height = 0;
                    field = KHAOZ_ASSETS_HEIGHT;
                }
                SUBCASE("format") {
                    desc.format = KHAOZ_GPU_FORMAT_R32_FLOAT;
                    field = KHAOZ_ASSETS_FORMAT;
                }
                SUBCASE("policy") {
                    desc.mip_policy = UINT32_MAX;
                    field = KHAOZ_ASSETS_MIP_POLICY;
                }
                SUBCASE("pixels") {
                    desc.pixels = nullptr;
                    field = KHAOZ_ASSETS_PIXELS;
                }
                SUBCASE("bytes") {
                    --desc.pixel_bytes;
                    field = KHAOZ_ASSETS_PIXEL_BYTES;
                }
                REQUIRE(field != 0);
                CHECK(create() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(refusal.reason == KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD);
                CHECK(refusal.block_index == field);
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
            const khaoz_assets_material_desc white{sizeof(white), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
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
            REQUIRE(field != 0);
            check(desc, KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, field);
        }
        device.verify_and_close();
    }

    TEST_CASE("MaterialDescriptorsRefuseAnInvalidCutoffOrHeader") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            khaoz_assets_material_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
            uint32_t reason{};
            SUBCASE("size") {
                desc.size = sizeof(uint32_t);
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_SIZE;
            }
            SUBCASE("version") {
                ++desc.version;
                reason = KHAOZ_ASSETS_REASON_DESCRIPTOR_VERSION;
            }
            SUBCASE("cutoff") {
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
                CHECK(refusal.block_index == KHAOZ_ASSETS_ALPHA_CUTOFF);
        }
        device.verify_and_close();
    }

    TEST_CASE("MaterialRequiresTheRigidProgram") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const khaoz_assets_material_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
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
struct metal_test_device {
    khaoz_gpu_handle id{};

    metal_test_device() {
        khaoz_gpu_device_diagnostic_desc request{};
        request.size = sizeof(request);
        request.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        request.backend = KHAOZ_GPU_BACKEND_METAL;
        request.legacy.size = sizeof(request.legacy);
        request.legacy.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        ok(khaoz_gpu_device_create_v2(&request, &id, nullptr));
    }

    ~metal_test_device() {
        if (id != 0)
            khaoz_gpu_device_destroy(id, nullptr);
    }

    void close() {
        ok(khaoz_gpu_device_destroy(id, nullptr));
        id = 0;
    }

    metal_test_device(const metal_test_device&) = delete;
    metal_test_device& operator=(const metal_test_device&) = delete;
};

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

TEST_SUITE("RenderMaterialGenerations") {
    TEST_CASE("TargetGenerationReplacesExistingMaterialSetsBeforeTheNextDraw") {
        khaoz::gpu::test::headless device;
        {
            const assets_fixture scene(device.id);
            const auto reflection = rigid_reflection();
            register_rigid(scene.renderer, false, reflection);
            auto& assets = resolve(scene.renderer).assets;
            const khaoz_assets_material_desc white{sizeof(white), KHAOZ_ASSETS_DESCRIPTOR_VERSION, 0, 0.0f};
            const auto material = assets.create_material(white);
            const auto mesh = assets.create_mesh(mesh_request(material));
            const auto initial = present(assets.mesh(mesh)).material_set.id();
            assets.ensure_material_sets(1);
            const auto current = present(assets.mesh(mesh)).material_set.id();
            CHECK(current != initial);
            assets.ensure_material_sets(1);
            CHECK(present(assets.mesh(mesh)).material_set.id() == current);
        }
        device.verify_and_close();
    }
}
