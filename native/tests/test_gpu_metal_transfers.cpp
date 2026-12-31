#include "gpu/metal/api.hpp"
#include "gpu_metal_checkpoint_gate.hpp"
#include "gpu_metal_event_gate.hpp"
#include "gpu_metal_fixture.hpp"

#include <array>
#include <cstring>
#include <future>
#include <objc/objc.h>

extern "C" id objc_initWeak(id*, id);
extern "C" id objc_loadWeakRetained(id*);
extern "C" void objc_destroyWeak(id*);
extern "C" void objc_release(id);

using namespace khaoz::gpu;
using namespace khaoz::gpu::test;
using namespace khaoz::metal;

namespace khaoz::metal {

class texture_setup_test_access {
  public:
    static NS::SharedPtr<MTL::CommandBuffer> pending_commands(const device& adapter) {
        return adapter.setup_.work ? adapter.setup_.work->commands : NS::SharedPtr<MTL::CommandBuffer>{};
    }
};

} // namespace khaoz::metal

namespace {

class weak_texture {
  public:
    explicit weak_texture(MTL::Texture& image) { objc_initWeak(&value_, static_cast<id>(&image)); }
    ~weak_texture() { objc_destroyWeak(&value_); }
    weak_texture(const weak_texture&) = delete;
    weak_texture& operator=(const weak_texture&) = delete;

    bool live() {
        const auto retained = objc_loadWeakRetained(&value_);
        if (retained == nullptr)
            return false;
        objc_release(retained);
        return true;
    }

  private:
    id value_{};
};

constexpr auto read_mode = abi_u32(KHAOZ_GPU_MAP_READ);
constexpr auto write_mode = abi_u32(KHAOZ_GPU_MAP_WRITE);
constexpr auto staging_usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
constexpr auto sampled_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
constexpr uint32_t pixel = 0xff1256c0;

khaoz_gpu_handle image(const metal_fixture& device, uint32_t usage) {
    auto desc = record<khaoz_gpu_texture_desc>();
    desc.width = 3;
    desc.height = 2;
    desc.array_layers = desc.mip_levels = desc.sample_count = 1;
    desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
    desc.usage = usage;
    khaoz_gpu_handle id{};
    ok(khaoz_gpu_texture_create(device.owner, &desc, &id, nullptr));
    return id;
}

khaoz_gpu_texture_region first_texel() {
    auto region = record<khaoz_gpu_texture_region>();
    region.width = region.height = 1;
    return region;
}

std::shared_ptr<completion_signal> observe_setup_completion(MTL::CommandBuffer& commands) {
    auto completed = std::make_shared<completion_signal>();
    commands.addCompletedHandler(^(MTL::CommandBuffer*) {
      completed->signal();
    });
    return completed;
}

void require_setup_completed(device& adapter, MTL::CommandBuffer& commands, const completion_signal& completed) {
    const auto timeout = std::chrono::duration_cast<std::chrono::nanoseconds>(schedule_guard).count();
    const bool gpu_completed = completed.wait(dispatch_time(DISPATCH_TIME_NOW, timeout));
    // Device loss lets teardown skip a stranded setup receipt.
    if (!gpu_completed)
        adapter.route().publish(-1);
    REQUIRE(gpu_completed);
    commands.waitUntilCompleted();
    REQUIRE(commands.status() == MTL::CommandBufferStatusCompleted);
}

uint32_t first_word(const void* data) {
    uint32_t value{};
    std::memcpy(&value, data, sizeof(value));
    return value;
}

} // namespace

