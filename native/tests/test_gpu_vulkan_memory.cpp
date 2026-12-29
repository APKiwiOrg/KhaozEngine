#include "gpu/vulkan/texture.hpp"
#include "gpu_window_driver.hpp"

#include <doctest/doctest.h>

#include <memory>
#include <unordered_map>
#include <vector>

namespace {

using namespace khaoz::gpu::test;

constexpr uint32_t mebibyte = 1024 * 1024;

// A software driver's memory: one large heap with one type, and no wish for dedicated allocations.
struct memory_driver {
    window_driver admission;
    std::unordered_map<uintptr_t, VkDeviceSize> resources;
    std::unordered_map<uintptr_t, VkDeviceSize> allocations;
    size_t allocation_limit{4096};
    uintptr_t token{1000};
    static inline thread_local memory_driver* active{};

    memory_driver() {
        active = this;
        admission.presentation_proc = device_proc;
        admission.presentation_instance_proc = instance_proc;
    }
    ~memory_driver() { active = nullptr; }
    memory_driver(const memory_driver&) = delete;
    memory_driver& operator=(const memory_driver&) = delete;

    VkDeviceSize committed() const {
        VkDeviceSize total{};
        for (const auto& allocation : allocations)
            total += allocation.second;
        return total;
    }

    static VKAPI_ATTR void VKAPI_CALL memory(VkPhysicalDevice adapter, VkPhysicalDeviceMemoryProperties* out) {
        window_driver::memory(adapter, out);
        out->memoryHeaps[0].size = VkDeviceSize{16} * 1024 * mebibyte;
    }

