#include "vulkan_draw.hpp"

#include <algorithm>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <stdexcept>
#include <string_view>

namespace water {
namespace {

// The flag enums of Vulkan are signed.
template <typename... Bits> constexpr VkFlags flags(Bits... bits) { return (static_cast<VkFlags>(bits) | ...); }

constexpr VkFormat color_format = VK_FORMAT_R8G8B8A8_UNORM;
constexpr VkFormat depth_format = VK_FORMAT_D32_SFLOAT_S8_UINT;
constexpr VkFormat trace_format = VK_FORMAT_R32G32B32A32_UINT;
constexpr VkExtent2D extent{side, side};
constexpr VkImageUsageFlags target_usage = flags(VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT, VK_IMAGE_USAGE_SAMPLED_BIT,
                                                 VK_IMAGE_USAGE_TRANSFER_SRC_BIT, VK_IMAGE_USAGE_TRANSFER_DST_BIT);
constexpr VkImageUsageFlags texture_usage = flags(VK_IMAGE_USAGE_SAMPLED_BIT, VK_IMAGE_USAGE_TRANSFER_DST_BIT);
constexpr VkImageAspectFlags depth_stencil = flags(VK_IMAGE_ASPECT_DEPTH_BIT, VK_IMAGE_ASPECT_STENCIL_BIT);

// Two triangles of the quad, as the engine's index buffer has them.
constexpr std::array<uint32_t, 6> quad_indices{0, 2, 1, 1, 2, 3};

template <typename T> T make(VkStructureType type) {
    T value{};
    value.sType = type;
    return value;
}

void check(VkResult result, const char* call) {
    if (result != VK_SUCCESS)
        throw std::runtime_error(std::string{call} + " gave " + std::to_string(result));
}

template <typename T> std::span<const std::byte> bytes_of(const T& values) { return std::as_bytes(std::span{values}); }

struct buffer {
    VkBuffer handle{};
    VkDeviceMemory memory{};
    void* data{};
};

struct image {
    VkImage handle{};
    VkDeviceMemory memory{};
    VkImageView view{};
    VkImageAspectFlags aspects{};
};

struct layouts {
    VkImageLayout from;
    VkImageLayout to;
};

struct addressing {
    VkSamplerAddressMode u;
    VkSamplerAddressMode v_and_w;
};

struct image_request {
    VkFormat format;
    VkExtent2D size;
    VkImageUsageFlags usage;
    VkImageAspectFlags aspects;
    VkImageViewType shape{VK_IMAGE_VIEW_TYPE_2D};
};

enum class descriptor : uint8_t { texture, sampler, uniform };

// Set 0 of the water program.
constexpr std::array descriptors{descriptor::texture, descriptor::sampler, descriptor::texture, descriptor::sampler,
                                 descriptor::texture, descriptor::sampler, descriptor::uniform, descriptor::uniform,
                                 descriptor::texture, descriptor::sampler, descriptor::texture, descriptor::sampler,
                                 descriptor::texture, descriptor::sampler, descriptor::uniform, descriptor::texture,
                                 descriptor::sampler};

VkDescriptorType type_of(descriptor kind) {
    switch (kind) {
    case descriptor::texture:
        return VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE;
    case descriptor::sampler:
        return VK_DESCRIPTOR_TYPE_SAMPLER;
    default:
        return VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
    }
}

} // namespace

struct vulkan_draw::state {
    VkInstance instance{};
    VkPhysicalDevice physical{};
    VkDevice device{};
    VkQueue queue{};
    VkCommandPool commands{};
    VkPhysicalDeviceMemoryProperties memory{};
    uint32_t family{};
    VkDescriptorSetLayout set_layout{};
    VkPipelineLayout layout{};
    VkDescriptorPool pool{};
    VkDescriptorSet set{};
    VkShaderModule vertex{};
    std::vector<VkSampler> samplers;
    std::vector<buffer> buffers;
    std::vector<image> images;
    buffer vertices;
    buffer indices;
    buffer opaque;
    buffer depth;

    ~state() {
        if (device != nullptr) {
            vkDeviceWaitIdle(device);
            for (const auto& item : images)
                destroy(item);
            for (const auto& item : buffers)
                destroy(item);
            for (const auto sampler : samplers)
                vkDestroySampler(device, sampler, nullptr);
            vkDestroyShaderModule(device, vertex, nullptr);
            vkDestroyDescriptorPool(device, pool, nullptr);
            vkDestroyPipelineLayout(device, layout, nullptr);
            vkDestroyDescriptorSetLayout(device, set_layout, nullptr);
            vkDestroyCommandPool(device, commands, nullptr);
            vkDestroyDevice(device, nullptr);
        }
        if (instance != nullptr)
            vkDestroyInstance(instance, nullptr);
    }

