#pragma once

#include "render/gfx/recorder.hpp"
#include "render/renderer_state.hpp"
#include "render_program_fixture.hpp"

#include <algorithm>
#include <cstring>
#include <stdexcept>

namespace khaoz::render::test {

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
                                              1,
                                              0,
                                              0};
        ok(khaoz_render_renderer_create(&desc, &renderer, nullptr));
    }
    ~assets_fixture() { khaoz_render_renderer_destroy(renderer, nullptr); }
    assets_fixture(const assets_fixture&) = delete;
    assets_fixture& operator=(const assets_fixture&) = delete;
};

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

// slots counts the Metal arguments of one program by namespace.
inline khaoz_gpu_shader_binding_v2 reflected_binding(uint32_t index, uint32_t kind, uint32_t stages,
                                                     std::array<uint32_t, 3>& slots) {
    const uint32_t space = kind == KHAOZ_GPU_RESOURCE_SAMPLER             ? KHAOZ_GPU_METAL_NAMESPACE_SAMPLER
                           : kind == KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY ? KHAOZ_GPU_METAL_NAMESPACE_TEXTURE
                                                                          : KHAOZ_GPU_METAL_NAMESPACE_BUFFER;
    return {sizeof(khaoz_gpu_shader_binding_v2),
            KHAOZ_GPU_DESCRIPTOR_VERSION,
            0,
            index,
            kind,
            stages,
            slots.at(space)++,
            space};
}

inline auto rigid_reflection() {
    std::array<khaoz_gpu_shader_binding_v2, expected_kinds.size()> result{};
    std::array<uint32_t, 3> slots{};
    for (uint32_t index = 0; index < result.size(); ++index) {
        const auto stages =
            index == 0 ? KHAOZ_GPU_SHADER_VERTEX | KHAOZ_GPU_SHADER_FRAGMENT : KHAOZ_GPU_SHADER_FRAGMENT;
        result[result.size() - 1 - index] =
            reflected_binding(index, expected_kinds[index], static_cast<uint32_t>(stages), slots);
    }
    return result;
}

// Set 1 of model.skinned.
inline auto skinned_reflection() {
    constexpr std::array<uint32_t, 13> kinds{KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                             KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_RESOURCE_SAMPLER,
                                             KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_RESOURCE_SAMPLER,
                                             KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY,
                                             KHAOZ_GPU_RESOURCE_SAMPLER,           KHAOZ_GPU_RESOURCE_SAMPLER,
                                             KHAOZ_GPU_RESOURCE_TEXTURE_READ_ONLY, KHAOZ_GPU_RESOURCE_SAMPLER,
                                             KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER};
    std::array<khaoz_gpu_shader_binding_v2, kinds.size()> result{};
    std::array<uint32_t, 3> slots{};
    for (uint32_t index = 0; index < result.size(); ++index) {
        result[index] = reflected_binding(index, kinds[index], KHAOZ_GPU_SHADER_FRAGMENT, slots);
        result[index].set = 1;
    }
    return result;
}

