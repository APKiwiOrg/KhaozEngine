#pragma once

#include "abi/abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "khaoz/khaoz_gltf.h"
#include "refusal.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <limits>
#include <span>

namespace khaoz::render::gltf::ffi {

struct call_failure final : std::exception {
    call_failure(khaoz_status status_value, khaoz_gltf_refusal detail_value) noexcept
        : status(status_value), detail(detail_value) {}
    [[nodiscard]] const char* what() const noexcept override { return "The glTF call was refused"; }

    khaoz_status status;
    khaoz_gltf_refusal detail;
};

[[noreturn]] inline void fail(uint32_t reason, uint64_t found = 0, uint64_t bound = 0,
                              khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT) {
    throw call_failure{status, {reason, KHAOZ_GLTF_TABLE_NONE, KHAOZ_GLTF_NONE, 0, found, bound, 0, 0, {}}};
}

template <class T> bool valid_address(const T* data, uint64_t bytes) noexcept {
    const auto address = std::bit_cast<std::uintptr_t>(data);
    return (data != nullptr || bytes == 0) && address % alignof(T) == 0 &&
           bytes <= std::numeric_limits<std::uintptr_t>::max() - address;
}

template <class Action> khaoz_status enter(khaoz_gltf_refusal* refusal, Action action) noexcept {
    return abi::guard([&]() -> khaoz_status {
        const fp::FpScope scope;
        if (refusal != nullptr) {
            if (!valid_address(refusal, sizeof(*refusal)))
                return KHAOZ_ERROR_INVALID_ARGUMENT;
            *refusal = {};
        }
        try {
            action();
            return KHAOZ_OK;
        } catch (const call_failure& error) {
            if (refusal != nullptr)
                *refusal = error.detail;
            abi::set_last_error(error.what());
            return error.status;
        } catch (const refused& error) {
            const auto& record = error.record();
            if (refusal != nullptr) {
                *refusal = {static_cast<uint32_t>(record.reason) + 1,
                            static_cast<uint32_t>(record.table),
                            record.index,
                            0,
                            record.found,
                            record.bound,
                            0,
                            0,
                            {}};
                if (const auto& influence = error.influence()) {
                    refusal->part = influence->part;
                    refusal->vertex = influence->vertex;
                    for (std::size_t lane = 0; lane < influence->indices.size(); ++lane)
                        refusal->joints[lane] = influence->indices[lane];
                }
            }
            abi::set_last_error(error.what());
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        } catch (const std::bad_alloc& error) {
            if (refusal != nullptr)
                refusal->reason = KHAOZ_GLTF_REASON_HOST_ALLOCATION;
            abi::set_last_error(error.what());
            return KHAOZ_ERROR_OUT_OF_MEMORY;
        }
    });
}

template <class T> void check_range(const T* data, uint64_t count) {
    constexpr auto max_count = static_cast<uint64_t>(std::numeric_limits<std::ptrdiff_t>::max()) / sizeof(T);
    if (count > max_count)
        fail(KHAOZ_GLTF_REASON_ARGUMENT, count, max_count);
    if (!valid_address(data, count * sizeof(T)))
        fail(KHAOZ_GLTF_REASON_ARGUMENT);
}

template <class T> T& required(T* data) {
    check_range(data, 1);
    return *data;
}

template <class T> const T& descriptor(const T* data) {
    if (data == nullptr)
        fail(KHAOZ_GLTF_REASON_ARGUMENT);
    check_range(data, 1);
    if (data->size != sizeof(T))
        fail(KHAOZ_GLTF_REASON_DESCRIPTOR_SIZE, data->size, sizeof(T));
    if (data->version != KHAOZ_GLTF_DESCRIPTOR_VERSION)
        fail(KHAOZ_GLTF_REASON_DESCRIPTOR_VERSION, data->version, KHAOZ_GLTF_DESCRIPTOR_VERSION);
    return *data;
}

inline void check_capacity(uint32_t capacity, uint32_t count) {
    if (capacity < count)
        fail(KHAOZ_GLTF_REASON_CAPACITY, capacity, count, KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
}

inline std::span<const std::byte> bytes_of(const khaoz_gltf_file& file) {
    check_range(file.bytes, file.length);
    return std::as_bytes(std::span{file.bytes, static_cast<std::size_t>(file.length)});
}

} // namespace khaoz::render::gltf::ffi