    void destroy(const buffer& item) const {
        vkDestroyBuffer(device, item.handle, nullptr);
        vkFreeMemory(device, item.memory, nullptr);
    }

    void destroy(const image& item) const {
        vkDestroyImageView(device, item.view, nullptr);
        vkDestroyImage(device, item.handle, nullptr);
        vkFreeMemory(device, item.memory, nullptr);
    }

    void open_instance() {
        check(volkInitialize(), "volkInitialize");
        uint32_t count = 0;
        check(vkEnumerateInstanceExtensionProperties(nullptr, &count, nullptr),
              "vkEnumerateInstanceExtensionProperties");
        std::vector<VkExtensionProperties> offered(count);
        check(vkEnumerateInstanceExtensionProperties(nullptr, &count, offered.data()),
              "vkEnumerateInstanceExtensionProperties");
        const bool portable = std::ranges::any_of(offered, [](const auto& item) {
            return std::string_view{item.extensionName} == VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME;
        });
        const char* const extension = VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME;
        auto application = make<VkApplicationInfo>(VK_STRUCTURE_TYPE_APPLICATION_INFO);
        application.apiVersion = VK_API_VERSION_1_3;
        auto create = make<VkInstanceCreateInfo>(VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO);
        create.pApplicationInfo = &application;
        if (portable) {
            create.flags = VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR;
            create.enabledExtensionCount = 1;
            create.ppEnabledExtensionNames = &extension;
        }
        check(vkCreateInstance(&create, nullptr, &instance), "vkCreateInstance");
        volkLoadInstance(instance);
    }

    void open_device() {
        uint32_t count = 0;
        check(vkEnumeratePhysicalDevices(instance, &count, nullptr), "vkEnumeratePhysicalDevices");
        std::vector<VkPhysicalDevice> devices(count);
        check(vkEnumeratePhysicalDevices(instance, &count, devices.data()), "vkEnumeratePhysicalDevices");
        if (devices.empty())
            throw std::runtime_error("There is no Vulkan device");
        physical = devices.front();
        for (const auto candidate : devices) {
            VkPhysicalDeviceProperties properties{};
            vkGetPhysicalDeviceProperties(candidate, &properties);
            if (std::string_view{properties.deviceName}.starts_with("llvmpipe"))
                physical = candidate;
        }
        VkPhysicalDeviceDriverProperties driver{
            VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_DRIVER_PROPERTIES, nullptr, VK_DRIVER_ID_MESA_LLVMPIPE, {}, {}, {}};
        auto properties = make<VkPhysicalDeviceProperties2>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
        properties.pNext = &driver;
        vkGetPhysicalDeviceProperties2(physical, &properties);
        std::printf("device %s, %s, %s, driver version %u\n", properties.properties.deviceName, driver.driverName,
                    driver.driverInfo, properties.properties.driverVersion);
        vkGetPhysicalDeviceMemoryProperties(physical, &memory);

        vkGetPhysicalDeviceQueueFamilyProperties(physical, &count, nullptr);
        std::vector<VkQueueFamilyProperties> families(count);
        vkGetPhysicalDeviceQueueFamilyProperties(physical, &count, families.data());
        const auto graphics = std::ranges::find_if(
            families, [](const auto& item) { return (item.queueFlags & VK_QUEUE_GRAPHICS_BIT) != 0; });
        if (graphics == families.end())
            throw std::runtime_error("The Vulkan device has no graphics queue");
        family = static_cast<uint32_t>(graphics - families.begin());
        create_device();
    }

