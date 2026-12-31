#pragma once

#include "khaoz/khaoz_worldstore.h"

#include <concepts>
#include <cstdint>
#include <memory>
#include <mutex>
#include <unordered_map>
#include <utility>

namespace khaoz::worlddata {

enum class token_kind : uint64_t {
    tile_live_map = 0x5700005000000000ULL,
    tile_save_plan = 0x5700006000000000ULL,
    tile_save_lock = 0x5700007000000000ULL,
    document = 0x5700008000000000ULL,
    lease = 0x5700009000000000ULL,
    detail = 0x570000a000000000ULL,
    collision = 0x570000b000000000ULL,
    clearance_plan = 0x570000c000000000ULL,
    clearance_result = 0x570000d000000000ULL,
    layer = 0x570000e000000000ULL,
    map_document = 0x4d00008000000000ULL,
    map_lease = 0x4d00009000000000ULL,
    map_refusal = 0x4d0000a000000000ULL,
    prepared_window = 0x4d0000b000000000ULL,
    tile_file = 0x570000f000000000ULL,
    tile_bake_edit = 0x5730008000000000ULL,
    tile_map_surface = 0x5730009000000000ULL,
    nav_map = 0x5710008000000000ULL,
    nav_search = 0x5710009000000000ULL,
    nav_blocks = 0x571000a000000000ULL,
    nav_world = 0x571000b000000000ULL,
    nav_budget = 0x571000c000000000ULL,
    nav_route = 0x571000d000000000ULL,
    nav_drop = 0x571000e000000000ULL,
};

struct token_emplace {
    void operator()(auto& live, uint64_t id, const auto& value) const { live.emplace(id, value); }
};

template <class T, token_kind Kind, class Emplace = token_emplace> class token_table {
  public:
    token_table() = default;

    token_table(uint64_t first_id, Emplace emplace)
        requires(!std::same_as<Emplace, token_emplace>)
        : emplace_(std::move(emplace)), next_(first_id) {}

    khaoz_status insert(std::shared_ptr<T> value, khaoz_worldstore_token& token) {
        token = 0;
        std::scoped_lock lock(mutex_);
        if (next_ > max_identity)
            return KHAOZ_ERROR_UNSUPPORTED;
        // Keep the input alive until unlock even if emplace unwinds after copying it.
        emplace_(live_, next_, std::as_const(value));
        token = tag | next_;
        ++next_;
        return KHAOZ_OK;
    }

    khaoz_status acquire(khaoz_worldstore_token token, std::shared_ptr<T>& value) {
        if (const auto status = check(token); status != KHAOZ_OK)
            return status;
        std::shared_ptr<T> acquired;
        {
            std::scoped_lock lock(mutex_);
            const auto found = live_.find(token & max_identity);
            if (found == live_.end())
                return KHAOZ_ERROR_STALE_HANDLE;
            acquired = found->second;
        }
        value = std::move(acquired);
        return KHAOZ_OK;
    }

    khaoz_status fill_reserved(khaoz_worldstore_token token, std::shared_ptr<T> value) {
        if (const auto status = check(token); status != KHAOZ_OK)
            return status;
        std::scoped_lock lock(mutex_);
        const auto found = live_.find(token & max_identity);
        if (found == live_.end())
            return KHAOZ_ERROR_STALE_HANDLE;
        if (found->second)
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        found->second = std::move(value);
        return KHAOZ_OK;
    }

    khaoz_status erase(khaoz_worldstore_token token) {
        if (const auto status = check(token); status != KHAOZ_OK)
            return status;
        typename decltype(live_)::node_type retired;
        {
            std::scoped_lock lock(mutex_);
            retired = live_.extract(token & max_identity);
        }
        return retired.empty() ? KHAOZ_ERROR_STALE_HANDLE : KHAOZ_OK;
    }

  private:
    static khaoz_status check(khaoz_worldstore_token token) noexcept {
        if (token == 0)
            return KHAOZ_ERROR_STALE_HANDLE;
        return (token & ~max_identity) == tag ? KHAOZ_OK : KHAOZ_ERROR_WRONG_KIND;
    }

    // Bits 36 to 39 distinguish worldstore kinds from physics token kinds, which end at 4.
    static constexpr uint64_t max_identity = (uint64_t{1} << 36u) - 1u;
    static constexpr uint64_t tag = static_cast<uint64_t>(Kind);
    static_assert(((tag >> 36u) & 0xfu) > 4u);
    std::mutex mutex_;
    std::unordered_map<uint64_t, std::shared_ptr<T>> live_;
    Emplace emplace_{};
    uint64_t next_ = 1;
};

} // namespace khaoz::worlddata
