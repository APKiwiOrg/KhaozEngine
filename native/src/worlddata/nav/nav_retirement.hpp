#pragma once

#include <memory>

namespace khaoz::worlddata::nav {

struct retired_nav {
    retired_nav* next{};
    void (*destroy)(retired_nav*) noexcept {};
};

void enable_nav_retirement();
void retire_nav_object(retired_nav* object) noexcept;

template <class T> std::shared_ptr<T> retire_nav(T* value) {
    std::unique_ptr<T> pending(value);
    enable_nav_retirement();
    value->destroy = [](retired_nav* base) noexcept { delete static_cast<T*>(base); };
    return std::shared_ptr<T>(pending.release(), [](T* object) noexcept { retire_nav_object(object); });
}

} // namespace khaoz::worlddata::nav
