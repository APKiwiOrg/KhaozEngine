#pragma once

#include "gfx/device.hpp"
#include "khaoz/khaoz_render.h"

#include <list>
#include <memory_resource>
#include <vector>

namespace khaoz::render {

using resource_token = khaoz_render_resource_token;

class resource_registry {
  public:
    explicit resource_registry(gfx::device device,
                               std::pmr::memory_resource* memory = std::pmr::new_delete_resource()) noexcept
        : device_(device), slots_(memory) {}

    template <gfx::object_kind Kind> resource_token add(gfx::owned_handle<Kind>&& owner) {
        return insert(Kind, std::move(owner));
    }

    template <gfx::object_kind Kind> [[nodiscard]] gfx::borrowed_handle<Kind> borrow(resource_token token) const {
        return gfx::borrowed_handle<Kind>{lookup(token, Kind)};
    }

    // The registry owns the dedicated, non-reusable fence for the resources' final submission.
    void retire(std::span<const resource_token> resources, resource_token fence);
    void collect();
    [[nodiscard]] bool drain();
    void abandon() noexcept;

  private:
    struct slot {
        gfx::resource_owner owner;
        gfx::object_kind kind{gfx::object_kind::device};
        uint32_t generation{};
        uint32_t next_free{};
        bool retired{};
    };

    struct retirement {
        std::vector<resource_token> resources;
        resource_token fence;
    };

    resource_token insert(gfx::object_kind kind, gfx::resource_owner&& owner);
    [[nodiscard]] gfx::token lookup(resource_token token, gfx::object_kind kind) const;
    [[nodiscard]] const slot* find(resource_token token) const;
    void release(resource_token token);

    gfx::device device_;
    std::pmr::vector<slot> slots_;
    std::list<retirement> retired_;
    uint32_t free_{UINT32_MAX};
};

} // namespace khaoz::render
