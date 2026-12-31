#include "gpu/metal/api.hpp"
#include "gpu/recording_lifetime.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_fixture.hpp"
#include "gpu_uniform_scene.hpp"
#include "gpu_window_close.hpp"
#include "metal_window_fixture.hpp"

#include <bit>
#include <future>

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace {

constexpr std::string_view source = R"(
#include <metal_stdlib>
using namespace metal;
constant float2 corners[] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
struct scaled_vertex { float scale [[attribute(0)]]; };
vertex float4 triangle(uint id [[vertex_id]]) { return float4(corners[id], 0, 1); }
vertex float4 scaled(scaled_vertex input [[stage_in]], uint id [[vertex_id]]) {
    return float4(corners[id] * input.scale, 0, 1);
}
fragment float4 shade(constant float4& color [[buffer(0)]]) { return color; }
kernel void copy(constant uint4& input [[buffer(0)]], device uint4& output [[buffer(1)]]) { output = input; }
)";

uniform_shaders shaders(std::string_view vertex = "triangle") {
    const auto bytes = std::as_bytes(std::span(source));
    return {KHAOZ_GPU_SHADER_PAYLOAD_MSL, {bytes, vertex}, {bytes, "shade"}, {bytes, "copy"}};
}

uint64_t stalls(khaoz_gpu_handle owner) {
    auto counters = record<khaoz_gpu_device_counters>();
    ok(khaoz_gpu_device_read_counters(owner, &counters, nullptr));
    return counters.backpressure_stall_count;
}

struct metal_scene {
    explicit metal_scene(uint32_t frames = 0) : device(frames), scene(device.owner, shaders()) {}

    NS::SharedPtr<NS::AutoreleasePool> pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    metal_fixture device;
    uniform_scene scene;
};

struct window_scene {
    static constexpr uint32_t frames = 2;

    window_scene() {
        layer = NS::TransferPtr(static_cast<NS::Object*>(khaoz_test_metal_new_layer()));
        auto request = record<khaoz_gpu_device_windowed_desc>();
        request.width = 32;
        request.height = 24;
        request.flags = KHAOZ_GPU_WINDOW_DRAWABLE_AVAILABLE | KHAOZ_GPU_WINDOW_VSYNC;
        request.window = record<khaoz_gpu_borrowed_window_desc>();
        request.window.kind = KHAOZ_GPU_WINDOW_COCOA;
        request.window.window = std::bit_cast<uintptr_t>(layer.get());
        request.startup = record<khaoz_gpu_device_diagnostic_desc>();
        request.startup.legacy = record<khaoz_gpu_device_desc>();
        request.startup.backend = KHAOZ_GPU_BACKEND_METAL;
        request.startup.frames_in_flight = frames;
        ok(khaoz_test_open_metal_layer(&request, &owner, nullptr));
    }

    ~window_scene() { CHECK(close_window_device(owner) == KHAOZ_OK); }
    window_scene(const window_scene&) = delete;
    window_scene& operator=(const window_scene&) = delete;

    // The first draw to the window submits what the list recorded before it.
    void clear_window(khaoz_gpu_handle list) const { ok(try_clear_window(list, nullptr)); }

