#include "gpu_metal_fixture.hpp"
#include "render/directional_shadow_pass.hpp"
#include "render/foliage_pass.hpp"
#include "render/interior_cut_pass.hpp"
#include "render/p1_recording_passes.hpp"
#include "render_assets_fixture.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <memory>
#include <span>
#include <stdexcept>
#include <string_view>
#include <vector>

namespace khaoz::render {
namespace {

using namespace test;

constexpr uint32_t width = 8;
constexpr std::array<uint16_t, 4> red{0x3c00, 0, 0, 0x3c00};
constexpr std::array<uint16_t, 4> green{0, 0x3c00, 0, 0x3c00};
constexpr std::array<uint16_t, 4> atlas_green{0, 0x3c00, 0x3c00, 0x3c00};
constexpr std::array<uint16_t, 4> clear{};

constexpr std::string_view mesh_shader = R"(
#include <metal_stdlib>
using namespace metal;
vertex float4 triangle(uint vertex_id [[vertex_id]], uint instance_id [[instance_id]]) {
    const float2 corners[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
    float2 p = corners[vertex_id];
    p.x = p.x * 0.25 + (instance_id == 0 ? -0.75 : 0.25);
    return float4(p, 0.5, 1);
}
fragment float4 shade(constant float4& material [[buffer(5)]], texture2d<float> atlas [[texture(3)]]) {
    return float4(material.rg, atlas.get_width() > 1 ? 1.0 : 0.0, 1);
}
fragment float shadow() { return 0.5; }
)";

void register_program(khaoz_renderer_token renderer, std::string_view name,
                      std::span<const khaoz_gpu_shader_binding_v2> reflection, bool shadow) {
    program_fixture program;
    program.use_msl();
    for (auto* stage : {&program.vertex, &program.fragment}) {
        stage->bytes = mesh_shader.data();
        stage->byte_count = static_cast<uint32_t>(mesh_shader.size());
    }
    if (shadow) {
        program.fragment.entry_point = "shadow";
        program.fragment.entry_point_bytes = 6;
    }
    program.record.key = {name.data(), nullptr, static_cast<uint32_t>(name.size()), 0};
    program.record.bindings = reflection.data();
    program.record.binding_count = static_cast<uint32_t>(reflection.size());
    auto request = table(std::span{&program.record, 1});
    request.payload_kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL;
    ok(khaoz_render_programs_register(renderer, &request, nullptr, 0, nullptr));
}

class record_scene_color final : public recording_pass {
  public:
    record_scene_color() : recording_pass(recording_slot::after_opaque) {}

    pass_access access(const pass_context&) const override { return {}; }
    void prepare(pass_context&) override {}
    void record(record_context& context) override {
        if (refuse)
            throw std::runtime_error("The fixture refused the recording");
        color = context.targets.attachment(frame_target::color);
    }
    void abandon() noexcept override {}

    gfx::texture_handle color;
    bool refuse{};
};

struct mesh_scene {
    gpu::test::metal_fixture device;
    assets_fixture scene{device.owner, KHAOZ_GPU_BACKEND_METAL};
    renderer_state& renderer{resolve(scene.renderer)};
    gfx::owned_handle<gfx::object_kind::commands> list{renderer.gpu.create_commands()};
    skinned_upload posed;
    deformed_skin_upload deformed;
    interior_cut_pass interiors;
    foliage_upload plants;
    record_scene_color* capture{};

    explicit mesh_scene(bool shadows = false) {
        register_program(scene.renderer, "model.rigid", rigid_reflection(), false);
        pass_list passes;
        auto upload = std::make_unique<p1_frame_upload>();
        const auto& buffers = *upload;
        passes.push_back(std::move(upload));
        directional_shadow_pass* cascade{};
        if (shadows) {
            const auto binding = program_fixture{}.binding;
            register_program(scene.renderer, "shadow.cascade", std::span{&binding, 1}, true);
            auto shadow =
                std::make_unique<directional_shadow_pass>(buffers, skin_uploads{posed, deformed}, interiors, plants);
            cascade = shadow.get();
            passes.push_back(std::move(shadow));
        }
        passes.push_back(std::make_unique<p1_opaque>(buffers, cascade));
        auto reader = std::make_unique<record_scene_color>();
        capture = reader.get();
        passes.push_back(std::move(reader));
        const khaoz_render_renderer_desc desc{sizeof(desc),
                                              KHAOZ_RENDER_DESCRIPTOR_VERSION,
                                              device.owner,
                                              KHAOZ_GPU_BACKEND_METAL,
                                              1,
                                              {KHAOZ_GPU_FORMAT_RGBA8_UNORM},
                                              KHAOZ_RENDER_NO_DEPTH,
                                              1,
                                              0,
                                              0};
        renderer.recording = frame_recording{desc, std::move(passes), {}, {.shadows = cascade}};
    }

    resource_token mesh(uint64_t key, const std::array<uint16_t, 4>& color) const {
        auto material = material_request();
        material.emissive_factor[0] = color[0] != 0 ? 1.0F : 0.0F;
        material.emissive_factor[1] = color[1] != 0 ? 1.0F : 0.0F;
        auto geometry = mesh_request(renderer.assets.create_material(material));
        geometry.caller_key = key;
        return renderer.assets.create_mesh(geometry);
    }

    khaoz_render_record_results record(const prepared_frame& frame) const {
        const gfx::recorder commands{renderer.gpu.borrow(), list.borrow()};
        commands.begin();
        const auto result = renderer.recording.record(renderer, frame, list.borrow(), {});
        commands.end();
        renderer.gpu.submit(list.borrow());
        device.wait();
        return result;
    }

