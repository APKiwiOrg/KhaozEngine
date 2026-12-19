#pragma once

#include "gpu/vulkan/loader.hpp"

#include <cstdlib>
#include <dlfcn.h>

namespace khaoz::gpu::test {

class wait_system_loader {
  public:
    wait_system_loader() {
        instance_proc_ = loader_.open(std::getenv("KE_GPU_FIXTURE_SYSTEM_LOADER"));
        if (instance_proc_ == nullptr)
            return;
        Dl_info image{};
        // POSIX resolves the loaded image from the address of its exported function.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        if (dladdr(reinterpret_cast<const void*>(instance_proc_), &image) != 0)
            symbols_ = dlopen(image.dli_fname, RTLD_NOW | RTLD_LOCAL);
        device_proc_ = symbol<PFN_vkGetDeviceProcAddr>("vkGetDeviceProcAddr");
    }

    ~wait_system_loader() {
        if (symbols_ != nullptr)
            dlclose(symbols_);
    }

    wait_system_loader(const wait_system_loader&) = delete;
    wait_system_loader& operator=(const wait_system_loader&) = delete;

    bool ready() const { return device_proc_ != nullptr; }
    PFN_vkVoidFunction instance(VkInstance owner, const char* name) const { return instance_proc_(owner, name); }
    PFN_vkVoidFunction device(VkDevice owner, const char* name) const { return device_proc_(owner, name); }

    template <class F> F symbol(const char* name) const {
        // POSIX allows dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        return symbols_ == nullptr ? nullptr : reinterpret_cast<F>(dlsym(symbols_, name));
    }

  private:
    vulkan::loader loader_;
    void* symbols_{};
    PFN_vkGetInstanceProcAddr instance_proc_{};
    PFN_vkGetDeviceProcAddr device_proc_{};
};

} // namespace khaoz::gpu::test
