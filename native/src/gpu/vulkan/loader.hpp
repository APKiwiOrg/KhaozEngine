#pragma once

#include <vulkan/vulkan.h>

#include <optional>
#include <string>

namespace khaoz::vulkan {

[[nodiscard]] std::optional<std::string> loader_environment();

class loader {
  public:
    loader() = default;
    ~loader();
    loader(const loader&) = delete;
    loader& operator=(const loader&) = delete;

    PFN_vkGetInstanceProcAddr open(const char* override_path);

    void reset() noexcept;

    bool loaded() const noexcept { return module_ != nullptr; }

  private:
    void* module_{};
};

} // namespace khaoz::vulkan