    void check_color(const prepared_frame& frame, uint32_t x, const std::array<uint16_t, 4>& expected) const {
        const auto desc = frame_target_layout{frame.target_key()}.describe(frame_target::color);
        const auto pixels = read_texels(renderer.gpu, capture->color, desc, {0, sizeof(expected)});
        const auto offset = (width + x) * sizeof(expected);
        CHECK(std::ranges::equal(std::span{pixels}.subspan(offset, sizeof(expected)),
                                 std::as_bytes(std::span{expected})));
    }
};

prepared_frame prepare(std::span<const uint64_t> keys, bool shadows = false) {
    std::vector<khaoz_render_rigid_instance> instances;
    for (const auto key : keys) {
        auto& row = instances.emplace_back();
        row.mesh_key = key;
        row.flags = KHAOZ_RENDER_RIGID_CASTS_SHADOWS;
        std::ranges::copy(cascade_matrix_identity, row.transform);
    }
    frame_packet packet;
    packet.view.internal_width = packet.view.display_width = width;
    packet.view.internal_height = packet.view.display_height = width;
    packet.post.flags = KHAOZ_RENDER_POST_HDR;
    packet.results.rigid_instance_count = static_cast<uint32_t>(instances.size());
    packet.rigid = std::as_bytes(std::span{instances});
    if (shadows) {
        packet.shadow.effective_mode = KHAOZ_RENDER_SHADOW_MAP;
        packet.shadow.resolution = 256;
        packet.shadow.cascade_count = 1;
        packet.shadow.light_direction[2] = -1;
        std::ranges::copy(cascade_matrix_identity, packet.shadow.light_rotation);
        std::ranges::copy(cascade_matrix_identity, packet.shadow.inverse_light_rotation);
        packet.shadow_capture.count = 1;
        packet.shadow_capture.centers_and_radii[3] = 10;
        std::ranges::fill(std::span{packet.shadow_capture.caster_mins}.first<3>(), -10);
        std::ranges::fill(std::span{packet.shadow_capture.caster_maxes}.first<3>(), 10);
    }
    prepared_frame frame;
    packet.pack(frame, KHAOZ_GPU_BACKEND_METAL);
    return frame;
}

} // namespace

TEST_SUITE("RenderRecordingMeshesMetal") {
    TEST_CASE("Recording a prepared frame sees a release or replacement since packing") {
        const mesh_scene scene;
        const auto old = scene.mesh(first_mesh_key, red);
        const std::array keys{first_mesh_key};
        const auto frame = prepare(keys);
        REQUIRE(scene.record(frame).drawn_rigid_instance_count == 1);
        scene.check_color(frame, 1, red);

        scene.renderer.assets.release(old);
        bool replaces = false;
        SUBCASE("Released") {}
        SUBCASE("Replaced with another material") {
            scene.mesh(first_mesh_key, green);
            replaces = true;
        }
        CHECK(scene.record(frame).drawn_rigid_instance_count == 0);
        scene.check_color(frame, 1, clear);

        if (replaces) {
            const auto fresh = prepare(keys);
            REQUIRE(scene.record(fresh).drawn_rigid_instance_count == 1);
            scene.check_color(fresh, 1, green);
        }
    }

    TEST_CASE("A retry after a refused recording resolves meshes again") {
        const mesh_scene scene;
        const auto mesh = scene.mesh(first_mesh_key, red);
        const std::array keys{first_mesh_key};
        const auto frame = prepare(keys);
        const gfx::recorder commands{scene.renderer.gpu.borrow(), scene.list.borrow()};
        scene.capture->refuse = true;
        commands.begin();
        CHECK_THROWS_AS(scene.renderer.recording.record(scene.renderer, frame, scene.list.borrow(), {}),
                        std::runtime_error);
        commands.end();
        scene.renderer.gpu.submit(scene.list.borrow());
        scene.device.wait();

        scene.renderer.assets.unpublish_mesh(mesh);
        scene.capture->refuse = false;
        CHECK(scene.record(frame).drawn_rigid_instance_count == 0);
        scene.check_color(frame, 1, clear);
    }

    TEST_CASE("Adjacent rigid draws use the material of each mesh") {
        const mesh_scene scene;
        const std::array keys{first_mesh_key, first_mesh_key + 1};
        scene.mesh(keys[0], red);
        scene.mesh(keys[1], green);
        const auto frame = prepare(keys);
        const auto result = scene.record(frame);
        REQUIRE(result.drawn_rigid_instance_count == keys.size());
        CHECK(result.scene_draw_count == keys.size());
        CHECK(result.rigid_triangle_count == keys.size());
        scene.check_color(frame, 1, red);
        scene.check_color(frame, 5, green);
    }

    TEST_CASE("Both the first shadow recording and the next sample the live atlas") {
        const mesh_scene scene(true);
        scene.mesh(first_mesh_key, green);
        const std::array keys{first_mesh_key};
        const auto frame = prepare(keys, true);
        const auto first = scene.record(frame);
        CHECK(first.recorded_pass_count == 2);
        CHECK(first.recorded_draw_count == 2);
        CHECK(first.rigid_triangle_count == 2);
        scene.check_color(frame, 1, atlas_green);

        const auto next = scene.record(frame);
        CHECK(next.recorded_pass_count == 1);
        CHECK(next.recorded_draw_count == 1);
        CHECK(next.rigid_triangle_count == 1);
        scene.check_color(frame, 1, atlas_green);
    }
}

} // namespace khaoz::render
