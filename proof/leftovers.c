// Makes one object of each kind and destroys all of them but the kind it is given, so the count can be checked itself.
#include <stdio.h>
#include <string.h>
#include <vulkan/vulkan.h>

static const uint32_t empty[] = {0x07230203, 0x00010000, 0, 5, 0, 0x00020011, 1, 0x0003000E, 0, 1,
                                 0x0005000F, 5, 3, 0x6E69616D, 0, 0x00060010, 3, 17, 1, 1, 1, 0x00020013, 1,
                                 0x00030021, 2, 1, 0x00050036, 1, 3, 0, 2, 0x000200F8, 4, 0x000100FD, 0x00010038};

#define NEED(call)                                                                                                     \
    if ((call) != VK_SUCCESS) {                                                                                        \
        fprintf(stderr, "refused: %s\n", #call);                                                                       \
        return 2;                                                                                                      \
    }
#define UNLESS(kind, call)                                                                                             \
    if (strcmp(kept, kind) != 0)                                                                                       \
        call;

int main(int count, char **words) {
    const char *kept = count > 1 ? words[1] : "";
    const VkApplicationInfo application = {.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO, .pEngineName = "leftovers", .apiVersion = VK_API_VERSION_1_1};
    const VkInstanceCreateInfo request = {.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, .pApplicationInfo = &application};
    VkInstance instance;
    NEED(vkCreateInstance(&request, 0, &instance))
    uint32_t found = 1;
    VkPhysicalDevice physical;
    if (vkEnumeratePhysicalDevices(instance, &found, &physical) < 0 || found == 0)
        return 3;
    const float priority = 1;
    const VkDeviceQueueCreateInfo queue = {.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, .queueCount = 1, .pQueuePriorities = &priority};
    const VkDeviceCreateInfo desc = {.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, .queueCreateInfoCount = 1, .pQueueCreateInfos = &queue};
    VkDevice device;
    NEED(vkCreateDevice(physical, &desc, 0, &device))

    VkBuffer buffer;
    NEED(vkCreateBuffer(device, &(VkBufferCreateInfo){.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO, .size = 256, .usage = VK_BUFFER_USAGE_UNIFORM_TEXEL_BUFFER_BIT}, 0, &buffer))
    VkMemoryRequirements needs;
    vkGetBufferMemoryRequirements(device, buffer, &needs);
    uint32_t type = 0;
    while ((needs.memoryTypeBits >> type & 1) == 0)
        ++type;
    VkDeviceMemory memory;
    NEED(vkAllocateMemory(device, &(VkMemoryAllocateInfo){.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, .allocationSize = needs.size, .memoryTypeIndex = type}, 0, &memory))
    NEED(vkBindBufferMemory(device, buffer, memory, 0))
    VkBufferView texels;
    NEED(vkCreateBufferView(device, &(VkBufferViewCreateInfo){.sType = VK_STRUCTURE_TYPE_BUFFER_VIEW_CREATE_INFO, .buffer = buffer, .format = VK_FORMAT_R8G8B8A8_UNORM, .range = 256}, 0, &texels))
    VkImage image;
    NEED(vkCreateImage(device, &(VkImageCreateInfo){.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO, .imageType = VK_IMAGE_TYPE_2D, .format = VK_FORMAT_R8G8B8A8_UNORM, .extent = {4, 4, 1}, .mipLevels = 1, .arrayLayers = 1, .samples = VK_SAMPLE_COUNT_1_BIT, .usage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT}, 0, &image))
    vkGetImageMemoryRequirements(device, image, &needs);
    type = 0;
    while ((needs.memoryTypeBits >> type & 1) == 0)
        ++type;
    VkDeviceMemory pixels;
    NEED(vkAllocateMemory(device, &(VkMemoryAllocateInfo){.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO, .allocationSize = needs.size, .memoryTypeIndex = type}, 0, &pixels))
    NEED(vkBindImageMemory(device, image, pixels, 0))
    VkImageView view;
    NEED(vkCreateImageView(device, &(VkImageViewCreateInfo){.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO, .image = image, .viewType = VK_IMAGE_VIEW_TYPE_2D, .format = VK_FORMAT_R8G8B8A8_UNORM, .subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1}}, 0, &view))
    VkSampler sampler;
    NEED(vkCreateSampler(device, &(VkSamplerCreateInfo){.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO}, 0, &sampler))
    const VkAttachmentDescription color = {.format = VK_FORMAT_R8G8B8A8_UNORM, .samples = VK_SAMPLE_COUNT_1_BIT, .finalLayout = VK_IMAGE_LAYOUT_GENERAL};
    const VkSubpassDescription subpass = {0};
    VkRenderPass pass;
    NEED(vkCreateRenderPass(device, &(VkRenderPassCreateInfo){.sType = VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO, .attachmentCount = 1, .pAttachments = &color, .subpassCount = 1, .pSubpasses = &subpass}, 0, &pass))
    VkFramebuffer target;
    NEED(vkCreateFramebuffer(device, &(VkFramebufferCreateInfo){.sType = VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO, .renderPass = pass, .attachmentCount = 1, .pAttachments = &view, .width = 4, .height = 4, .layers = 1}, 0, &target))
    const VkDescriptorSetLayoutBinding slot = {.descriptorType = VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, .descriptorCount = 1, .stageFlags = VK_SHADER_STAGE_COMPUTE_BIT};
    VkDescriptorSetLayout slots;
    NEED(vkCreateDescriptorSetLayout(device, &(VkDescriptorSetLayoutCreateInfo){.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO, .bindingCount = 1, .pBindings = &slot}, 0, &slots))
    VkPipelineLayout layout;
    NEED(vkCreatePipelineLayout(device, &(VkPipelineLayoutCreateInfo){.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO, .setLayoutCount = 1, .pSetLayouts = &slots}, 0, &layout))
    const VkDescriptorPoolSize size = {VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER, 2};
    VkDescriptorPool pool;
    NEED(vkCreateDescriptorPool(device, &(VkDescriptorPoolCreateInfo){.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO, .maxSets = 2, .poolSizeCount = 1, .pPoolSizes = &size}, 0, &pool))
    VkDescriptorSet sets[2];
    const VkDescriptorSetLayout both[] = {slots, slots};
    NEED(vkAllocateDescriptorSets(device, &(VkDescriptorSetAllocateInfo){.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO, .descriptorPool = pool, .descriptorSetCount = 2, .pSetLayouts = both}, sets))
    VkShaderModule module;
    NEED(vkCreateShaderModule(device, &(VkShaderModuleCreateInfo){.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO, .codeSize = sizeof empty, .pCode = empty}, 0, &module))
    VkPipelineCache cache;
    NEED(vkCreatePipelineCache(device, &(VkPipelineCacheCreateInfo){.sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO}, 0, &cache))
    VkPipeline pipeline;
    NEED(vkCreateComputePipelines(device, cache, 1, &(VkComputePipelineCreateInfo){.sType = VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO, .stage = {.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO, .stage = VK_SHADER_STAGE_COMPUTE_BIT, .module = module, .pName = "main"}, .layout = layout}, 0, &pipeline))
    VkCommandPool commands;
    NEED(vkCreateCommandPool(device, &(VkCommandPoolCreateInfo){.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO}, 0, &commands))
    VkCommandBuffer lists[3];
    NEED(vkAllocateCommandBuffers(device, &(VkCommandBufferAllocateInfo){.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO, .commandPool = commands, .commandBufferCount = 3}, lists))
    VkSemaphore semaphore;
    NEED(vkCreateSemaphore(device, &(VkSemaphoreCreateInfo){.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO}, 0, &semaphore))
    VkFence fence;
    NEED(vkCreateFence(device, &(VkFenceCreateInfo){.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO}, 0, &fence))
    VkEvent event;
    NEED(vkCreateEvent(device, &(VkEventCreateInfo){.sType = VK_STRUCTURE_TYPE_EVENT_CREATE_INFO}, 0, &event))
    VkQueryPool queries;
    NEED(vkCreateQueryPool(device, &(VkQueryPoolCreateInfo){.sType = VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO, .queryType = VK_QUERY_TYPE_OCCLUSION, .queryCount = 1}, 0, &queries))

    UNLESS("QueryPool", vkDestroyQueryPool(device, queries, 0))
    UNLESS("Event", vkDestroyEvent(device, event, 0))
    UNLESS("Fence", vkDestroyFence(device, fence, 0))
    UNLESS("Semaphore", vkDestroySemaphore(device, semaphore, 0))
    vkFreeCommandBuffers(device, commands, 1, lists);
    UNLESS("CommandPool", vkDestroyCommandPool(device, commands, 0))
    UNLESS("Pipeline", vkDestroyPipeline(device, pipeline, 0))
    UNLESS("PipelineCache", vkDestroyPipelineCache(device, cache, 0))
    UNLESS("ShaderModule", vkDestroyShaderModule(device, module, 0))
    UNLESS("DescriptorPool", vkDestroyDescriptorPool(device, pool, 0))
    UNLESS("PipelineLayout", vkDestroyPipelineLayout(device, layout, 0))
    UNLESS("DescriptorSetLayout", vkDestroyDescriptorSetLayout(device, slots, 0))
    UNLESS("Framebuffer", vkDestroyFramebuffer(device, target, 0))
    UNLESS("RenderPass", vkDestroyRenderPass(device, pass, 0))
    UNLESS("Sampler", vkDestroySampler(device, sampler, 0))
    UNLESS("ImageView", vkDestroyImageView(device, view, 0))
    UNLESS("Image", vkDestroyImage(device, image, 0))
    UNLESS("BufferView", vkDestroyBufferView(device, texels, 0))
    UNLESS("Buffer", vkDestroyBuffer(device, buffer, 0))
    vkFreeMemory(device, pixels, 0);
    UNLESS("DeviceMemory", vkFreeMemory(device, memory, 0))
    UNLESS("Device", vkDestroyDevice(device, 0))
    UNLESS("Instance", vkDestroyInstance(instance, 0))
    return 0;
}