    // The features are the ones the engine turns on.
    void create_device() {
        VkPhysicalDeviceFeatures available{};
        vkGetPhysicalDeviceFeatures(physical, &available);
        VkPhysicalDeviceFeatures enabled{};
        enabled.samplerAnisotropy = available.samplerAnisotropy;
        enabled.imageCubeArray = available.imageCubeArray;
        enabled.depthClamp = available.depthClamp;
        enabled.fillModeNonSolid = available.fillModeNonSolid;
        enabled.independentBlend = available.independentBlend;
        enabled.shaderStorageImageExtendedFormats = available.shaderStorageImageExtendedFormats;
        enabled.shaderStorageImageReadWithoutFormat = available.shaderStorageImageReadWithoutFormat;
        enabled.shaderStorageImageWriteWithoutFormat = available.shaderStorageImageWriteWithoutFormat;
        enabled.fragmentStoresAndAtomics = available.fragmentStoresAndAtomics;
        enabled.vertexPipelineStoresAndAtomics = available.vertexPipelineStoresAndAtomics;
        auto features13 = make<VkPhysicalDeviceVulkan13Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES);
        features13.synchronization2 = VK_TRUE;
        features13.dynamicRendering = VK_TRUE;
        auto features12 = make<VkPhysicalDeviceVulkan12Features>(VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES);
        features12.timelineSemaphore = VK_TRUE;
        features12.pNext = &features13;

        uint32_t count = 0;
        check(vkEnumerateDeviceExtensionProperties(physical, nullptr, &count, nullptr),
              "vkEnumerateDeviceExtensionProperties");
        std::vector<VkExtensionProperties> offered(count);
        check(vkEnumerateDeviceExtensionProperties(physical, nullptr, &count, offered.data()),
              "vkEnumerateDeviceExtensionProperties");
        const char* const subset = "VK_KHR_portability_subset";
        const bool portable = std::ranges::any_of(
            offered, [&](const auto& item) { return std::string_view{item.extensionName} == subset; });

        constexpr float priority = 1;
        auto queues = make<VkDeviceQueueCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO);
        queues.queueFamilyIndex = family;
        queues.queueCount = 1;
        queues.pQueuePriorities = &priority;
        auto create = make<VkDeviceCreateInfo>(VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO);
        create.pNext = &features12;
        create.queueCreateInfoCount = 1;
        create.pQueueCreateInfos = &queues;
        create.pEnabledFeatures = &enabled;
        create.enabledExtensionCount = portable ? 1 : 0;
        create.ppEnabledExtensionNames = &subset;
        check(vkCreateDevice(physical, &create, nullptr, &device), "vkCreateDevice");
        volkLoadDevice(device);
        vkGetDeviceQueue(device, family, 0, &queue);