    khaoz_status try_clear_window(khaoz_gpu_handle list, khaoz_gpu_refusal* refusal) const {
        auto frame = record<khaoz_gpu_presentation_snapshot>();
        ok(khaoz_gpu_device_read_presentation(owner, &frame, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(owner, list, frame.framebuffer, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        return khaoz_gpu_commands_clear_color(owner, list, &clear, refusal);
    }

    NS::SharedPtr<NS::AutoreleasePool> pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
    NS::SharedPtr<NS::Object> layer;
    khaoz_gpu_handle owner{};
};

// Keeps the GPU from starting what a list records after this.
class held_commands {
  public:
    held_commands(const uniform_scene& scene, khaoz_gpu_handle list) : owner_(scene.owner) {
        ok(khaoz_test_metal_hold_commands(owner_, list, &gate_, nullptr));
    }
    ~held_commands() { release(); }
    held_commands(const held_commands&) = delete;
    held_commands& operator=(const held_commands&) = delete;

    void release() {
        if (gate_ != nullptr)
            khaoz_test_metal_release_commands(std::exchange(gate_, nullptr));
    }

    struct submit_request {
        khaoz_gpu_handle list;
        khaoz_gpu_handle held_buffer;
    };

    // Submits beside the held work, which uses the buffer, and reports whether the submit waited for it.
    bool blocks(submit_request request) {
        const auto device = device_for(owner_);
        const auto target = buffer_for(owner_, request.held_buffer);
        std::shared_ptr<submission> held;
        {
            const std::lock_guard lock(device->state());
            held = device->conflicting_work({request.held_buffer, target, {0, target->storage->length()}});
        }
        REQUIRE(held != nullptr);
        auto* waiting_or_done = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*held->completion, waiting_or_done);
        auto submitting = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_submit(owner_, request.list, nullptr, 0, nullptr);
            dispatch_semaphore_signal(waiting_or_done);
            return status;
        });
        dispatch_semaphore_wait(waiting_or_done, DISPATCH_TIME_FOREVER);
        const bool waited = completion_wait_test_access::was_observed(*held->completion);
        completion_wait_test_access::observe(*held->completion, nullptr);
        release();
        const auto submitted = submitting.get();
        dispatch_release(waiting_or_done);
        ok(submitted);
        return waited;
    }

  private:
    khaoz_gpu_handle owner_;
    void* gate_{};
};

khaoz_gpu_handle scaled_pipeline(khaoz_gpu_handle owner) {
    const auto stage = [](uint32_t kind, std::string_view entry) {
        auto payload = record<khaoz_gpu_shader_payload>();
        payload.stage = kind;
        payload.kind = KHAOZ_GPU_SHADER_PAYLOAD_MSL;
        payload.bytes = source.data();
        payload.byte_count = static_cast<uint32_t>(source.size());
        payload.entry_point = entry.data();
        payload.entry_point_bytes = static_cast<uint32_t>(entry.size());
        return payload;
    };
    const auto vertex = stage(KHAOZ_GPU_SHADER_VERTEX, "scaled");
    const auto fragment = stage(KHAOZ_GPU_SHADER_FRAGMENT, "shade");
    auto binding = record<khaoz_gpu_shader_binding_v2>();
    binding.kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    binding.stages = KHAOZ_GPU_SHADER_FRAGMENT;
    auto program = record<khaoz_gpu_graphics_program_desc>();
    program.vertex = &vertex;
    program.fragment = &fragment;
    program.bindings = &binding;
    program.binding_count = 1;
    auto element = record<khaoz_gpu_resource_layout_element>();
    element.kind = KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER;
    element.stages = KHAOZ_GPU_SHADER_FRAGMENT;
    element.dynamic_offset = 1;
    auto elements = record<khaoz_gpu_resource_layout_desc>();
    elements.elements = &element;
    elements.element_count = 1;
    khaoz_gpu_handle layout{};
    ok(khaoz_gpu_resource_layout_create(owner, &elements, &layout, nullptr));
    auto color = record<khaoz_gpu_pipeline_attachment>();
    color.format = KHAOZ_GPU_FORMAT_RGBA8_UNORM;
    auto stream = record<khaoz_gpu_vertex_binding>();
    stream.stride = sizeof(float);
    auto attribute = record<khaoz_gpu_vertex_attribute>();
    attribute.format = KHAOZ_GPU_VERTEX_FORMAT_FLOAT1;
    auto desc = record<khaoz_gpu_graphics_pipeline_desc>();
    ok(khaoz_gpu_graphics_program_create(owner, &program, &desc.program, nullptr));
    desc.layouts = &layout;
    desc.colors = &color;
    desc.layout_count = desc.color_count = desc.sample_count = desc.depth_clip = 1;
    desc.cull = KHAOZ_GPU_CULL_NONE;
    desc.vertex_bindings = &stream;
    desc.vertex_attributes = &attribute;
    desc.vertex_binding_count = desc.vertex_attribute_count = 1;
    khaoz_gpu_handle pipeline{};
    ok(khaoz_gpu_graphics_pipeline_create(owner, &desc, &pipeline, nullptr));
    return pipeline;
}

