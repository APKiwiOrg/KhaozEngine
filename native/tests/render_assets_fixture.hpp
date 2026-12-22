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
                                              1};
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

inline void register_rigid(khaoz_renderer_token renderer, bool metal,
                           std::span<const khaoz_gpu_shader_binding_v2> reflected) {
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
            format};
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

} // namespace khaoz::render::test