        auto pool_info = make<VkCommandPoolCreateInfo>(VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO);
        pool_info.queueFamilyIndex = family;
        check(vkCreateCommandPool(device, &pool_info, nullptr, &commands), "vkCreateCommandPool");
    }

    [[nodiscard]] VkDeviceMemory allocate(const VkMemoryRequirements& needs, VkMemoryPropertyFlags wanted) const {
        for (uint32_t i = 0; i < memory.memoryTypeCount; ++i) {
            if ((needs.memoryTypeBits & (1U << i)) == 0 || (memory.memoryTypes[i].propertyFlags & wanted) != wanted)
                continue;
            auto request = make<VkMemoryAllocateInfo>(VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO);
            request.allocationSize = needs.size;
            request.memoryTypeIndex = i;
            VkDeviceMemory block{};
            check(vkAllocateMemory(device, &request, nullptr, &block), "vkAllocateMemory");
            return block;
        }
        throw std::runtime_error("No memory type fits");
    }

    [[nodiscard]] buffer create_buffer(VkBufferUsageFlags usage, std::span<const std::byte> data,
                                       std::size_t size = 0) const {
        buffer result;
        auto create = make<VkBufferCreateInfo>(VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO);
        create.size = std::max(size, data.size());
        create.usage = usage;
        check(vkCreateBuffer(device, &create, nullptr, &result.handle), "vkCreateBuffer");
        VkMemoryRequirements needs{};
        vkGetBufferMemoryRequirements(device, result.handle, &needs);
        result.memory =
            allocate(needs, flags(VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT, VK_MEMORY_PROPERTY_HOST_COHERENT_BIT));
        check(vkBindBufferMemory(device, result.handle, result.memory, 0), "vkBindBufferMemory");
        check(vkMapMemory(device, result.memory, 0, VK_WHOLE_SIZE, 0, &result.data), "vkMapMemory");
        if (!data.empty())
            std::memcpy(result.data, data.data(), data.size());
        return result;
    }

    buffer keep_buffer(VkBufferUsageFlags usage, std::span<const std::byte> data) {
        buffers.push_back(create_buffer(usage, data));
        return buffers.back();
    }

    [[nodiscard]] image create_image(const image_request& request) const {
        image result;
        result.aspects = request.aspects;
        const VkImageCreateInfo create{VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
                                       nullptr,
                                       0,
                                       VK_IMAGE_TYPE_2D,
                                       request.format,
                                       {request.size.width, request.size.height, 1},
                                       1,
                                       1,
                                       VK_SAMPLE_COUNT_1_BIT,
                                       VK_IMAGE_TILING_OPTIMAL,
                                       request.usage,
                                       VK_SHARING_MODE_EXCLUSIVE,
                                       0,
                                       nullptr,
                                       VK_IMAGE_LAYOUT_UNDEFINED};
        check(vkCreateImage(device, &create, nullptr, &result.handle), "vkCreateImage");
        VkMemoryRequirements needs{};
        vkGetImageMemoryRequirements(device, result.handle, &needs);
        result.memory = allocate(needs, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT);
        check(vkBindImageMemory(device, result.handle, result.memory, 0), "vkBindImageMemory");
        auto view = make<VkImageViewCreateInfo>(VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO);
        view.image = result.handle;
        view.viewType = request.shape;
        view.format = request.format;
        view.subresourceRange = {request.aspects, 0, 1, 0, 1};
        check(vkCreateImageView(device, &view, nullptr, &result.view), "vkCreateImageView");
        return result;
    }

    template <typename Record> void submit(const Record& record) const {
        auto request = make<VkCommandBufferAllocateInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO);
        request.commandPool = commands;
        request.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
        request.commandBufferCount = 1;
        VkCommandBuffer list{};
        check(vkAllocateCommandBuffers(device, &request, &list), "vkAllocateCommandBuffers");
        auto begin = make<VkCommandBufferBeginInfo>(VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO);
        begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        check(vkBeginCommandBuffer(list, &begin), "vkBeginCommandBuffer");
        record(list);
        check(vkEndCommandBuffer(list), "vkEndCommandBuffer");
        auto work = make<VkSubmitInfo>(VK_STRUCTURE_TYPE_SUBMIT_INFO);
        work.commandBufferCount = 1;
        work.pCommandBuffers = &list;
        check(vkQueueSubmit(queue, 1, &work, VK_NULL_HANDLE), "vkQueueSubmit");
        check(vkQueueWaitIdle(queue), "vkQueueWaitIdle");
        vkFreeCommandBuffers(device, commands, 1, &list);
    }

    static void move(VkCommandBuffer list, const image& target, layouts change) {
        auto barrier = make<VkImageMemoryBarrier2>(VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2);
        barrier.srcStageMask = barrier.dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT;
        barrier.srcAccessMask = VK_ACCESS_2_MEMORY_WRITE_BIT;
        barrier.dstAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT;
        barrier.oldLayout = change.from;
        barrier.newLayout = change.to;
        barrier.srcQueueFamilyIndex = barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        barrier.image = target.handle;
        barrier.subresourceRange = {target.aspects, 0, 1, 0, 1};
        auto dependency = make<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
        dependency.imageMemoryBarrierCount = 1;
        dependency.pImageMemoryBarriers = &barrier;
        vkCmdPipelineBarrier2(list, &dependency);
    }

    static VkBufferImageCopy whole(VkImageAspectFlags aspect, VkExtent2D size) {
        VkBufferImageCopy copy{};
        copy.imageSubresource = {aspect, 0, 0, 1};
        copy.imageExtent = {size.width, size.height, 1};
        return copy;
    }

    static void fill(VkCommandBuffer list, const image& target, const buffer& source, VkImageAspectFlags aspect,
                     VkExtent2D size, VkImageLayout next) {
        move(list, target, {VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL});
        const auto copy = whole(aspect, size);
        vkCmdCopyBufferToImage(list, source.handle, target.handle, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);
        move(list, target, {VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, next});
    }

    VkImageView texture(VkFormat format, VkExtent2D size, std::span<const std::byte> texels,
                        VkImageViewType shape = VK_IMAGE_VIEW_TYPE_2D) {
        images.push_back(create_image({format, size, texture_usage, VK_IMAGE_ASPECT_COLOR_BIT, shape}));
        const auto target = images.back();
        const auto source = keep_buffer(VK_BUFFER_USAGE_TRANSFER_SRC_BIT, texels);
        submit([&](VkCommandBuffer list) {
            fill(list, target, source, VK_IMAGE_ASPECT_COLOR_BIT, size, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL);
        });
        return target.view;
    }

    VkSampler sampler(VkFilter filter, addressing address) {
        auto create = make<VkSamplerCreateInfo>(VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO);
        create.minFilter = create.magFilter = filter;
        create.mipmapMode =
            filter == VK_FILTER_NEAREST ? VK_SAMPLER_MIPMAP_MODE_NEAREST : VK_SAMPLER_MIPMAP_MODE_LINEAR;
        create.addressModeU = address.u;
        create.addressModeV = create.addressModeW = address.v_and_w;
        create.maxAnisotropy = 1;
        create.maxLod = VK_LOD_CLAMP_NONE;
        VkSampler result{};
        check(vkCreateSampler(device, &create, nullptr, &result), "vkCreateSampler");
        samplers.push_back(result);
        return result;
    }

    VkShaderModule module(std::span<const std::byte> code) const {
        std::vector<uint32_t> words(code.size() / sizeof(uint32_t));
        std::memcpy(words.data(), code.data(), words.size() * sizeof(uint32_t));
        auto create = make<VkShaderModuleCreateInfo>(VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO);
        create.codeSize = code.size();
        create.pCode = words.data();
        VkShaderModule result{};
        check(vkCreateShaderModule(device, &create, nullptr, &result), "vkCreateShaderModule");
        return result;
    }

    void create_layouts() {
        std::vector<VkDescriptorSetLayoutBinding> bindings;
        for (const auto kind : descriptors) {
            const auto slot = static_cast<uint32_t>(bindings.size());
            bindings.push_back(
                {slot, type_of(kind), 1, flags(VK_SHADER_STAGE_VERTEX_BIT, VK_SHADER_STAGE_FRAGMENT_BIT), nullptr});
        }
        auto create = make<VkDescriptorSetLayoutCreateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO);
        create.bindingCount = static_cast<uint32_t>(bindings.size());
        create.pBindings = bindings.data();
        check(vkCreateDescriptorSetLayout(device, &create, nullptr, &set_layout), "vkCreateDescriptorSetLayout");
        auto sets = make<VkPipelineLayoutCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO);
        sets.setLayoutCount = 1;
        sets.pSetLayouts = &set_layout;
        check(vkCreatePipelineLayout(device, &sets, nullptr, &layout), "vkCreatePipelineLayout");

        constexpr std::array sizes{VkDescriptorPoolSize{VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE, 8},
                                   VkDescriptorPoolSize{VK_DESCRIPTOR_TYPE_SAMPLER, 8},
                                   VkDescriptorPoolSize{VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC, 3}};
        auto pool_info = make<VkDescriptorPoolCreateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO);
        pool_info.maxSets = 1;
        pool_info.poolSizeCount = static_cast<uint32_t>(sizes.size());
        pool_info.pPoolSizes = sizes.data();
        check(vkCreateDescriptorPool(device, &pool_info, nullptr, &pool), "vkCreateDescriptorPool");
        auto request = make<VkDescriptorSetAllocateInfo>(VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO);
        request.descriptorPool = pool;
        request.descriptorSetCount = 1;
        request.pSetLayouts = &set_layout;
        check(vkAllocateDescriptorSets(device, &request, &set), "vkAllocateDescriptorSets");
    }

    void bind(const draw_inputs& inputs) {
        constexpr auto clamp = VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
        constexpr auto wrap = VK_SAMPLER_ADDRESS_MODE_REPEAT;
        constexpr std::array<uint16_t, 4> no_half{};
        constexpr std::array<uint8_t, 4> no_color{};
        constexpr std::array<float, 1> no_shadow{};
        const std::vector<uint16_t> no_sky(std::size_t{192} * 108 * 4);
        constexpr VkExtent2D one{1, 1};
        std::array<VkImageView, descriptors.size()> views{};
        views[0] = texture(VK_FORMAT_R16G16B16A16_SFLOAT, one, bytes_of(no_half));
        views[2] = texture(VK_FORMAT_R16G16B16A16_SFLOAT, one, bytes_of(no_half), VK_IMAGE_VIEW_TYPE_2D_ARRAY);
        views[4] = texture(VK_FORMAT_R32_SFLOAT, extent, inputs.scene_depth);
        views[8] = texture(VK_FORMAT_R16G16B16A16_SFLOAT, {192, 108}, bytes_of(no_sky));
        views[10] = texture(VK_FORMAT_R32_SFLOAT, {64, 2}, inputs.field);
        views[12] = texture(VK_FORMAT_R32_SFLOAT, one, bytes_of(no_shadow));
        views[15] = texture(VK_FORMAT_R8G8B8A8_UNORM, one, bytes_of(no_color));
        std::array<VkSampler, descriptors.size()> chosen{};
        chosen[1] = sampler(VK_FILTER_LINEAR, {clamp, clamp});
        chosen[3] = sampler(VK_FILTER_LINEAR, {wrap, wrap});
        chosen[5] = chosen[11] = sampler(VK_FILTER_NEAREST, {wrap, wrap});
        chosen[9] = sampler(VK_FILTER_LINEAR, {wrap, clamp});
        chosen[13] = chosen[16] = sampler(VK_FILTER_NEAREST, {clamp, clamp});
        const auto uniform = [&](std::span<const std::byte> data) {
            return VkDescriptorBufferInfo{keep_buffer(VK_BUFFER_USAGE_UNIFORM_BUFFER_BIT, data).handle, 0, data.size()};
        };
        std::array<VkDescriptorBufferInfo, descriptors.size()> blocks{};
        blocks[6] = uniform(inputs.constants);
        blocks[7] = uniform(inputs.atmosphere);
        blocks[14] = uniform(inputs.frame);

        std::array<VkDescriptorImageInfo, descriptors.size()> resources{};
        std::array<VkWriteDescriptorSet, descriptors.size()> writes{};
        for (std::size_t slot = 0; slot < descriptors.size(); ++slot) {
            resources[slot] = {chosen[slot], views[slot], VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL};
            writes[slot] = make<VkWriteDescriptorSet>(VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET);
            writes[slot].dstSet = set;
            writes[slot].dstBinding = static_cast<uint32_t>(slot);
            writes[slot].descriptorCount = 1;
            writes[slot].descriptorType = type_of(descriptors[slot]);
            writes[slot].pImageInfo = &resources[slot];
            writes[slot].pBufferInfo = &blocks[slot];
        }
        vkUpdateDescriptorSets(device, static_cast<uint32_t>(writes.size()), writes.data(), 0, nullptr);
    }

    [[nodiscard]] VkPipeline pipeline(VkShaderModule code, const fragment& shader) const {
        const VkSpecializationMapEntry entry{0, 0, sizeof(uint32_t)};
        const VkSpecializationInfo special{1, &entry, sizeof(uint32_t), &shader.which};
        const auto stage = [](VkShaderStageFlagBits kind, VkShaderModule source,
                              const VkSpecializationInfo* constants) {
            return VkPipelineShaderStageCreateInfo{
                VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO, nullptr, 0, kind, source, "main", constants};
        };
        const std::array stages{stage(VK_SHADER_STAGE_VERTEX_BIT, vertex, nullptr),
                                stage(VK_SHADER_STAGE_FRAGMENT_BIT, code, shader.traces == 1 ? &special : nullptr)};

        const VkVertexInputBindingDescription stream{0, 3 * sizeof(float), VK_VERTEX_INPUT_RATE_VERTEX};
        const VkVertexInputAttributeDescription position{0, 0, VK_FORMAT_R32G32B32_SFLOAT, 0};
        auto input =
            make<VkPipelineVertexInputStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO);
        input.vertexBindingDescriptionCount = input.vertexAttributeDescriptionCount = 1;
        input.pVertexBindingDescriptions = &stream;
        input.pVertexAttributeDescriptions = &position;
        auto assembly =
            make<VkPipelineInputAssemblyStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO);
        assembly.topology = VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST;
        auto viewport = make<VkPipelineViewportStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO);
        viewport.viewportCount = viewport.scissorCount = 1;
        auto raster =
            make<VkPipelineRasterizationStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO);
        raster.polygonMode = VK_POLYGON_MODE_FILL;
        raster.cullMode = VK_CULL_MODE_NONE;
        raster.frontFace = VK_FRONT_FACE_CLOCKWISE;
        raster.lineWidth = 1;
        const VkPipelineMultisampleStateCreateInfo samples{VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
                                                           nullptr,
                                                           0,
                                                           VK_SAMPLE_COUNT_1_BIT,
                                                           VK_FALSE,
                                                           0,
                                                           nullptr,
                                                           VK_FALSE,
                                                           VK_FALSE};
        auto depth_test =
            make<VkPipelineDepthStencilStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO);
        depth_test.depthTestEnable = VK_TRUE;
        depth_test.depthCompareOp = VK_COMPARE_OP_LESS;

        constexpr VkColorComponentFlags all = flags(VK_COLOR_COMPONENT_R_BIT, VK_COLOR_COMPONENT_G_BIT,
                                                    VK_COLOR_COMPONENT_B_BIT, VK_COLOR_COMPONENT_A_BIT);
        VkPipelineColorBlendAttachmentState written{};
        written.colorWriteMask = all;
        VkPipelineColorBlendAttachmentState blended{};
        blended.blendEnable = VK_TRUE;
        blended.srcColorBlendFactor = blended.srcAlphaBlendFactor = VK_BLEND_FACTOR_SRC_ALPHA;
        blended.dstColorBlendFactor = blended.dstAlphaBlendFactor = VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA;
        blended.colorBlendOp = blended.alphaBlendOp = VK_BLEND_OP_ADD;
        blended.colorWriteMask = all;
        std::vector<VkPipelineColorBlendAttachmentState> blends(1 + shader.traces, written);
        blends.front() = blended;
        auto blend =
            make<VkPipelineColorBlendStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO);
        blend.attachmentCount = static_cast<uint32_t>(blends.size());
        blend.pAttachments = blends.data();
        constexpr std::array dynamic_states{VK_DYNAMIC_STATE_VIEWPORT, VK_DYNAMIC_STATE_SCISSOR};
        auto dynamic = make<VkPipelineDynamicStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO);
        dynamic.dynamicStateCount = static_cast<uint32_t>(dynamic_states.size());
        dynamic.pDynamicStates = dynamic_states.data();
        std::vector<VkFormat> formats(1 + shader.traces, trace_format);
        formats.front() = color_format;
        auto targets = make<VkPipelineRenderingCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO);
        targets.colorAttachmentCount = static_cast<uint32_t>(formats.size());
        targets.pColorAttachmentFormats = formats.data();
        targets.depthAttachmentFormat = targets.stencilAttachmentFormat = depth_format;

        auto create = make<VkGraphicsPipelineCreateInfo>(VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO);
        create.pNext = &targets;
        create.stageCount = static_cast<uint32_t>(stages.size());
        create.pStages = stages.data();
        create.pVertexInputState = &input;
        create.pInputAssemblyState = &assembly;
        create.pViewportState = &viewport;
        create.pRasterizationState = &raster;
        create.pMultisampleState = &samples;
        create.pDepthStencilState = &depth_test;
        create.pColorBlendState = &blend;
        create.pDynamicState = &dynamic;
        create.layout = layout;
        VkPipeline result{};
        check(vkCreateGraphicsPipelines(device, VK_NULL_HANDLE, 1, &create, nullptr, &result),
              "vkCreateGraphicsPipelines");
        return result;
    }

    void record(VkCommandBuffer list, VkPipeline program, std::span<const image> colors, const image& depth_image,
                std::span<const buffer> results) const {
        fill(list, colors.front(), opaque, VK_IMAGE_ASPECT_COLOR_BIT, extent, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
        fill(list, depth_image, depth, VK_IMAGE_ASPECT_DEPTH_BIT, extent,
             VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL);
        std::vector<VkRenderingAttachmentInfo> attachments;
        for (const auto& target : colors) {
            auto item = make<VkRenderingAttachmentInfo>(VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO);
            item.imageView = target.view;
            item.imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
            item.loadOp = attachments.empty() ? VK_ATTACHMENT_LOAD_OP_LOAD : VK_ATTACHMENT_LOAD_OP_CLEAR;
            item.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
            std::ranges::fill(item.clearValue.color.uint32, UINT32_MAX);
            if (!attachments.empty())
                move(list, target, {VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL});
            attachments.push_back(item);
        }
        auto behind = make<VkRenderingAttachmentInfo>(VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO);
        behind.imageView = depth_image.view;
        behind.imageLayout = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
        behind.loadOp = VK_ATTACHMENT_LOAD_OP_LOAD;
        behind.storeOp = VK_ATTACHMENT_STORE_OP_STORE;
        auto rendering = make<VkRenderingInfo>(VK_STRUCTURE_TYPE_RENDERING_INFO);
        rendering.renderArea.extent = extent;
        rendering.layerCount = 1;
        rendering.colorAttachmentCount = static_cast<uint32_t>(attachments.size());
        rendering.pColorAttachments = attachments.data();
        rendering.pDepthAttachment = rendering.pStencilAttachment = &behind;
        vkCmdBeginRendering(list, &rendering);

        constexpr auto length = static_cast<float>(side);
        const VkViewport viewport{0, length, length, -length, 0, 1};
        const VkRect2D scissor{{}, extent};
        constexpr std::array<uint32_t, 3> offsets{};
        constexpr VkDeviceSize start = 0;
        vkCmdSetViewport(list, 0, 1, &viewport);
        vkCmdSetScissor(list, 0, 1, &scissor);
        vkCmdBindPipeline(list, VK_PIPELINE_BIND_POINT_GRAPHICS, program);
        vkCmdBindDescriptorSets(list, VK_PIPELINE_BIND_POINT_GRAPHICS, layout, 0, 1, &set,
                                static_cast<uint32_t>(offsets.size()), offsets.data());
        vkCmdBindVertexBuffers(list, 0, 1, &vertices.handle, &start);
        vkCmdBindIndexBuffer(list, indices.handle, 0, VK_INDEX_TYPE_UINT32);
        vkCmdDrawIndexed(list, static_cast<uint32_t>(quad_indices.size()), 1, 0, 0, 0);
        vkCmdEndRendering(list);

        for (std::size_t i = 0; i < colors.size(); ++i) {
            move(list, colors[i], {VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL});
            const auto copy = whole(VK_IMAGE_ASPECT_COLOR_BIT, extent);
            vkCmdCopyImageToBuffer(list, colors[i].handle, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, results[i].handle, 1,
                                   &copy);
        }
        auto visible = make<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
        visible.srcStageMask = VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT;
        visible.srcAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
        visible.dstStageMask = VK_PIPELINE_STAGE_2_HOST_BIT;
        visible.dstAccessMask = VK_ACCESS_2_HOST_READ_BIT;
        auto dependency = make<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
        dependency.memoryBarrierCount = 1;
        dependency.pMemoryBarriers = &visible;
        vkCmdPipelineBarrier2(list, &dependency);
    }
};