constexpr std::array<float, 3> covering{1, 1, 1};
constexpr std::array<float, 3> collapsed{};

// Draws take their vertices from a uniform buffer, which only Metal admits.
struct vertex_uniforms {
    explicit vertex_uniforms(const uniform_scene& target)
        : scene(target), pipeline(scaled_pipeline(target.owner)),
          buffer(
              target.buffer({.usage = KHAOZ_GPU_BUFFER_UNIFORM | KHAOZ_GPU_BUFFER_VERTEX, .bytes = sizeof(covering)})) {
    }

    void bind(khaoz_gpu_handle list) const {
        ok(khaoz_gpu_commands_set_pipeline(scene.owner, list, pipeline, nullptr));
        ok(khaoz_gpu_commands_set_vertex_buffer(scene.owner, list, buffer, 0, 0, nullptr));
    }

    void write(khaoz_gpu_handle list, const std::array<float, 3>& scales) const {
        ok(khaoz_gpu_commands_update_buffer(scene.owner, list, buffer, 0, scales.data(), sizeof(scales), nullptr));
    }

    const uniform_scene& scene;
    khaoz_gpu_handle pipeline;
    khaoz_gpu_handle buffer;
};

} // namespace

TEST_SUITE("GpuMetal") {
    TEST_CASE("MetalUniformWritesAheadOfTheirDrawsKeepOnePass") {
        const metal_scene metal;
        check_writes_ahead_of_their_draws(metal.scene, [&](khaoz_gpu_handle list) {
            return static_cast<uint32_t>(list_for(metal.device.owner, list)->work->render.pass.epoch());
        });
    }

    TEST_CASE("MetalUniformWriteBehindAUseStaysBehindIt") {
        const metal_scene metal;
        check_writes_behind_a_use(metal.scene);
    }

    TEST_CASE("MetalOverlappingUniformWritesLandInTheirOrder") {
        const metal_scene metal;
        check_overlapping_writes(metal.scene);
    }

    TEST_CASE("MetalRecordedUniformWriteWinsOverDeviceWrites") {
        const metal_scene metal;
        check_device_writes_around_a_list(metal.scene);
    }

    TEST_CASE("MetalDroppedListLeavesItsUniformWritesOut") {
        const metal_scene metal;
        check_dropped_list(metal.scene);
    }

    TEST_CASE("MetalListsRecordedTogetherKeepTheirOwnUniforms") {
        const metal_scene metal(2);
        check_lists_recorded_together(metal.scene);
    }

    TEST_CASE("MetalUniformWriteBehindAVertexFetchStaysBehindIt") {
        const metal_scene metal(2);
        const vertex_uniforms vertices(metal.scene);
        metal.scene.write_now(0, red);
        metal.scene.begin();
        const auto list = metal.scene.begin();
        // A vertex fetch reads segment 0, so only a list on that segment can feed it.
        REQUIRE(list_for(metal.device.owner, list)->work->segment == 0);
        metal.scene.clear(list);
        vertices.bind(list);
        uint32_t column = 0;
        for (const auto& scales : {covering, collapsed, covering}) {
            vertices.write(list, scales);
            metal.scene.draw(list, column++, 0);
        }
        metal.scene.submit(list);
        const auto seen = metal.scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == black);
        CHECK(seen[2] == red);
    }

    TEST_CASE("MetalUnsubmittedUniformWriteStaysInvisible") {
        const metal_scene metal;
        const auto& scene = metal.scene;
        const auto owner = scene.owner;
        const auto map = [&] {
            void* mapped{};
            ok(khaoz_gpu_buffer_map(owner, scene.uniform, KHAOZ_GPU_MAP_READ, &mapped, nullptr));
            uniform_color value{};
            std::memcpy(value.data(), mapped, sizeof(value));
            return value;
        };
        scene.write_now(0, red);
        const auto list = scene.begin();
        scene.write(list, 0, green);
        ok(khaoz_gpu_commands_end(owner, list, nullptr));
        CHECK(map() == red);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_submit(owner, list, nullptr, 0, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
        CHECK(refusal.subject == scene.uniform);
        ok(khaoz_gpu_buffer_unmap(owner, scene.uniform, nullptr));
        ok(khaoz_gpu_submit(owner, list, nullptr, 0, nullptr));
        CHECK(map() == green);
        ok(khaoz_gpu_buffer_unmap(owner, scene.uniform, nullptr));
    }

    TEST_CASE("MetalSubmitWaitsForTheListThatReadsItsUniformSegment") {
        const metal_scene metal(2);
        const auto& scene = metal.scene;
        constexpr std::array colors{red, green, blue};
        std::array<khaoz_gpu_handle, colors.size()> lists{};
        for (auto& list : lists)
            list = scene.begin();
        const auto segment = [&](khaoz_gpu_handle list) { return list_for(scene.owner, list)->work->segment; };
        REQUIRE(segment(lists[0]) == segment(lists[2]));
        held_commands held(scene, lists[0]);
        for (uint32_t column = 0; column < lists.size(); ++column) {
            scene.write(lists.at(column), 0, colors.at(column));
            scene.draw(lists.at(column), column, 0);
            ok(khaoz_gpu_commands_end(scene.owner, lists.at(column), nullptr));
        }
        ok(khaoz_gpu_submit(scene.owner, lists[0], nullptr, 0, nullptr));
        CHECK(held.blocks({lists[2], scene.uniform}));
        CHECK(stalls(scene.owner) == 1);
        ok(khaoz_gpu_submit(scene.owner, lists[1], nullptr, 0, nullptr));
        const auto seen = scene.painted();
        for (uint32_t column = 0; column < lists.size(); ++column) {
            CAPTURE(column);
            CHECK(seen.at(column) == colors.at(column));
        }
    }
}

