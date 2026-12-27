#pragma once

#include "lattice_address.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <string_view>

namespace khaoz::worlddata::map {

enum class refusal_reason : std::uint16_t {
#define KHAOZ_MAP_REFUSAL(managed, name, number) name = (number),
#include "refusal_reasons.inc"
#undef KHAOZ_MAP_REFUSAL
    out_of_memory = std::numeric_limits<std::uint16_t>::max(),
};

enum class refusal_field : std::uint8_t {
#define KHAOZ_MAP_FIELD(type, name) name,
#include "refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
    count,
};

class refusal_text {
  public:
    static constexpr std::size_t capacity = 192;

    refusal_text() = default;
    refusal_text(const char* value) noexcept : refusal_text(std::string_view(value)) {}
    refusal_text(std::string_view value) noexcept : truncated_(value.size() > capacity) {
        auto count = std::min(value.size(), capacity);
        if (truncated_) {
            while (count > 0 && (static_cast<unsigned char>(value[count]) & 0xc0U) == 0x80U)
                --count;
        }
        if (count != 0)
            std::copy_n(value.begin(), count, bytes_.begin());
        size_ = static_cast<std::uint8_t>(count);
    }

    [[nodiscard]] std::string_view view() const noexcept { return {bytes_.data(), size_}; }
    [[nodiscard]] bool truncated() const noexcept { return truncated_; }

  private:
    std::array<char, capacity> bytes_{};
    std::uint8_t size_ = 0;
    bool truncated_ = false;
};

struct patch_key_view {
    std::string_view surface_id;
    std::int64_t slot_x;
    std::int64_t slot_z;

    bool operator==(const patch_key_view&) const noexcept = default;
};

struct refusal_key {
    refusal_text surface_id;
    std::int64_t slot_x = 0;
    std::int64_t slot_z = 0;

    refusal_key() = default;
    refusal_key(patch_key_view key) noexcept : surface_id(key.surface_id), slot_x(key.slot_x), slot_z(key.slot_z) {}
};

using refusal_versions = std::array<std::int32_t, 1>;

struct refusal {
    explicit refusal(refusal_reason code) noexcept : reason(code) {}

    [[nodiscard]] bool has(refusal_field field) const noexcept { return (presence_ & bit(field)) != 0; }

#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    [[nodiscard]] const type& name() const noexcept { return name##_; }                                                \
    refusal& name(type value) noexcept {                                                                               \
        name##_ = value;                                                                                               \
        presence_ |= bit(refusal_field::name);                                                                         \
        return *this;                                                                                                  \
    }
#include "refusal_fields.inc"
#undef KHAOZ_MAP_FIELD

    refusal_reason reason;

  private:
    static_assert(static_cast<unsigned>(refusal_field::count) <= 64);

    static constexpr std::uint64_t bit(refusal_field field) noexcept {
        return field < refusal_field::count ? std::uint64_t{1} << static_cast<unsigned>(field) : 0;
    }

    std::uint64_t presence_ = 0;
#define KHAOZ_MAP_FIELD(type, name) type name##_{};
#include "refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
};

/// The resolution status of an input that is invalid.
inline constexpr std::uint8_t invalid_resolution = 2;

/// "name[index]suffix", as the managed field paths read.
[[nodiscard]] refusal_text indexed_path(std::string_view name, std::int32_t index,
                                        std::string_view suffix = {}) noexcept;

} // namespace khaoz::worlddata::map
