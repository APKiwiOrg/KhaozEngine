#pragma once

#include "render/gltf/refusal.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <optional>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::render::gltf {

// For the failure message of a test.
inline std::ostream& operator<<(std::ostream& out, const refusal& record) {
    return out << "reason " << static_cast<int>(record.reason) << " table " << static_cast<int>(record.table)
               << " index " << record.index << " found " << record.found << " bound " << record.bound;
}

} // namespace khaoz::render::gltf

namespace khaoz::test::gltf {

using khaoz::render::gltf::gltf_table;
using khaoz::render::gltf::refusal;
using khaoz::render::gltf::refusal_reason;

// Checks, without ending the case, that the call refused with exactly this record.
#define CHECK_REFUSAL(record, expected)                                                                                \
    do {                                                                                                               \
        const auto actual_ = (record);                                                                                 \
        if (!actual_)                                                                                                  \
            FAIL_CHECK("accepted, expected " << (expected));                                                           \
        else                                                                                                           \
            CHECK(*actual_ == (expected));                                                                             \
    } while (false)

// The record of the refusal the call throws, or nothing when it succeeds.
template <class Call> std::optional<refusal> refusal_of(Call&& call) {
    try {
        std::forward<Call>(call)();
    } catch (const khaoz::render::gltf::refused& thrown) {
        return thrown.record();
    }
    return std::nullopt;
}

// The value of an optional a test has just set up.
template <class Value> Value& present(std::optional<Value>& value) {
    if (!value)
        throw std::logic_error("the test expected a value");
    return *value;
}

template <class Value> const Value& present_value(const std::optional<Value>& value) {
    if (!value)
        throw std::logic_error("the test expected a value");
    return *value;
}

inline void put_u32(std::vector<std::byte>& bytes, std::uint32_t value) {
    for (unsigned shift = 0; shift < 32; shift += 8)
        bytes.push_back(static_cast<std::byte>((value >> shift) & 0xFFU));
}

inline void set_u32(std::vector<std::byte>& bytes, std::size_t offset, std::uint32_t value) {
    for (std::size_t index = 0; index < 4; ++index)
        bytes[offset + index] = static_cast<std::byte>((value >> (8 * index)) & 0xFFU);
}

inline constexpr std::uint32_t json_type = 0x4E4F534A;
inline constexpr std::uint32_t binary_type = 0x004E4942;
inline constexpr std::uint32_t other_type = 0x41414141;

struct chunk {
    std::uint32_t type;
    std::string_view body;
};

// A GLB of the given chunks with a correct header. The bodies are written as they are.
inline std::vector<std::byte> glb_of(std::initializer_list<chunk> chunks) {
    std::vector<std::byte> bytes;
    put_u32(bytes, 0x46546C67);
    put_u32(bytes, 2);
    put_u32(bytes, 0);
    for (const chunk& each : chunks) {
        put_u32(bytes, static_cast<std::uint32_t>(each.body.size()));
        put_u32(bytes, each.type);
        for (const char character : each.body)
            bytes.push_back(static_cast<std::byte>(character));
    }
    set_u32(bytes, 8, static_cast<std::uint32_t>(bytes.size()));
    return bytes;
}

} // namespace khaoz::test::gltf
