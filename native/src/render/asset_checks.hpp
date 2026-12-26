#pragma once

#include "asset_failure.hpp"
#include "resource_registry.hpp"

#include <atomic>
#include <cstddef>
#include <new>
#include <span>

namespace khaoz::render {

inline constexpr auto asset_token_tag = uint64_t{0xa0};
inline constexpr auto asset_token_shift = 56u;

inline constexpr auto asset_generation_mask = (uint64_t{1} << asset_token_shift) - 1u;

inline std::atomic_uint64_t& next_asset_generation() noexcept {
    static std::atomic_uint64_t generation{1};
    return generation;
}

// The generation of the asset that was made last, whatever its kind.
inline uint64_t newest_asset() noexcept { return next_asset_generation().load(std::memory_order_relaxed) - 1; }

inline resource_token next_asset_token(khaoz_assets_kind kind) {
    const auto value = next_asset_generation().fetch_add(1, std::memory_order_relaxed);
    if (value > asset_generation_mask)
        throw std::bad_alloc{};
    return ((asset_token_tag | static_cast<uint64_t>(kind)) << asset_token_shift) | value;
}

inline uint32_t asset_kind(resource_token token) noexcept {
    const auto tag = token >> asset_token_shift;
    if (tag <= asset_token_tag || tag > asset_token_tag + KHAOZ_ASSETS_FOLIAGE_BATCH)
        return 0;
    return static_cast<uint32_t>(tag - asset_token_tag);
}

template <class Entries> auto require_live_entry(resource_token token, Entries& entries, uint32_t expected_kind = 0) {
    const auto entry = entries.find(token);
    if (entry == entries.end())
        throw asset_failure{KHAOZ_ERROR_STALE_HANDLE,
                            KHAOZ_ASSETS_REASON_STALE,
                            "The renderer asset token is stale",
                            {expected_kind, token}};
    return entry;
}

template <class Entries> auto require_entry(Entries& entries, resource_token token, khaoz_assets_kind kind) {
    if (token != 0 && asset_kind(token) != static_cast<uint32_t>(kind))
        throw asset_failure{KHAOZ_ERROR_WRONG_KIND,
                            KHAOZ_ASSETS_REASON_KIND,
                            "The renderer asset token has the wrong kind",
                            {static_cast<uint64_t>(kind), token}};
    return require_live_entry(token, entries, kind);
}

inline void require_unused(resource_token token, size_t references) {
    if (references != 0)
        throw asset_failure{KHAOZ_ERROR_WRONG_OWNER,
                            KHAOZ_ASSETS_REASON_IN_USE,
                            "The renderer asset still has dependants",
                            {references, token}};
}

inline void require_field(bool valid, khaoz_assets_field field, uint64_t expected, uint64_t actual) {
    if (!valid)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DESCRIPTOR_FIELD,
                            "A renderer asset descriptor field is invalid",
                            {expected, actual, static_cast<uint32_t>(field)}};
}

inline void require_stream(const void* data, uint32_t bytes, uint64_t required_bytes, khaoz_assets_field pointer_field,
                           khaoz_assets_field count_field) {
    require_field(data != nullptr, pointer_field, 1, 0);
    require_field(bytes == required_bytes, count_field, required_bytes, bytes);
}

struct index_stream {
    const void* data;
    uint32_t count;
    uint32_t bytes;
    uint32_t format;
};

inline void require_indices(const index_stream& stream) {
    require_field(stream.format <= KHAOZ_GPU_INDEX_UINT32, KHAOZ_ASSETS_INDEX_FORMAT, KHAOZ_GPU_INDEX_UINT32,
                  stream.format);
    require_field(stream.count != 0, KHAOZ_ASSETS_INDEX_COUNT, 1, stream.count);
    const auto width = stream.format == KHAOZ_GPU_INDEX_UINT16 ? sizeof(uint16_t) : sizeof(uint32_t);
    require_stream(stream.data, stream.bytes, uint64_t{stream.count} * width, KHAOZ_ASSETS_INDICES,
                   KHAOZ_ASSETS_INDEX_BYTES);
}

inline uint64_t packed_rgba8(uint32_t width, uint32_t height) noexcept {
    const auto texels = uint64_t{width} * height;
    return texels > UINT64_MAX / 4u ? UINT64_MAX : texels * 4u;
}

inline std::span<const std::byte> byte_span(const void* data, uint32_t bytes) {
    return {static_cast<const std::byte*>(data), bytes};
}

} // namespace khaoz::render
