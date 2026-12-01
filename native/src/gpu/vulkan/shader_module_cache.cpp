#include "shader_module_cache.hpp"

#include <utility>

namespace khaoz::vulkan {

size_t shader_module_cache::code_hash::operator()(const shader_code& code) const noexcept {
    size_t value = std::hash<std::string>{}(code.entry_point);
    value = (value * 16777619u) ^ std::hash<bool>{}(code.precise);
    for (const auto word : code.words)
        value = (value * 16777619u) ^ std::hash<uint32_t>{}(word);
    return value;
}

shader_module_cache::~shader_module_cache() { clear(); }

VkShaderModule shader_module_cache::get_or_create(shader_code code) {
    std::lock_guard lock(mutex_);
    const auto [entry, inserted] = modules_.try_emplace(std::move(code), VK_NULL_HANDLE);
    if (!inserted)
        return entry->second;

    try {
        const auto& words = entry->first.words;
        auto desc = info<VkShaderModuleCreateInfo>(VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO);
        desc.codeSize = words.size() * sizeof(uint32_t);
        desc.pCode = words.data();
        check(api_.vkCreateShaderModule(handle_, &desc, nullptr, &entry->second),
              {"vkCreateShaderModule", "Could not create the shader module"}, KHAOZ_GPU_REASON_SHADER_MODULE);
        return entry->second;
    } catch (...) {
        modules_.erase(entry);
        throw;
    }
}

void shader_module_cache::clear() noexcept {
    for (const auto& entry : modules_)
        api_.vkDestroyShaderModule(handle_, entry.second, nullptr);
    modules_.clear();
}

} // namespace khaoz::vulkan
