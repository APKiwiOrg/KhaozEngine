#include "gpu/vulkan/dispatch.hpp"
#include "gpu_mutex_observation.hpp"
#include "gpu_uniform_copy_shader_fixture.hpp"
#include "gpu_wait_control.hpp"

#include <algorithm>
#include <array>
#include <future>
#include <vector>

namespace {

using namespace khaoz::gpu::test;
using khaoz::gpu::abi_u32;
using khaoz::gpu::mutex_test_access;
using command = gpu_fixture_command;
using contents = std::array<uint8_t, 16>;

constexpr uint32_t frames_in_flight = 3;

constexpr contents pattern(uint8_t seed) {
    contents bytes{};
    for (size_t i = 0; i < bytes.size(); ++i)
        bytes[i] = static_cast<uint8_t>(seed + i);
    return bytes;
}

constexpr auto initial = pattern(0x10);
constexpr auto updated = pattern(0x80);

headless sync_device() {
    auto request = headless_request();
    request.validation = abi_u32(KHAOZ_GPU_VALIDATION_SYNC);
    return headless{request};
}

// Each read dispatches a shader copy of the uniform, so it sees the segment its frame binds.
class uniform_reader {
  public:
    explicit uniform_reader(uint32_t reads) : reads_(reads) {
        const khaoz_gpu_buffer_desc staging{sizeof(staging), KHAOZ_GPU_DESCRIPTOR_VERSION,
                                            reads * static_cast<uint32_t>(sizeof(contents)),
                                            abi_u32(KHAOZ_GPU_BUFFER_STAGING)};
        ok(khaoz_gpu_buffer_create(device.id, &staging, &staging_, nullptr));

        constexpr std::array kinds{abi_u32(KHAOZ_GPU_RESOURCE_UNIFORM_BUFFER),
                                   abi_u32(KHAOZ_GPU_RESOURCE_STRUCTURED_BUFFER_READ_WRITE)};
        const std::array buffers{uniform, output_};
        std::array<khaoz_gpu_resource_layout_element, 2> elements{};
        std::array<khaoz_gpu_shader_binding_v2, 2> declared{};
        std::array<khaoz_gpu_resource_binding, 2> bindings{};
        for (uint32_t i = 0; i < kinds.size(); ++i) {
            elements[i] = {sizeof(elements[i]), KHAOZ_GPU_DESCRIPTOR_VERSION, kinds[i],
                           abi_u32(KHAOZ_GPU_SHADER_COMPUTE), 0};
            declared[i] = {sizeof(declared[i]),
                           KHAOZ_GPU_DESCRIPTOR_VERSION,
                           0,
                           i,
                           kinds[i],
                           abi_u32(KHAOZ_GPU_SHADER_COMPUTE),
                           i,
                           abi_u32(KHAOZ_GPU_METAL_NAMESPACE_BUFFER)};
            bindings[i] = {sizeof(bindings[i]), KHAOZ_GPU_DESCRIPTOR_VERSION, buffers[i], 0, sizeof(contents)};
        }
        const khaoz_gpu_resource_layout_desc layout{sizeof(layout), KHAOZ_GPU_DESCRIPTOR_VERSION, elements.data(), 2};
        khaoz_gpu_handle layout_id{};
        ok(khaoz_gpu_resource_layout_create(device.id, &layout, &layout_id, nullptr));
        const khaoz_gpu_resource_set_desc set{sizeof(set), KHAOZ_GPU_DESCRIPTOR_VERSION, layout_id, bindings.data(), 2};
        ok(khaoz_gpu_resource_set_create(device.id, &set, &set_, nullptr));

        const khaoz_gpu_shader_payload stage{sizeof(stage),
                                             KHAOZ_GPU_DESCRIPTOR_VERSION,
                                             abi_u32(KHAOZ_GPU_SHADER_COMPUTE),
                                             abi_u32(KHAOZ_GPU_SHADER_PAYLOAD_SPIRV),
                                             uniform_copy_shader_words.data(),
                                             "main",
                                             sizeof(uniform_copy_shader_words),
                                             4,
                                             0};
        const khaoz_gpu_compute_program_desc program{
            sizeof(program), KHAOZ_GPU_DESCRIPTOR_VERSION, &stage, declared.data(), 2, 1, 1, 1};
        khaoz_gpu_handle program_id{};
        ok(khaoz_gpu_compute_program_create(device.id, &program, &program_id, nullptr));
        const khaoz_gpu_compute_pipeline_desc pipeline{sizeof(pipeline), KHAOZ_GPU_DESCRIPTOR_VERSION, program_id,
                                                       &layout_id, 1};
        ok(khaoz_gpu_compute_pipeline_create(device.id, &pipeline, &pipeline_, nullptr));
    }

