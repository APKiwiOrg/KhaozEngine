#include <doctest/doctest.h>

#include "gpu_release_observer.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <string>

using khaoz::gpu::test::release_observer;

namespace {

template <class Handle> Handle handle(uintptr_t value) noexcept { return std::bit_cast<Handle>(value); }

const auto command = handle<VkCommandBuffer>(0x10);
const auto timeline = handle<VkSemaphore>(0x20);
const auto used_buffer = handle<VkBuffer>(0x30);
const auto used_image = handle<VkImage>(0x40);
const auto used_view = handle<VkImageView>(0x50);
const auto set = handle<VkDescriptorSet>(0x60);

void submit(release_observer& releases, uint64_t value) {
    VkCommandBufferSubmitInfo work{};
    work.commandBuffer = command;
    VkSemaphoreSubmitInfo completion{};
    completion.semaphore = timeline;
    completion.value = value;
    releases.submit({&work, 1}, completion);
}

const void* copy(release_observer& releases) {
    releases.use(command, used_buffer, used_image, VK_IMAGE_LAYOUT_GENERAL);
    return used_buffer;
}

void bind(release_observer& releases, VkWriteDescriptorSet write) {
    write.dstSet = set;
    write.descriptorCount = 1;
    releases.describe({&write, 1});
    releases.bind(command, {&set, 1});
}

const void* bind_buffer(release_observer& releases) {
    const VkDescriptorBufferInfo buffer{used_buffer, 0, VK_WHOLE_SIZE};
    VkWriteDescriptorSet write{};
    write.pBufferInfo = &buffer;
    bind(releases, write);
    return used_buffer;
}

const void* bind_image(release_observer& releases) {
    const VkDescriptorImageInfo image{VK_NULL_HANDLE, used_view, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL};
    VkWriteDescriptorSet write{};
    write.pImageInfo = &image;
    bind(releases, write);
    return used_image;
}

const void* attach(release_observer& releases) {
    VkRenderingAttachmentInfo depth{};
    depth.imageView = used_view;
    VkRenderingInfo rendering{};
    rendering.pDepthAttachment = &depth;
    releases.attach(command, rendering);
    return used_image;
}

struct resource_use {
    const char* name;
    const void* (*record)(release_observer&);
};
constexpr std::array uses{resource_use{"copy", copy}, resource_use{"buffer descriptor", bind_buffer},
                          resource_use{"image descriptor", bind_image}, resource_use{"attachment", attach}};

struct wait_outcome {
    const char* name;
    void (*reach)(release_observer&);
    bool early;
};
constexpr std::array outcomes{
    wait_outcome{"before the wait", [](release_observer&) {}, true},
    wait_outcome{"after the wait", [](release_observer& releases) { releases.complete(timeline, 2); }, false},
    wait_outcome{"after a loss", [](release_observer& releases) { releases.lose(timeline); }, false}};

} // namespace

TEST_SUITE("GpuAbi") {
    TEST_CASE("ReleaseObserverFindsAResourceFreedBeforeItsWait") {
        for (const auto& use : uses) {
            for (const auto& outcome : outcomes) {
                CAPTURE(std::string{use.name});
                CAPTURE(std::string{outcome.name});
                release_observer releases;
                releases.view(used_view, used_image);
                releases.begin(command);
                const auto* resource = use.record(releases);
                submit(releases, 2);
                releases.complete(timeline, 1);
                outcome.reach(releases);

                const auto release = releases.destroy(resource);
                CHECK(release.has_value() == outcome.early);
                if (release) {
                    CHECK(release->submission == 2);
                    CHECK(release->completed == 1);
                }
            }
        }
    }
}
