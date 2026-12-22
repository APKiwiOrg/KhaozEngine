#include "gpu/vulkan/validation.hpp"

#include <doctest/doctest.h>

#include <array>
#include <string>

namespace {

constexpr auto properties_chain = "VUID-VkPhysicalDeviceProperties2-pNext-pNext";
constexpr auto device_chain = "VUID-VkDeviceCreateInfo-pNext-pNext";

struct delivered_message {
    unsigned count{};
    uint32_t error{};
    std::string name;
    std::string text;
};

struct layer_report {
    const char* name;
    const char* text;
    uint32_t error;
};

} // namespace

TEST_SUITE("GpuVulkanValidation") {
    TEST_CASE("ValidationCountsEveryErrorExceptUnknownPortabilityStructures") {
        const std::array reports{
            layer_report{properties_chain,
                         "vkGetPhysicalDeviceProperties2(): pProperties->pNext chain includes a structure with unknown "
                         "VkStructureType (1000163001).\npNext -> [Unknown VkStructureType 1000163001]\n",
                         0},
            layer_report{device_chain,
                         "vkCreateDevice(): pCreateInfo->pNext chain includes a structure with unknown "
                         "VkStructureType (1000163000).\npNext -> [Unknown VkStructureType 1000163000]\n",
                         0},
            layer_report{properties_chain, "a structure with unknown VkStructureType (1000163000).", 1},
            layer_report{device_chain, "a structure with unknown VkStructureType (1000163001).", 1},
            layer_report{properties_chain,
                         "a structure with unknown VkStructureType (1000999001).\n"
                         "pNext -> [Unknown VkStructureType 1000163001] -> [Unknown VkStructureType 1000999001]\n",
                         1},
            layer_report{device_chain,
                         "a structure with unexpected VkStructureType VK_STRUCTURE_TYPE_APPLICATION_INFO.\n"
                         "pNext -> [Unknown VkStructureType 1000163000] -> [VkApplicationInfo]\n",
                         1},
            layer_report{properties_chain, "a structure with unknown VkStructureType (10001630010).", 1},
            layer_report{device_chain, "a structure with unknown VkStructureType (11000163000).", 1},
            layer_report{"VUID-VkDeviceCreateInfo-sType-unique",
                         "a structure with unknown VkStructureType (1000163000).", 1},
            layer_report{"VUID-VkDeviceCreateInfo-pNext-pNext-extended",
                         "a structure with unknown VkStructureType (1000163000).", 1},
            layer_report{nullptr, "a structure with unknown VkStructureType (1000163000).", 1},
            layer_report{device_chain, nullptr, 1},
        };
        for (const auto& report : reports) {
            const std::string name = report.name == nullptr ? "" : report.name;
            const std::string text = report.text == nullptr ? "" : report.text;
            CAPTURE(name);
            CAPTURE(text);
            delivered_message delivered;
            khaoz::vulkan::validation state;
            state.context = &delivered;
            // NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The C ABI fixes this parameter order.
            state.sink = [](void* context, uint32_t error, int32_t, const char* message_name, const char* message) {
                auto& result = *static_cast<delivered_message*>(context);
                ++result.count;
                result.error = error;
                result.name = message_name;
                result.text = message;
            };
            VkDebugUtilsMessengerCallbackDataEXT data{};
            data.sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CALLBACK_DATA_EXT;
            data.pMessageIdName = report.name;
            data.pMessage = report.text;

            const auto messenger = state.create_info();
            CHECK(messenger.pfnUserCallback(VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT,
                                            VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT, &data,
                                            messenger.pUserData) == VK_FALSE);
            state.finish(1);
            CHECK(state.errors.load() == report.error);
            CHECK(delivered.count == 1);
            CHECK(delivered.error == report.error);
            CHECK(delivered.name == name);
            CHECK(delivered.text == text);
        }
    }
}