inline void register_model(khaoz_renderer_token renderer, std::string_view id, bool metal,
                           std::span<const khaoz_gpu_shader_binding_v2> reflected) {
    program_fixture program;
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

inline void register_rigid(khaoz_renderer_token renderer, bool metal,
                           std::span<const khaoz_gpu_shader_binding_v2> reflected) {
    register_model(renderer, "model.rigid", metal, reflected);
}

inline khaoz::render::renderer_state& resolve(khaoz_renderer_token token) {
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

inline khaoz_assets_material_desc material_request(khaoz_render_resource_token albedo = 0, float cutoff = 0.0F) {
    return {sizeof(khaoz_assets_material_desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, albedo, cutoff, {}, 0, 0, 0};
}

inline khaoz_assets_mesh_desc mesh_request(khaoz_render_resource_token material,
                                           uint32_t format = KHAOZ_GPU_INDEX_UINT16) {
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
            format,
            KHAOZ_ASSETS_PROGRAM_MODEL,
            0};
}

// The descriptor a mesh is staged with: the one of its create call without its streams, its key and its material.
inline khaoz_assets_mesh_desc without_streams(khaoz_assets_mesh_desc desc) {
    desc.vertices = desc.outline_normals = desc.indices = nullptr;
    desc.material = 0;
    desc.caller_key = 0;
    return desc;
}

inline khaoz_assets_foliage_batch_desc without_streams(khaoz_assets_foliage_batch_desc desc) {
    desc.instances = nullptr;
    desc.caller_key = 0;
    return desc;
}

inline khaoz_assets_staged_desc staged_request(uint32_t kind) {
    khaoz_assets_staged_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_ASSETS_DESCRIPTOR_VERSION;
    desc.kind = kind;
    return desc;
}

inline void write_whole_stream(khaoz_renderer_token renderer, khaoz_render_resource_token asset,
                               khaoz_assets_stream stream, std::span<const std::byte> bytes) {
    const khaoz_assets_write_desc range{sizeof(range),
                                        KHAOZ_ASSETS_DESCRIPTOR_VERSION,
                                        static_cast<uint32_t>(stream),
                                        static_cast<uint32_t>(bytes.size()),
                                        0,
                                        bytes.data()};
    ok(khaoz_assets_staged_write(renderer, asset, &range, nullptr));
}

inline std::span<const std::byte> stream_bytes(const void* bytes, uint32_t size) {
    return {static_cast<const std::byte*>(bytes), size};
}

// A mesh with every byte written that waits for its publication.
inline khaoz_render_resource_token stage_mesh(khaoz_renderer_token renderer, const khaoz_assets_mesh_desc& desc) {
    const auto layout = without_streams(desc);
    auto staged = staged_request(KHAOZ_ASSETS_MESH);
    staged.mesh = &layout;
    khaoz_render_resource_token mesh{};
    ok(khaoz_assets_staged_begin(renderer, &staged, &mesh, nullptr));
    write_whole_stream(renderer, mesh, KHAOZ_ASSETS_STREAM_VERTICES, stream_bytes(desc.vertices, desc.vertex_bytes));
    write_whole_stream(renderer, mesh, KHAOZ_ASSETS_STREAM_OUTLINE_NORMALS,
                       stream_bytes(desc.outline_normals, desc.outline_bytes));
    write_whole_stream(renderer, mesh, KHAOZ_ASSETS_STREAM_INDICES, stream_bytes(desc.indices, desc.index_bytes));
    return mesh;
}

// The same for a foliage batch.
inline khaoz_render_resource_token stage_batch(khaoz_renderer_token renderer,
                                               const khaoz_assets_foliage_batch_desc& desc) {
    const auto layout = without_streams(desc);
    auto staged = staged_request(KHAOZ_ASSETS_FOLIAGE_BATCH);
    staged.foliage_batch = &layout;
    khaoz_render_resource_token batch{};
    ok(khaoz_assets_staged_begin(renderer, &staged, &batch, nullptr));
    write_whole_stream(renderer, batch, KHAOZ_ASSETS_STREAM_INSTANCES,
                       stream_bytes(desc.instances, desc.instance_bytes));
    return batch;
}

constexpr auto rest_vertices = [] {
    std::array<std::byte, size_t{96} * 3> bytes{};
    bytes.front() = std::byte{0x31};
    bytes.back() = std::byte{0x62};
    return bytes;
}();
constexpr std::array<uint16_t, 6> skin_indices{0, 1, 2, 2, 1, 0};
constexpr uint32_t skin_bones = 5;
constexpr uint64_t first_skin_key = first_mesh_key;

inline khaoz_assets_skinned_mesh_desc skin_request(khaoz_render_resource_token material,
                                                   uint64_t key = first_skin_key) {
    return {sizeof(khaoz_assets_skinned_mesh_desc),
            KHAOZ_ASSETS_DESCRIPTOR_VERSION,
            material,
            0,
            key,
            rest_vertices.data(),
            3,
            96,
            sizeof(rest_vertices),
            skin_bones,
            skin_indices.data(),
            6,
            sizeof(skin_indices),
            KHAOZ_GPU_INDEX_UINT16,
            {1, 2, 3, 4},
            0};
}

inline void expect_stale_release(const assets_fixture& scene, khaoz_assets_kind kind,
                                 khaoz_render_resource_token token) {
    khaoz_render_refusal refusal{};
    CHECK(khaoz_assets_release(scene.renderer, token, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.reason == KHAOZ_ASSETS_REASON_STALE);
    CHECK(refusal.expected == 0);
    CHECK(refusal.actual == token);
    CHECK(refusal.block_kind == kind);
    CHECK(refusal.renderer == scene.renderer);
    CHECK(refusal.device == resolve(scene.renderer).gpu.borrow().id());
}

inline void expect_mapped_buffer(const gfx::device& gpu, gfx::buffer_handle staging, std::span<const std::byte> bytes) {
    const auto device = gpu.borrow().id();
    void* mapped{};
    ok(khaoz_gpu_buffer_map(device, staging.id(), KHAOZ_GPU_MAP_READ, &mapped, nullptr));
    REQUIRE(mapped != nullptr);
    CHECK(std::ranges::equal(bytes, std::span{static_cast<const std::byte*>(mapped), bytes.size()}));
    ok(khaoz_gpu_buffer_unmap(device, staging.id(), nullptr));
}

inline void expect_buffer(const gfx::device& gpu, gfx::buffer_handle source, std::span<const std::byte> bytes) {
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

struct texel_readback {
    uint32_t mip;
    uint32_t bytes_per_texel;
};

inline std::vector<std::byte> read_texels(const gfx::device& gpu, gfx::texture_handle source,
                                          const gfx::texture_desc& desc, texel_readback request) {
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
#endif

} // namespace khaoz::render::test
