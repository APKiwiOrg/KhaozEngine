#pragma once

#include "gpu/vulkan/loader.hpp"

#ifdef _WIN32
#include <bit>
#include <filesystem>
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <cstdlib>
#include <dlfcn.h>
#endif

namespace khaoz::gpu::test {

class wait_system_loader {
  public:
    wait_system_loader() {
#ifdef _WIN32
        const auto path = loader_path();
        instance_proc_ = loader_.open(path ? path->c_str() : nullptr);
        if (instance_proc_ != nullptr) {
            // FROM_ADDRESS treats the parameter as a code address and takes a module reference.
            // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast)
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, std::bit_cast<LPCWSTR>(instance_proc_),
                               &symbols_);
        }
#else
        instance_proc_ = loader_.open(std::getenv("KE_GPU_FIXTURE_SYSTEM_LOADER"));
        if (instance_proc_ == nullptr)
            return;
        Dl_info image{};
        // POSIX resolves the loaded image from the address of its exported function.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        if (dladdr(reinterpret_cast<const void*>(instance_proc_), &image) != 0)
            symbols_ = dlopen(image.dli_fname, RTLD_NOW | RTLD_LOCAL);
#endif
        device_proc_ = symbol<PFN_vkGetDeviceProcAddr>("vkGetDeviceProcAddr");
    }

    ~wait_system_loader() {
        if (symbols_ == nullptr)
            return;
#ifdef _WIN32
        FreeLibrary(symbols_);
#else
        dlclose(symbols_);
#endif
    }

    wait_system_loader(const wait_system_loader&) = delete;
    wait_system_loader& operator=(const wait_system_loader&) = delete;

    bool ready() const { return device_proc_ != nullptr; }
    PFN_vkVoidFunction instance(VkInstance owner, const char* name) const { return instance_proc_(owner, name); }
    PFN_vkVoidFunction device(VkDevice owner, const char* name) const { return device_proc_(owner, name); }

    template <class F> F symbol(const char* name) const {
#ifdef _WIN32
        // NOLINTNEXTLINE(bugprone-bitwise-pointer-cast)
        return symbols_ == nullptr ? nullptr : std::bit_cast<F>(GetProcAddress(symbols_, name));
#else
        // POSIX allows dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        return symbols_ == nullptr ? nullptr : reinterpret_cast<F>(dlsym(symbols_, name));
#endif
    }

  private:
    vulkan::loader loader_;
#ifdef _WIN32
    static std::optional<std::string> loader_path() {
        constexpr auto* name = L"KE_GPU_FIXTURE_SYSTEM_LOADER";
        const auto capacity = GetEnvironmentVariableW(name, nullptr, 0);
        if (capacity == 0)
            return GetLastError() == ERROR_ENVVAR_NOT_FOUND ? std::nullopt : std::optional<std::string>{""};
        std::wstring path(capacity, L'\0');
        const auto length = GetEnvironmentVariableW(name, path.data(), capacity);
        if (length >= capacity)
            return std::string{};
        path.resize(length);
        const auto utf8 = std::filesystem::path(path).u8string();
        return std::string(utf8.begin(), utf8.end());
    }

    HMODULE symbols_{};
#else
    void* symbols_{};
#endif
    PFN_vkGetInstanceProcAddr instance_proc_{};
    PFN_vkGetDeviceProcAddr device_proc_{};
};

} // namespace khaoz::gpu::test