    khaoz_gpu_handle record() {
        const auto commands = device.recording();
        ok(khaoz_gpu_commands_set_compute_pipeline(device.id, commands, pipeline_, nullptr));
        ok(khaoz_gpu_commands_set_compute_resource_set(device.id, commands, set_, 0, 0, nullptr));
        const khaoz_gpu_dispatch_desc dispatch{sizeof(dispatch), KHAOZ_GPU_DESCRIPTOR_VERSION, 1, 1, 1};
        ok(khaoz_gpu_commands_dispatch(device.id, commands, &dispatch, nullptr));
        ok(khaoz_gpu_commands_copy_buffer(device.id, commands, output_, 0, staging_,
                                          recorded_++ * static_cast<uint32_t>(sizeof(contents)), sizeof(contents),
                                          nullptr));
        ok(khaoz_gpu_commands_end(device.id, commands, nullptr));
        return commands;
    }

    khaoz_gpu_handle submit_read() {
        const auto commands = record();
        const auto fence = device.fence();
        ok(khaoz_gpu_submit(device.id, commands, &fence, 1, nullptr));
        return fence;
    }

    void next_frame() const { ok(khaoz_gpu_device_frame_boundary(device.id, nullptr)); }

    khaoz_status write(uint32_t offset, std::span<const uint8_t> bytes) const {
        return khaoz_gpu_buffer_update(device.id, uniform, offset, bytes.data(), static_cast<uint32_t>(bytes.size()),
                                       nullptr);
    }

    std::vector<contents> results() const {
        REQUIRE(recorded_ == reads_);
        void* mapped{};
        ok(khaoz_gpu_buffer_map(device.id, staging_, abi_u32(KHAOZ_GPU_MAP_READ), &mapped, nullptr));
        REQUIRE(mapped != nullptr);
        std::vector<contents> values(reads_);
        std::memcpy(values.data(), mapped, reads_ * sizeof(contents));
        ok(khaoz_gpu_buffer_unmap(device.id, staging_, nullptr));
        return values;
    }

    headless device{sync_device()};
    khaoz_gpu_handle uniform{device.buffer(abi_u32(KHAOZ_GPU_BUFFER_UNIFORM))};

  private:
    khaoz_gpu_handle output_{device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE))};
    khaoz_gpu_handle staging_{};
    khaoz_gpu_handle set_{};
    khaoz_gpu_handle pipeline_{};
    uint32_t reads_;
    uint32_t recorded_{};
};

} // namespace

TEST_SUITE("GpuWait") {
    TEST_CASE("DeviceUniformWriteDuringASubmitReachesEveryFrameSegment") {
        const wait_control control;
        uniform_reader scene(1 + frames_in_flight);
        ok(scene.write(0, initial));
        const auto first = scene.record();
        const auto owner = khaoz::vulkan::device_for(scene.device.id);

        control.invoke(command::hold_submit);
        auto submitting = std::async(std::launch::async,
                                     [&] { return khaoz_gpu_submit(scene.device.id, first, nullptr, 0, nullptr); });
        control.invoke(command::await_submit);
        khaoz_status written = KHAOZ_ERROR_INTERNAL;
        // The submit stays held until the writer reaches its gate or returns.
        mutex_test_access::completes_before_contention(
            owner->submission_gate, [&] { written = scene.write(0, updated); },
            [&] { control.invoke(command::release_submit); });
        ok(submitting.get());
        ok(written);

        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            scene.next_frame();
            scene.submit_read();
        }
        const auto seen = scene.results();
        CHECK(seen.front() == initial);
        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            CAPTURE(frame);
            CHECK(seen[1 + frame] == updated);
        }
        scene.device.verify_and_close();
    }

    TEST_CASE("DeviceUniformWritesToBusySegmentsApplyInArrivalOrder") {
        const wait_control control;
        constexpr uint32_t busy_segments = frames_in_flight - 1;
        uniform_reader scene(busy_segments + frames_in_flight);
        ok(scene.write(0, initial));
        const auto oldest = scene.submit_read();
        scene.next_frame();
        scene.submit_read();
        scene.next_frame();

        constexpr auto newer = pattern(0xc0);
        constexpr uint32_t overlap_start = 7;
        constexpr uint32_t older_length = 11;
        ok(scene.write(0, std::span(updated).first(older_length)));
        ok(scene.write(overlap_start, std::span(newer).subspan(overlap_start)));
        // The fixture completes work only inside a blocking wait.
        uint32_t signaled{};
        ok(khaoz_gpu_fence_signaled(scene.device.id, oldest, &signaled, nullptr));
        CHECK(signaled == 0);

        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            scene.submit_read();
            scene.next_frame();
        }
        auto merged = newer;
        std::ranges::copy(std::span(updated).first(overlap_start), merged.begin());
        const auto seen = scene.results();
        for (uint32_t frame = 0; frame < busy_segments; ++frame) {
            CAPTURE(frame);
            CHECK(seen[frame] == initial);
        }
        for (uint32_t frame = 0; frame < frames_in_flight; ++frame) {
            CAPTURE(frame);
            CHECK(seen[busy_segments + frame] == merged);
        }
        scene.device.verify_and_close();
    }
}
