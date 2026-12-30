#include "shader_module_cache.hpp"

#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <span>
#include <string>
#include <utility>

namespace khaoz::vulkan {
namespace {

std::string probe_folder() {
#ifdef _WIN32
    std::string folder(1024, '\0');
    size_t length = 0;
    if (getenv_s(&length, folder.data(), folder.size(), "KE_WATER_PROBE_MODULES") != 0 || length == 0)
        return {};
    folder.resize(length - 1);
    return folder;
#else
    const char* folder = std::getenv("KE_WATER_PROBE_MODULES");
    return folder == nullptr ? std::string{} : std::string{folder};
#endif
}

// The water probe asks which bytes a test really gave to the driver.
void keep_module(const std::vector<uint32_t>& words, size_t index) {
    const auto folder = probe_folder();
    if (folder.empty())
        return;
    std::ofstream file{std::filesystem::path{folder} / (std::to_string(index) + ".spv"), std::ios::binary};
    const auto bytes = std::as_bytes(std::span{words});
    // A stream takes chars.
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
    file.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
}

} // namespace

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
        keep_module(words, modules_.size());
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