    template <class Handle> static Handle add(std::unordered_map<uintptr_t, VkDeviceSize>& owner, VkDeviceSize size) {
        const auto token = ++active->token;
        owner.emplace(token, size);
        return window_token<Handle>(token);
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_image(VkDevice, const VkImageCreateInfo* desc,
                                                       const VkAllocationCallbacks*, VkImage* out) {
        *out = add<VkImage>(active->resources, VkDeviceSize{desc->extent.width} * desc->extent.height * 4);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_buffer(VkDevice, const VkBufferCreateInfo* desc,
                                                        const VkAllocationCallbacks*, VkBuffer* out) {
        *out = add<VkBuffer>(active->resources, desc->size);
        return VK_SUCCESS;
    }

    static void require(uintptr_t token, VkMemoryRequirements2* out) {
        out->memoryRequirements = {active->resources.at(token), 4096, 1};
    }

    static VKAPI_ATTR void VKAPI_CALL image_requirements(VkDevice, const VkImageMemoryRequirementsInfo2* desc,
                                                         VkMemoryRequirements2* out) {
        require(std::bit_cast<uintptr_t>(desc->image), out);
    }

    static VKAPI_ATTR void VKAPI_CALL buffer_requirements(VkDevice, const VkBufferMemoryRequirementsInfo2* desc,
                                                          VkMemoryRequirements2* out) {
        require(std::bit_cast<uintptr_t>(desc->buffer), out);
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_image(VkDevice, VkImage image, const VkAllocationCallbacks*) {
        active->resources.erase(std::bit_cast<uintptr_t>(image));
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_buffer(VkDevice, VkBuffer buffer, const VkAllocationCallbacks*) {
        active->resources.erase(std::bit_cast<uintptr_t>(buffer));
    }

    static VKAPI_ATTR VkResult VKAPI_CALL allocate(VkDevice, const VkMemoryAllocateInfo* desc,
                                                   const VkAllocationCallbacks*, VkDeviceMemory* out) {
        if (active->allocations.size() >= active->allocation_limit)
            return VK_ERROR_TOO_MANY_OBJECTS;
        *out = add<VkDeviceMemory>(active->allocations, desc->allocationSize);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL release(VkDevice, VkDeviceMemory memory, const VkAllocationCallbacks*) {
        active->allocations.erase(std::bit_cast<uintptr_t>(memory));
    }

    static VKAPI_ATTR VkResult VKAPI_CALL bind_image(VkDevice, VkImage, VkDeviceMemory, VkDeviceSize) {
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL bind_buffer(VkDevice, VkBuffer, VkDeviceMemory, VkDeviceSize) {
        return VK_SUCCESS;
    }

    static VKAPI_ATTR VkResult VKAPI_CALL create_view(VkDevice, const VkImageViewCreateInfo*,
                                                      const VkAllocationCallbacks*, VkImageView* out) {
        *out = window_token<VkImageView>(++active->token);
        return VK_SUCCESS;
    }

    static VKAPI_ATTR void VKAPI_CALL destroy_view(VkDevice, VkImageView, const VkAllocationCallbacks*) {}

    static PFN_vkVoidFunction device_proc(std::string_view name) {
        static const std::unordered_map<std::string_view, PFN_vkVoidFunction> commands{
            {"vkCreateImage", window_driver::command(create_image)},
            {"vkDestroyImage", window_driver::command(destroy_image)},
            {"vkGetImageMemoryRequirements2", window_driver::command(image_requirements)},
            {"vkBindImageMemory", window_driver::command(bind_image)},
            {"vkCreateImageView", window_driver::command(create_view)},
            {"vkDestroyImageView", window_driver::command(destroy_view)},
            {"vkCreateBuffer", window_driver::command(create_buffer)},
            {"vkDestroyBuffer", window_driver::command(destroy_buffer)},
            {"vkGetBufferMemoryRequirements2", window_driver::command(buffer_requirements)},
            {"vkBindBufferMemory", window_driver::command(bind_buffer)},
            {"vkAllocateMemory", window_driver::command(allocate)},
            {"vkFreeMemory", window_driver::command(release)},
        };
        const auto found = commands.find(name);
        return found != commands.end() ? found->second : nullptr;
    }

    static PFN_vkVoidFunction instance_proc(std::string_view name) {
        return name == "vkGetPhysicalDeviceMemoryProperties" ? window_driver::command(memory) : nullptr;
    }
};

struct memory_device {
    memory_driver driver;
    device owner{3};

    memory_device() { owner.open(window_driver::request(), window_driver::lease(), window_driver::loader); }

    khaoz_gpu_device_memory report() {
        auto result = owner.memory()->read();
        owner.read_native_memory(0, result);
        return result;
    }

    std::unique_ptr<texture> create(uint32_t width, uint32_t height, uint32_t usage) const {
        return std::make_unique<texture>(owner, khaoz_gpu_texture_desc{.size = sizeof(khaoz_gpu_texture_desc),
                                                                       .version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                                                                       .width = width,
                                                                       .height = height,
                                                                       .mip_levels = 1,
                                                                       .array_layers = 1,
                                                                       .format = KHAOZ_GPU_FORMAT_RGBA8_UNORM,
                                                                       .usage = usage,
                                                                       .sample_count = 1,
                                                                       .is_array = 0});
    }
    std::unique_ptr<texture> neighbour() const { return create(512, 512, KHAOZ_GPU_TEXTURE_SAMPLED); }
    std::unique_ptr<texture> target() const { return create(1024, 512, KHAOZ_GPU_TEXTURE_RENDER_TARGET); }
};

} // namespace

TEST_SUITE("GpuVulkanMemory") {
    TEST_CASE("ReplacedTargetsKeepAnIdleDeviceAtTheSameDriverMemory") {
        memory_device gpu;
        const auto lasting = gpu.neighbour();
        auto replaced = gpu.neighbour();
        VkDeviceSize idle_bytes{};
        size_t idle_allocations{};
        for (size_t cycle = 0; cycle < 3; ++cycle) {
            std::vector<std::unique_ptr<texture>> targets;
            // A small texture that lives on is replaced at another moment of each cycle.
            for (size_t index = 0; index < 48; ++index) {
                if (index == cycle * 15)
                    replaced = gpu.neighbour();
                targets.push_back(gpu.target());
            }
            const auto held_bytes = gpu.driver.committed();
            const auto held_allocations = gpu.driver.allocations.size();
            CHECK(gpu.report().live_allocation_count == held_allocations);
            targets.clear();
            const auto bytes = gpu.driver.committed();
            const auto allocations = gpu.driver.allocations.size();
            MESSAGE("cycle ", cycle, " held ", held_bytes, " bytes in ", held_allocations, " driver allocations, idle ",
                    bytes, " in ", allocations);
            if (cycle == 0) {
                idle_bytes = bytes;
                idle_allocations = allocations;
            }
            CHECK(bytes == idle_bytes);
            CHECK(allocations == idle_allocations);
            CHECK(gpu.report().live_allocation_count == allocations);
        }
    }

    TEST_CASE("ALargeResourceReturnsItsDriverMemoryBesideASmallNeighbour") {
        const memory_device gpu;
        std::unique_ptr<texture> image;
        std::unique_ptr<buffer> storage;
        SUBCASE("texture") { image = gpu.create(2048, 2048, KHAOZ_GPU_TEXTURE_SAMPLED); }
        SUBCASE("buffer") {
            storage =
                std::make_unique<buffer>(gpu.owner.allocator, gpu.owner.memory(),
                                         buffer_allocation{.size = 16 * mebibyte, .usage = KHAOZ_GPU_BUFFER_VERTEX});
        }
        const auto neighbour = gpu.neighbour();
        const auto held = gpu.driver.committed();
        image.reset();
        storage.reset();
        CHECK(gpu.driver.committed() == held - VkDeviceSize{16} * mebibyte);
    }

    TEST_CASE("ARefusedOwnAllocationUsesTheRoomInABlock") {
        memory_device gpu;
        const auto neighbour = gpu.neighbour();
        gpu.driver.allocation_limit = gpu.driver.allocations.size();
        const auto target = gpu.target();
        CHECK(target->handle != VK_NULL_HANDLE);
        CHECK(gpu.driver.allocations.size() == gpu.driver.allocation_limit);
    }
}
