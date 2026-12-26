#pragma once

#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <span>
#include <vector>

namespace khaoz::render::test {

using token = khaoz_render_resource_token;
using byte_view = std::span<const std::byte>;
using values = std::array<uint64_t, 2>;

inline khaoz_assets_staged_desc staged_request(uint32_t kind) {
    khaoz_assets_staged_desc desc{};
    desc.size = sizeof(desc);
    desc.version = KHAOZ_ASSETS_DESCRIPTOR_VERSION;
    desc.kind = kind;
    return desc;
}

inline khaoz_assets_publish_desc publication(uint64_t key, token first) {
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
        auto staged = staged_request(KHAOZ_ASSETS_TEXTURE);
        staged.texture = &desc;
        return begin(staged);
    }

    [[nodiscard]] token begin_material(const khaoz_assets_material_desc& desc) const {
        auto staged = staged_request(KHAOZ_ASSETS_MATERIAL);
        staged.material = &desc;
        return begin(staged);
    }

    [[nodiscard]] token begin_mesh(const khaoz_assets_mesh_desc& plain, uint32_t water_bytes = 0) const {
        const auto desc = without_streams(plain);
        auto staged = staged_request(KHAOZ_ASSETS_MESH);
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

template <class Test> void with_staged_scene(Test test) {
    khaoz::gpu::test::headless device;
    {
        const staged_scene scene(device.id, false);
        test(scene);
    }
    device.verify_and_close();
}

inline values refused(const khaoz_render_refusal& refusal, khaoz_assets_reason reason, uint32_t field) {
    CHECK(refusal.reason == reason);
    CHECK(refusal.block_index == field);
    return {refusal.expected, refusal.actual};
}

inline values field_refused(const khaoz_render_refusal& refusal, khaoz_assets_field field) {
    return refused(refusal, KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD, static_cast<uint32_t>(field));
}

} // namespace khaoz::render::test