TEST_SUITE("GpuMetal") {
    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2177
    TEST_CASE("MetalResolvesMultisampledColorAndPreservesTheSource") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = 3;
        desc.height = 2;
        desc.array_layers = desc.mip_levels = 1;
        desc.sample_count = 4;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);

        khaoz_gpu_handle multisampled{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &multisampled, nullptr));
        const auto resolved = image(device, desc.usage);
        const auto resolved_again = image(device, desc.usage);
        const auto staging = image(device, staging_usage);
        const auto staging_again = image(device, staging_usage);
        auto attachments = record<khaoz_gpu_framebuffer_desc>();
        attachments.colors = &multisampled;
        attachments.color_count = 1;
        khaoz_gpu_handle framebuffer{};
        ok(khaoz_gpu_framebuffer_create(device.owner, &attachments, &framebuffer, nullptr));
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.owner, list, framebuffer, nullptr, nullptr));
        auto clear = record<khaoz_gpu_color_clear_desc>();
        clear.red = clear.alpha = 1;
        ok(khaoz_gpu_commands_clear_color(device.owner, list, &clear, nullptr));

        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_set_framebuffer(device.owner, list, framebuffer, nullptr, nullptr));
        clear.red = 0;
        clear.green = 1;
        ok(khaoz_gpu_commands_clear_color(device.owner, list, &clear, nullptr));

        auto resolve = record<khaoz_gpu_texture_resolve_desc>();
        resolve.source = multisampled;
        resolve.destination = resolved;
        resolve.preserve_source = 1;
        ok(khaoz_gpu_commands_resolve_texture(device.owner, list, &resolve, nullptr));
        auto clears = record<khaoz_gpu_attachment_clear_state>();
        ok(khaoz_gpu_commands_read_attachment_clear_state(device.owner, list, &clears, nullptr));
        CHECK(clears.consumed_batches == 1);
        CHECK(clears.pending_color_mask == 0);
        resolve.destination = resolved_again;
        resolve.preserve_source = 0;
        ok(khaoz_gpu_commands_resolve_texture(device.owner, list, &resolve, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, resolved, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, resolved_again, staging_again, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        for (const auto readback : {staging, staging_again}) {
            khaoz_gpu_texture_mapping mapped{};
            ok(khaoz_gpu_texture_try_map(device.owner, readback, 0, read_mode, &mapped, nullptr));
            REQUIRE(mapped.data != nullptr);
            CHECK(first_word(mapped.data) == 0xff00ff00u);
            ok(khaoz_gpu_texture_unmap(device.owner, readback, nullptr));
        }
    }

    TEST_CASE("MetalStagingTextureWritesAreVisibleWithPackedPitches") {
        const metal_fixture device;
        const auto staging = image(device, staging_usage);
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, staging, &region, &pixel, sizeof(pixel), nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(mapped.row_pitch == 12);
        CHECK(mapped.size_bytes == 24);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalCombinedDepthStagingExposesFivePackedBytesPerTexel") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = 3;
        desc.height = 2;
        desc.array_layers = desc.mip_levels = desc.sample_count = 1;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
        desc.usage = staging_usage;
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &staging, nullptr));
        auto region = first_texel();
        region.x = region.y = 1;
        constexpr std::array<std::byte, 5> payload{std::byte{14}, std::byte{61}, std::byte{28}, std::byte{47},
                                                   std::byte{250}};
        ok(khaoz_gpu_texture_update(device.owner, staging, &region, payload.data(),
                                    static_cast<uint32_t>(payload.size()), nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(mapped.row_pitch == 15);
        CHECK(mapped.size_bytes == 30);
        CHECK(std::memcmp(static_cast<const std::byte*>(mapped.data) + 20, payload.data(), payload.size()) == 0);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalCombinedDepthTransferRefusalIdentifiesThePrivatePlane") {
        const metal_fixture device;
        auto desc = record<khaoz_gpu_texture_desc>();
        desc.width = desc.height = 2;
        desc.array_layers = desc.mip_levels = desc.sample_count = 1;
        desc.format = abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT);
        desc.usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
        khaoz_gpu_handle native{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &native, nullptr));
        desc.usage = staging_usage;
        khaoz_gpu_handle staging{};
        ok(khaoz_gpu_texture_create(device.owner, &desc, &staging, nullptr));

        khaoz_gpu_refusal refusal{};
        khaoz_status status{};
        SUBCASE("Private upload") {
            constexpr std::array<std::byte, 5> payload{};
            const auto region = first_texel();
            status = khaoz_gpu_texture_update(device.owner, native, &region, payload.data(),
                                              static_cast<uint32_t>(payload.size()), &refusal);
        }
        SUBCASE("Staging upload") {
            const auto list = device.list();
            ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
            status = khaoz_gpu_commands_copy_texture(device.owner, list, staging, native, nullptr, &refusal);
        }
        SUBCASE("Private readback") {
            const auto list = device.list();
            ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
            status = khaoz_gpu_commands_copy_texture(device.owner, list, native, staging, nullptr, &refusal);
        }
        CHECK(status == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE));
        CHECK(refusal.subject == native);
        CHECK(refusal.invalid_value == abi_u32(KHAOZ_GPU_FORMAT_D32_FLOAT_S8_UINT));
        CHECK(refusal.required_usage == abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL));
    }

    TEST_CASE("MetalStagingTextureExcludesMapsCopiesAndSubmission") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto fence = device.fence();
        const auto region = first_texel();
        khaoz_gpu_texture_mapping mapped{};
        khaoz_gpu_refusal refusal{};
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);

        CHECK(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED));
        CHECK(refusal.existing_map_mode == write_mode);
        CHECK(refusal.requested_map_mode == read_mode);
        CHECK(refusal.subject == staging);
        CHECK(mapped.data == nullptr);

        CHECK(khaoz_gpu_texture_update(device.owner, staging, &region, &pixel, sizeof(pixel), &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.existing_map_mode == write_mode);
        CHECK(refusal.subject == staging);

        CHECK(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, &refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == staging);
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        CHECK(khaoz_gpu_submit(device.owner, list, &fence, 1, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED));
        CHECK(refusal.subject == staging);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));
    }

    TEST_CASE("MetalFencedTextureMapsDeclineAnOccupiedGateAndResetTarget") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto fence = device.fence();
        const auto candidate = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(candidate->adapter());
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));

        const auto backing = texture_for(device.owner, staging)->readback;
        const auto held = [&] {
            const std::lock_guard lock(candidate->state());
            return candidate->conflicting_work({staging, backing, {0, backing->logical_size}});
        }();
        REQUIRE(held != nullptr);
        auto finished_or_waiting = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*held->completion, finished_or_waiting);

        khaoz_gpu_texture_mapping mapped{};
        auto pending_map = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr);
            dispatch_semaphore_signal(finished_or_waiting);
            return status;
        });
        const auto timeout = std::chrono::duration_cast<std::chrono::nanoseconds>(schedule_guard).count();
        const bool awakened =
            dispatch_semaphore_wait(finished_or_waiting, dispatch_time(DISPATCH_TIME_NOW, timeout)) == 0;
        const bool returned_without_waiting = awakened && !completion_wait_test_access::was_observed(*held->completion);
        if (!returned_without_waiting)
            gate.release();
        const auto map_status = pending_map.get();
        completion_wait_test_access::observe(*held->completion, nullptr);
        dispatch_release(finished_or_waiting);
        REQUIRE(returned_without_waiting);
        ok(map_status);
        REQUIRE(mapped.data == nullptr);
        ok(khaoz_gpu_fence_reset(device.owner, fence, nullptr));
        gate.release();
        device.wait();
        ok(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr));
        CHECK(mapped.data == nullptr);

        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, &fence, 1, nullptr));
        device.wait();
        const auto unarmed = device.fence();
        std::unique_lock state(candidate->state());
        auto attempt = std::async(std::launch::async, [&] {
            return khaoz_gpu_texture_try_map(device.owner, staging, unarmed, read_mode, &mapped, nullptr);
        });
        const bool returned_without_gate = attempt.wait_for(schedule_guard) == std::future_status::ready;
        state.unlock();
        CHECK(returned_without_gate);
        CHECK(attempt.get() == KHAOZ_OK);
        CHECK(mapped.data == nullptr);
        ok(khaoz_gpu_texture_try_map(device.owner, staging, fence, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalTextureWriteMapDoesNotWaitForUnrelatedGpuWork") {
        const metal_fixture device;
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto unrelated = device.buffer(abi_u32(KHAOZ_GPU_BUFFER_STAGING));
        const auto candidate = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(candidate->adapter());
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_update_buffer(device.owner, list, unrelated, 0, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        const auto backing = buffer_for(device.owner, unrelated);
        const auto held = [&] {
            const std::lock_guard lock(candidate->state());
            return candidate->conflicting_work({unrelated, backing, {0, sizeof(pixel)}});
        }();
        REQUIRE(held != nullptr);
        auto finished_or_waiting = dispatch_semaphore_create(0);
        completion_wait_test_access::observe(*held->completion, finished_or_waiting);

        khaoz_gpu_texture_mapping mapped{};
        auto attempt = std::async(std::launch::async, [&] {
            const auto status = khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr);
            dispatch_semaphore_signal(finished_or_waiting);
            return status;
        });
        const auto timeout = std::chrono::duration_cast<std::chrono::nanoseconds>(schedule_guard).count();
        const bool awakened =
            dispatch_semaphore_wait(finished_or_waiting, dispatch_time(DISPATCH_TIME_NOW, timeout)) == 0;
        const bool returned_before_release = awakened && !completion_wait_test_access::was_observed(*held->completion);
        gate.release();
        const auto status = attempt.get();
        completion_wait_test_access::observe(*held->completion, nullptr);
        dispatch_release(finished_or_waiting);
        CHECK(returned_before_release);
        ok(status);
        REQUIRE(mapped.data != nullptr);
        std::memcpy(mapped.data, &pixel, sizeof(pixel));
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalSetupDrainDoesNotWaitForTheStateGateDuringPublication") {
        const metal_fixture device;
        const auto target = image(device, sampled_usage);
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, target, &region, &pixel, sizeof(pixel), nullptr));
        const auto adapter = device_for(device.owner);
        const completion_checkpoint_test_gate publication(adapter->test_checkpoints().before_publication);
        uint32_t completed{1};
        auto attempt = std::async(std::launch::async, [&] {
            return khaoz_gpu_device_wait(device.owner, 1'000'000'000, &completed, nullptr);
        });
        const bool reached_publication = publication.entered();
        std::unique_lock state(adapter->state());
        publication.release();
        const bool returned_without_gate = attempt.wait_for(schedule_guard) == std::future_status::ready;
        state.unlock();
        CHECK(reached_publication);
        CHECK(returned_without_gate);
        ok(attempt.get());
        CHECK(completed == 0);
        device.wait();
    }

    TEST_CASE("MetalHeldTextureCopyProtectsOnlyItsStagingRows") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto candidate = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(candidate->adapter());
        auto copy = record<khaoz_gpu_texture_copy_desc>();
        copy.width = 1;
        copy.height = 2;
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, &copy, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        auto upload = first_texel();
        upload.x = 1;
        upload.height = 2;
        constexpr std::array payload{pixel, 0xe529ab72u};
        CHECK(khaoz_gpu_texture_update(device.owner, staging, &upload, payload.data(), sizeof(payload), nullptr) ==
              KHAOZ_OK);
        upload.x = 0;
        khaoz_gpu_refusal refusal{};
        CHECK(khaoz_gpu_texture_update(device.owner, staging, &upload, payload.data(), sizeof(payload), &refusal) ==
              KHAOZ_ERROR_FAULTED);
        CHECK(refusal.reason == abi_u32(KHAOZ_GPU_REASON_TEXTURE_BUSY));
        CHECK(refusal.subject == staging);
        gate.release();

        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        const auto* bytes = static_cast<const std::byte*>(mapped.data);
        CHECK(first_word(bytes + sizeof(pixel)) == payload[0]);
        CHECK(first_word(bytes + mapped.row_pitch + sizeof(pixel)) == payload[1]);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalSetupRetainsRevokedNativeTextureUntilRetirement") {
        const metal_fixture device;
        const auto target = image(device, sampled_usage);
        const auto adapter = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        shared_event_gate gate(adapter->adapter());
        const auto list = device.list();
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        list_for(device.owner, list)->work->commands->encodeWait(gate.event.get(), 1);
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));

        const auto region = first_texel();
        auto image_handle = texture_for(device.owner, target);
        weak_texture native(*image_handle->image.get());
        const std::weak_ptr<texture> explicit_owner = image_handle;
        image_handle.reset();
        ok(khaoz_gpu_texture_update(device.owner, target, &region, &pixel, sizeof(pixel), nullptr));
        auto setup_commands = texture_setup_test_access::pending_commands(*adapter);
        REQUIRE(setup_commands.get() != nullptr);
        const auto setup_completed = observe_setup_completion(*setup_commands.get());
        ok(khaoz_gpu_resource_destroy(device.owner, target, nullptr));
        CHECK(native.live());
        CHECK_FALSE(explicit_owner.expired());
        uint32_t completed{1};
        ok(khaoz_gpu_device_wait(device.owner, 0, &completed, nullptr));
        CHECK(completed == 0);
        CHECK(native.live());
        CHECK_FALSE(explicit_owner.expired());

        gate.release();
        require_setup_completed(*adapter, *setup_commands.get(), *setup_completed);
        setup_commands.reset();
        device.wait();
        CHECK(explicit_owner.expired());
        CHECK_FALSE(native.live());
    }

    TEST_CASE("MetalSetupOnlyFlushRetiresThePreviousCompletedUpload") {
        const metal_fixture device;
        const auto target = image(device, sampled_usage);
        const auto next = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto adapter = device_for(device.owner);
        const auto pool = NS::TransferPtr(NS::AutoreleasePool::alloc()->init());
        const auto region = first_texel();
        auto image_handle = texture_for(device.owner, target);
        weak_texture native(*image_handle->image.get());
        const std::weak_ptr<texture> explicit_owner = image_handle;
        image_handle.reset();

        ok(khaoz_gpu_texture_update(device.owner, target, &region, &pixel, sizeof(pixel), nullptr));
        auto first_commands = texture_setup_test_access::pending_commands(*adapter);
        REQUIRE(first_commands.get() != nullptr);
        const auto first_completed = observe_setup_completion(*first_commands.get());
        ok(khaoz_gpu_resource_destroy(device.owner, target, nullptr));
        CHECK(native.live());

        khaoz_gpu_texture_mapping mapped{};
        const auto first_map = khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr);
        require_setup_completed(*adapter, *first_commands.get(), *first_completed);
        ok(first_map);
        REQUIRE(mapped.data != nullptr);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        first_commands.reset();

        ok(khaoz_gpu_texture_update(device.owner, next, &region, &pixel, sizeof(pixel), nullptr));
        const auto next_commands = texture_setup_test_access::pending_commands(*adapter);
        REQUIRE(next_commands.get() != nullptr);
        const auto next_map = khaoz_gpu_texture_try_map(device.owner, staging, 0, write_mode, &mapped, nullptr);
        const bool committed = next_commands->status() >= MTL::CommandBufferStatusCommitted;
        if (!committed)
            adapter->route().publish(-1);
        REQUIRE(committed);
        ok(next_map);
        REQUIRE(mapped.data != nullptr);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
        CHECK(explicit_owner.expired());
        CHECK_FALSE(native.live());
    }

    TEST_CASE("MetalAbandonsPendingTextureSetupOnDeviceDisposal") {
        metal_fixture device;
        const auto source = image(device, sampled_usage);
        const std::weak_ptr<texture> retained = texture_for(device.owner, source);
        const auto region = first_texel();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        const auto adapter = device_for(device.owner);
        const auto pending = texture_setup_test_access::pending_commands(*adapter);
        REQUIRE(pending.get() != nullptr);
        ok(khaoz_gpu_resource_destroy(device.owner, source, nullptr));
        CHECK_FALSE(retained.expired());
        ok(khaoz_gpu_device_destroy(device.owner, nullptr));
        device.owner = 0;
        CHECK(retained.expired());
        CHECK(pending->status() == MTL::CommandBufferStatusNotEnqueued);
    }

    TEST_CASE("MetalPendingTextureUploadSurvivesLateResourceRelease") {
        const metal_fixture device;
        const auto source = image(device, sampled_usage);
        const auto staging = image(device, staging_usage);
        const auto list = device.list();
        const auto region = first_texel();
        constexpr uint32_t prior{};
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &prior, sizeof(prior), nullptr));
        device.wait();
        ok(khaoz_gpu_texture_update(device.owner, source, &region, &pixel, sizeof(pixel), nullptr));
        ok(khaoz_gpu_commands_begin(device.owner, list, nullptr));
        ok(khaoz_gpu_commands_copy_texture(device.owner, list, source, staging, nullptr, nullptr));
        ok(khaoz_gpu_commands_end(device.owner, list, nullptr));
        ok(khaoz_gpu_resource_destroy(device.owner, source, nullptr));
        ok(khaoz_gpu_submit(device.owner, list, nullptr, 0, nullptr));
        khaoz_gpu_texture_mapping mapped{};
        ok(khaoz_gpu_texture_try_map(device.owner, staging, 0, read_mode, &mapped, nullptr));
        REQUIRE(mapped.data != nullptr);
        CHECK(first_word(mapped.data) == pixel);
        ok(khaoz_gpu_texture_unmap(device.owner, staging, nullptr));
    }

    TEST_CASE("MetalOneLayerArrayKeepsItsArrayType") {
        const metal_fixture device;
        for (const uint32_t is_array : {0u, 1u}) {
            auto desc = record<khaoz_gpu_texture_desc>();
            desc.width = desc.height = desc.array_layers = desc.mip_levels = desc.sample_count = 1;
            desc.format = abi_u32(KHAOZ_GPU_FORMAT_RGBA8_UNORM);
            desc.usage = sampled_usage;
            desc.is_array = is_array;
            khaoz_gpu_handle id{};
            ok(khaoz_gpu_texture_create(device.owner, &desc, &id, nullptr));
            const auto expected = is_array == 0 ? MTL::TextureType2D : MTL::TextureType2DArray;
            CHECK(texture_for(device.owner, id)->image->textureType() == expected);
        }
    }
}
