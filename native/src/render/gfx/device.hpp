#pragma once

#include "types.hpp"

#include <utility>

namespace khaoz::render {
class resource_registry;
}

namespace khaoz::render::gfx {

class device;

class resource_owner {
  public:
    resource_owner(resource_owner&& other) noexcept : device_(other.device_), id_(std::exchange(other.id_, 0)) {}
    resource_owner& operator=(resource_owner&& other) noexcept(false);
    ~resource_owner() noexcept;

    void reset();
    void abandon() noexcept { id_ = 0; }

  protected:
    resource_owner() = default;
    resource_owner(device_handle device, token id) noexcept : device_(device), id_(id) {}

    [[nodiscard]] token id() const noexcept { return id_; }

  private:
    friend class khaoz::render::resource_registry;
    device_handle device_;
    token id_{};
};

template <object_kind Kind> class owned_handle : private resource_owner {
  public:
    owned_handle() = default;

    using resource_owner::abandon;
    using resource_owner::reset;
    [[nodiscard]] borrowed_handle<Kind> borrow() const noexcept { return borrowed_handle<Kind>{id()}; }

  private:
    friend class device;
    friend class khaoz::render::resource_registry;
    owned_handle(device_handle device, token id) noexcept : resource_owner(device, id) {}
};

class device {
  public:
    explicit device(device_handle handle) noexcept : handle_(handle) {}

    [[nodiscard]] owned_handle<object_kind::buffer> create_buffer(uint32_t size_bytes, buffer_usage usage) const;
    [[nodiscard]] owned_handle<object_kind::texture> create_texture(const texture_desc& desc) const;
    [[nodiscard]] owned_handle<object_kind::sampler> create_sampler(const sampler_desc& desc) const;
    [[nodiscard]] owned_handle<object_kind::program>
    create_program(const shader_code& vertex, const shader_code& fragment,
                   std::span<const shader_binding> bindings = {}) const;
    [[nodiscard]] owned_handle<object_kind::compute_program>
    create_compute_program(const shader_code& shader, std::span<const shader_binding> bindings,
                           const std::array<uint32_t, 3>& workgroup) const;
    [[nodiscard]] owned_handle<object_kind::resource_layout>
    create_layout(std::span<const layout_element> elements) const;
    [[nodiscard]] owned_handle<object_kind::resource_set> create_set(layout_handle layout,
                                                                     std::span<const resource_binding> bindings) const;
    [[nodiscard]] owned_handle<object_kind::pipeline> create_pipeline(const pipeline_desc& desc) const;
    [[nodiscard]] owned_handle<object_kind::compute_pipeline>
    create_compute_pipeline(compute_program_handle program, std::span<const layout_handle> layouts) const;
    [[nodiscard]] owned_handle<object_kind::framebuffer> create_framebuffer(std::span<const texture_handle> colors,
                                                                            texture_handle depth = {}) const;
    [[nodiscard]] owned_handle<object_kind::commands> create_commands() const;
    [[nodiscard]] owned_handle<object_kind::fence> create_fence() const;

    void upload_buffer(buffer_handle buffer, uint32_t offset, std::span<const std::byte> data) const;
    void upload_texture(texture_handle texture, const texture_region& region, std::span<const std::byte> data) const;
    void submit(command_handle commands, fence_handle fence = {}) const;
    [[nodiscard]] bool fence_signaled(fence_handle fence) const;
    [[nodiscard]] bool drain(uint64_t timeout_ns = UINT64_MAX) const;
    void reset_fence(fence_handle fence) const;
    void frame_boundary() const;
    [[nodiscard]] bool supports_sampler_anisotropy() const;

    [[nodiscard]] device_handle borrow() const noexcept { return handle_; }

  private:
    device_handle handle_;
};

} // namespace khaoz::render::gfx
