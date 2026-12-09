#pragma once

#include "error.hpp"
#include "types.hpp"

#include <stdexcept>
#include <utility>
#include <vector>

namespace khaoz::render::gfx::detail {

struct gpu_result {
    operation action;
    khaoz_status status;
    khaoz_gpu_refusal refusal;

    void check() const {
        if (status != KHAOZ_OK)
            throw error{action, status, refusal};
    }
};

template <typename Function, typename... Args>
gpu_result call(operation action, Function function, Args... args) noexcept {
    khaoz_gpu_refusal refusal{};
    const auto status = function(args..., &refusal);
    return {action, status, refusal};
}

template <typename Function, typename... Args> void checked(operation action, Function function, Args... args) {
    call(action, function, args...).check();
}

template <typename Enum> constexpr uint32_t value(Enum input) noexcept { return static_cast<uint32_t>(input); }

inline uint32_t count(size_t size) {
    if (!std::in_range<uint32_t>(size))
        throw std::length_error("Graphics input exceeds the GPU ABI length limit");
    return static_cast<uint32_t>(size);
}

template <typename Input, typename Convert> auto pack(std::span<const Input> inputs, Convert convert) {
    std::vector<decltype(convert(inputs.front()))> wire;
    wire.reserve(count(inputs.size()));
    for (const auto& input : inputs)
        wire.push_back(convert(input));
    return wire;
}

template <object_kind Kind> auto tokens(std::span<const borrowed_handle<Kind>> handles) {
    return pack(handles, [](auto handle) { return handle.id(); });
}

template <typename Function, typename... Args>
token create(operation action, Function function, device_handle device, Args... args) {
    token id{};
    checked(action, function, device.id(), args..., &id);
    return id;
}

} // namespace khaoz::render::gfx::detail
