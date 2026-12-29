#pragma once

#include <vulkan/vulkan.h>

#include <algorithm>
#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <span>
#include <utility>

namespace khaoz::gpu::test {

// Layer 1.3.275, which most driver tests load, does not report a resource that is destroyed while in use.
class release_observer {
  public:
    struct early_release {
        uint64_t submission;
        uint64_t completed;
    };

    struct totals {
        uint64_t used;
        uint64_t early;
        uint64_t after_loss;
    };

    void begin(VkCommandBuffer command) { recorded_.erase(command); }

    void allocate_commands(VkCommandPool pool, std::span<const VkCommandBuffer> commands) {
        for (const auto command : commands)
            command_pools_[command] = pool;
    }

    void forget_command(VkCommandBuffer command) {
        command_pools_.erase(command);
        recorded_.erase(command);
    }

    void forget_pool(VkCommandPool pool) {
        std::erase_if(command_pools_, [&](const auto& entry) {
            if (entry.second != pool)
                return false;
            recorded_.erase(entry.first);
            last_use_.erase(entry.first);
            return true;
        });
    }

    template <class... Arguments> void use(VkCommandBuffer command, Arguments... arguments) {
        auto& resources = recorded_[command];
        (note(resources, arguments), ...);
    }

    void bind(VkCommandBuffer command, std::span<const VkDescriptorSet> sets) {
        auto& resources = recorded_[command];
        for (const auto set : sets) {
            note_resource(resources, set);
            for (const auto& [slot, resource] : descriptors_[set])
                note_resource(resources, resource);
        }
    }

    void attach(VkCommandBuffer command, const VkRenderingInfo& rendering) {
        auto& resources = recorded_[command];
        const auto note_attachment = [&](const VkRenderingAttachmentInfo* attachment) {
            if (attachment == nullptr)
                return;
            note_resource(resources, image_of(attachment->imageView));
            note_resource(resources, image_of(attachment->resolveImageView));
        };
        for (const auto& color : std::span{rendering.pColorAttachments, rendering.colorAttachmentCount})
            note_attachment(&color);
        note_attachment(rendering.pDepthAttachment);
        note_attachment(rendering.pStencilAttachment);
    }

    void order(VkCommandBuffer command, const VkDependencyInfo& dependency) {
        auto& resources = recorded_[command];
        for (const auto& barrier : std::span{dependency.pImageMemoryBarriers, dependency.imageMemoryBarrierCount})
            note_resource(resources, barrier.image);
        for (const auto& barrier : std::span{dependency.pBufferMemoryBarriers, dependency.bufferMemoryBarrierCount})
            note_resource(resources, barrier.buffer);
    }

    void view(VkImageView view, VkImage image) { views_[view] = image; }
    void destroy_view(VkImageView view) { views_.erase(view); }

    void allocate(std::span<const VkDescriptorSet> sets) {
        for (const auto set : sets)
            descriptors_.erase(set);
    }

    void describe(std::span<const VkWriteDescriptorSet> writes) {
        for (const auto& write : writes) {
            for (uint32_t i = 0; i < write.descriptorCount; ++i) {
                auto& resource = descriptors_[write.dstSet][{write.dstBinding, write.dstArrayElement + i}];
                resource = nullptr;
                if (write.pBufferInfo != nullptr)
                    resource = write.pBufferInfo[i].buffer;
                else if (write.pImageInfo != nullptr)
                    resource = image_of(write.pImageInfo[i].imageView);
            }
        }
    }

    void submit(std::span<const VkCommandBufferSubmitInfo> commands, const VkSemaphoreSubmitInfo& completion) {
        for (const auto& command : commands) {
            const auto use = std::pair{completion.semaphore, completion.value};
            last_use_[command.commandBuffer] = use;
            if (const auto pool = command_pools_.find(command.commandBuffer); pool != command_pools_.end())
                last_use_[pool->second] = use;
            const auto recorded = recorded_.extract(command.commandBuffer);
            if (recorded.empty())
                continue;
            for (const auto* resource : recorded.mapped())
                last_use_[resource] = use;
        }
    }

    // What the library has seen of a timeline, which can be older than what the device has reached.
    void complete(VkSemaphore timeline, uint64_t value) {
        auto& seen = timelines_[timeline];
        seen.completed = std::max(seen.completed, value);
    }

    void lose(VkSemaphore timeline) { timelines_[timeline].lost = true; }
    void destroy_timeline(VkSemaphore timeline) { timelines_.erase(timeline); }

    std::optional<early_release> destroy(const void* resource) {
        const auto use = last_use_.extract(resource);
        if (use.empty())
            return std::nullopt;
        ++totals_.used;
        const auto& [timeline, value] = use.mapped();
        const auto& seen = timelines_[timeline];
        if (value <= seen.completed)
            return std::nullopt;
        if (seen.lost) {
            ++totals_.after_loss;
            return std::nullopt;
        }
        ++totals_.early;
        return early_release{value, seen.completed};
    }

    const totals& counts() const { return totals_; }

  private:
    using resource_set = std::set<const void*>;
    using descriptor_slot = std::pair<uint32_t, uint32_t>;

    struct timeline_state {
        uint64_t completed{};
        bool lost{};
    };

    static void note_resource(resource_set& resources, const void* resource) {
        if (resource != nullptr)
            resources.insert(resource);
    }
    static void note(resource_set& resources, VkBuffer buffer) { note_resource(resources, buffer); }
    static void note(resource_set& resources, VkImage image) { note_resource(resources, image); }
    template <class Argument> static void note(resource_set&, Argument) {}

    VkImage image_of(VkImageView view) const {
        const auto found = views_.find(view);
        return found == views_.end() ? VK_NULL_HANDLE : found->second;
    }

    std::map<VkCommandBuffer, resource_set> recorded_;
    std::map<VkCommandBuffer, VkCommandPool> command_pools_;
    std::map<VkDescriptorSet, std::map<descriptor_slot, const void*>> descriptors_;
    std::map<VkImageView, VkImage> views_;
    std::map<const void*, std::pair<VkSemaphore, uint64_t>> last_use_;
    std::map<VkSemaphore, timeline_state> timelines_;
    totals totals_{};
};

} // namespace khaoz::gpu::test