vulkan_draw::vulkan_draw(const draw_inputs& inputs) : state_(std::make_unique<state>()) {
    auto& s = *state_;
    s.open_instance();
    s.open_device();
    s.create_layouts();
    s.bind(inputs);
    s.vertex = s.module(inputs.vertex_shader);
    s.vertices = s.keep_buffer(VK_BUFFER_USAGE_VERTEX_BUFFER_BIT, inputs.vertices);
    s.indices = s.keep_buffer(VK_BUFFER_USAGE_INDEX_BUFFER_BIT, bytes_of(quad_indices));
    s.opaque = s.keep_buffer(VK_BUFFER_USAGE_TRANSFER_SRC_BIT, bytes_of(inputs.opaque));
    s.depth = s.keep_buffer(VK_BUFFER_USAGE_TRANSFER_SRC_BIT, inputs.depth);
}

vulkan_draw::~vulkan_draw() = default;

drawn vulkan_draw::draw(const fragment& shader) {
    const auto& s = *state_;
    drawn result;
    const auto code = s.module(shader.code);
    const auto start = std::chrono::steady_clock::now();
    const auto program = s.pipeline(code, shader);
    result.pipeline_milliseconds =
        std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();

    std::vector<image> colors;
    std::vector<buffer> results;
    for (uint32_t i = 0; i <= shader.traces; ++i) {
        colors.push_back(
            s.create_image({i == 0 ? color_format : trace_format, extent, target_usage, VK_IMAGE_ASPECT_COLOR_BIT}));
        results.push_back(s.create_buffer(VK_BUFFER_USAGE_TRANSFER_DST_BIT, {},
                                          pixel_count * (i == 0 ? sizeof(color) : sizeof(trace_texel))));
    }
    const auto depth_image = s.create_image(
        {depth_format, extent, flags(VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT, VK_IMAGE_USAGE_TRANSFER_DST_BIT),
         depth_stencil});
    s.submit([&](VkCommandBuffer list) { s.record(list, program, colors, depth_image, results); });

    result.color.resize(pixel_count);
    std::memcpy(result.color.data(), results.front().data, pixel_count * sizeof(color));
    for (uint32_t i = 1; i <= shader.traces; ++i) {
        auto& texels = result.traces.emplace_back(pixel_count);
        std::memcpy(texels.data(), results[i].data, pixel_count * sizeof(trace_texel));
    }
    for (const auto& item : results)
        s.destroy(item);
    for (const auto& item : colors)
        s.destroy(item);
    s.destroy(depth_image);
    vkDestroyPipeline(s.device, program, nullptr);
    vkDestroyShaderModule(s.device, code, nullptr);
    return result;
}

} // namespace water
