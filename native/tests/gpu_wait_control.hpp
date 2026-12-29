#pragma once

#include "gpu_fixture_control.hpp"
#include "gpu_test_device.hpp"

#include <dlfcn.h>
#include <vulkan/vulkan.h>

namespace khaoz::gpu::test {

class wait_control {
  public:
    wait_control() : module_(dlopen(std::getenv("KHAOZ_NATIVE_VULKAN_LOADER"), RTLD_NOW | RTLD_LOCAL)) {
        REQUIRE(module_ != nullptr);
    }

    ~wait_control() { dlclose(module_); }
    wait_control(const wait_control&) = delete;
    wait_control& operator=(const wait_control&) = delete;

    using command_handler = void (*)(gpu_fixture_command);

    command_handler controller() const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto control = reinterpret_cast<command_handler>(dlsym(module_, "gpu_fixture_control"));
        REQUIRE(control != nullptr);
        return control;
    }

    void invoke(gpu_fixture_command command) const { controller()(command); }

    PFN_vkGetInstanceProcAddr instance_resolver() const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto resolve = reinterpret_cast<PFN_vkGetInstanceProcAddr>(dlsym(module_, "vkGetInstanceProcAddr"));
        REQUIRE(resolve != nullptr);
        return resolve;
    }

    gpu_fixture_pipeline_info pipeline_info() const {
        return observe<gpu_fixture_pipeline_info>("gpu_fixture_last_pipeline");
    }

    gpu_fixture_depth_rendering depth_rendering() const {
        return observe<gpu_fixture_depth_rendering>("gpu_fixture_last_depth_rendering");
    }

    gpu_fixture_attachment_initialization attachment_initialization() const {
        return observe<gpu_fixture_attachment_initialization>("gpu_fixture_last_attachment_initialization");
    }

    gpu_fixture_buffer_write buffer_write() const {
        return observe<gpu_fixture_buffer_write>("gpu_fixture_last_buffer_write");
    }

    uint32_t transfer_source_state() const {
        // POSIX defines the function pointer conversion for dlsym.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto read = reinterpret_cast<uint32_t (*)()>(dlsym(module_, "gpu_fixture_transfer_source_state"));
        REQUIRE(read != nullptr);
        return read();
    }

    void float_statistic(double value) const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto set = reinterpret_cast<void (*)(double)>(dlsym(module_, "gpu_fixture_compiler_float"));
        REQUIRE(set != nullptr);
        set(value);
    }

    void complete_submitted_work() const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto complete = reinterpret_cast<int32_t (*)()>(dlsym(module_, "gpu_fixture_complete_submitted_work"));
        REQUIRE(complete != nullptr);
        REQUIRE(complete() == 0);
    }

    void complete_first_submission() const {
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto complete = reinterpret_cast<VkResult (*)()>(dlsym(module_, "gpu_fixture_complete_first_submission"));
        REQUIRE(complete != nullptr);
        REQUIRE(complete() == VK_SUCCESS);
    }

    gpu_fixture_upload_state upload_state() const {
        return observe<gpu_fixture_upload_state>("gpu_fixture_upload_state_read");
    }

    bool timestamp_tail_ordered() const {
        // POSIX defines the function pointer conversion for dlsym.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto read = reinterpret_cast<uint32_t (*)()>(dlsym(module_, "gpu_fixture_timestamp_tail_ordered"));
        REQUIRE(read != nullptr);
        return read() != 0;
    }

    gpu_fixture_mipmap_state mipmap_state() const {
        return observe<gpu_fixture_mipmap_state>("gpu_fixture_mipmap_view_state");
    }

    gpu_fixture_setup_lifetime setup_texture_state() const {
        return observe<gpu_fixture_setup_lifetime>("gpu_fixture_setup_texture_state");
    }

    template <class Record> uint32_t recorded_commands(Record record) const {
        // POSIX defines the function pointer conversion for dlsym.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto read = reinterpret_cast<uint32_t (*)()>(dlsym(module_, "gpu_fixture_recorded_commands"));
        REQUIRE(read != nullptr);
        invoke(gpu_fixture_command::observe_recorded_commands);
        record();
        constexpr uint32_t commands = 0xffff;
        return read() & commands;
    }

    uint32_t begun_renderings() const {
        // POSIX defines the function pointer conversion for dlsym.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto read = reinterpret_cast<uint32_t (*)()>(dlsym(module_, "gpu_fixture_begun_renderings"));
        REQUIRE(read != nullptr);
        return read();
    }

    uint32_t upload_target_state() const { return observe<uint32_t>("gpu_fixture_upload_target_state"); }

    gpu_fixture_geometry_lifetime geometry_lifetime() const {
        return observe<gpu_fixture_geometry_lifetime>("gpu_fixture_geometry_lifetime_state");
    }

  private:
    template <class T> T observe(const char* name) const {
        const auto address = dlsym(module_, name);
        // POSIX defines dlsym conversion to the named function's declared type.
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast)
        const auto read = reinterpret_cast<void (*)(T*)>(address);
        REQUIRE(read != nullptr);
        T info{};
        read(&info);
        return info;
    }

    void* module_;
};

} // namespace khaoz::gpu::test