TEST_SUITE("GpuMetalWindowFrames") {
    TEST_CASE("MetalSplitKeepsTheLogicalRecordingLifetime") {
        const window_scene window;
        const uniform_scene scene(window.owner, shaders());
        const auto list = scene.begin();
        const command_recording_query query{.owner = window.owner, .commands = list};
        const auto before = khaoz::gpu::recording_lifetime(query).token;
        const std::weak_ptr<const void> prefix = list_for(window.owner, list)->work->slot;
        scene.write(list, 0, red);
        scene.draw(list, 0, 0);
        window.clear_window(list);
        scene.wait();

        const auto after = khaoz::gpu::recording_lifetime(query).token;
        const std::weak_ptr<const void> suffix = list_for(window.owner, list)->work->slot;
        CHECK((prefix.owner_before(suffix) || suffix.owner_before(prefix)));
        CHECK_FALSE(before.expired());
        CHECK_FALSE((before.owner_before(after) || after.owner_before(before)));
        scene.submit(list);
    }

    TEST_CASE("MetalListsOfOneWindowFrameSubmitWithoutAWait") {
        const window_scene window;
        const uniform_scene scene(window.owner, shaders());
        SUBCASE("Both write and read one uniform range") {
            const std::array lists{scene.begin(), scene.begin()};
            held_commands held(scene, lists[0]);
            scene.write(lists[0], 0, red);
            scene.draw(lists[0], 0, 0);
            scene.submit(lists[0]);
            scene.write(lists[1], 0, green);
            scene.draw(lists[1], 1, 0);
            window.clear_window(lists[1]);
            ok(khaoz_gpu_commands_end(window.owner, lists[1], nullptr));
            CHECK_FALSE(held.blocks({lists[1], scene.uniform}));
            CHECK(stalls(window.owner) == 0);
            const auto seen = scene.painted();
            CHECK(seen[0] == red);
            CHECK(seen[1] == green);
        }
        SUBCASE("The first one reads vertices from the uniform buffer the second one writes") {
            const vertex_uniforms vertices(scene);
            scene.write_now(0, red);
            ok(khaoz_gpu_buffer_update(window.owner, vertices.buffer, 0, covering.data(), sizeof(covering), nullptr));
            const auto reader = scene.begin();
            const auto writer = scene.begin();
            REQUIRE(list_for(window.owner, writer)->work->segment == 0);
            held_commands held(scene, reader);
            vertices.bind(reader);
            scene.draw(reader, 0, 0);
            scene.submit(reader);
            vertices.write(writer, collapsed);
            ok(khaoz_gpu_commands_end(window.owner, writer, nullptr));
            CHECK_FALSE(held.blocks({writer, vertices.buffer}));
            CHECK(stalls(window.owner) == 0);
            CHECK(scene.painted()[0] == red);
        }
    }

    TEST_CASE("MetalSplitWindowFrameKeepsItsUniformWriteFromADeviceWrite") {
        const window_scene window;
        const uniform_scene scene(window.owner, shaders());
        scene.write_now(1, white);
        const auto list = scene.begin();
        scene.write(list, 0, red);
        scene.draw(list, 1, 1);
        window.clear_window(list);
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_buffer_update(window.owner, scene.uniform, 0, green.data(), sizeof(green), &refusal) ==
              KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_DEVICE_STATE);
        CHECK(refusal.subject == scene.uniform);
        scene.bind_target(list);
        scene.draw(list, 0, 0);
        scene.submit(list);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == white);
    }

    TEST_CASE("MetalSplitWindowFrameKeepsItsUniformWriteWhenTheFirstPartIsRefused") {
        const window_scene window;
        const uniform_scene scene(window.owner, shaders());
        const auto mapped = scene.buffer({.usage = KHAOZ_GPU_BUFFER_STAGING});
        const auto copied = scene.buffer({.usage = KHAOZ_GPU_BUFFER_VERTEX});
        scene.write_now(0, white);
        const auto list = scene.begin();
        ok(khaoz_gpu_commands_copy_buffer(window.owner, list, mapped, 0, copied, 0, sizeof(uniform_color), nullptr));
        scene.write(list, 0, red);
        void* data{};
        ok(khaoz_gpu_buffer_map(window.owner, mapped, KHAOZ_GPU_MAP_READ, &data, nullptr));
        khaoz_gpu_refusal refusal{};
        CHECK(window.try_clear_window(list, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
        ok(khaoz_gpu_buffer_unmap(window.owner, mapped, nullptr));
        window.clear_window(list);
        scene.bind_target(list);
        scene.draw(list, 0, 0);
        scene.submit(list);
        CHECK(scene.painted()[0] == red);
    }

    TEST_CASE("MetalSplitWindowFrameKeepsItsUniformWritesInOrder") {
        const window_scene window;
        const uniform_scene scene(window.owner, shaders());
        const auto list = scene.begin();
        bool running = false;
        std::optional<held_commands> held;
        SUBCASE("The GPU has finished the first part") {}
        SUBCASE("The GPU still runs the first part") {
            running = true;
            held.emplace(scene, list);
        }
        scene.write(list, 0, red);
        scene.draw(list, 0, 0);
        window.clear_window(list);
        if (!running)
            scene.wait();
        scene.bind_target(list);
        scene.write(list, 0, green);
        scene.draw(list, 1, 0);
        scene.write(list, 1, blue);
        scene.draw(list, 2, 1);
        if (running) {
            ok(khaoz_gpu_commands_end(window.owner, list, nullptr));
            CHECK_FALSE(held->blocks({list, scene.uniform}));
        } else {
            scene.submit(list);
        }
        CHECK(stalls(window.owner) == 0);
        const auto seen = scene.painted();
        CHECK(seen[0] == red);
        CHECK(seen[1] == green);
        CHECK(seen[2] == blue);
    }
}
