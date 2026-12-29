#pragma once

#include "lattice_address.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <new>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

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

/// The versions that a reader takes. No reader of a map takes more than two.
class refusal_versions {
  public:
    constexpr refusal_versions() = default;
    constexpr refusal_versions(std::int32_t only) noexcept : values_{only, 0}, size_(1) {}
    constexpr refusal_versions(std::int32_t first, std::int32_t second) noexcept : values_{first, second}, size_(2) {}

    [[nodiscard]] constexpr std::size_t size() const noexcept { return size_; }
    [[nodiscard]] constexpr std::int32_t operator[](std::size_t index) const noexcept { return values_[index]; }

  private:
    std::array<std::int32_t, 2> values_{};
    std::uint8_t size_ = 0;
};

/// Whole names in C#'s order, shared by the copies of a refusal.
using refusal_names = std::shared_ptr<const std::vector<std::string>>;

struct refusal_pose {
    double x = 0;
    double y = 0;
    double z = 0;
    double yaw_radians = 0;
    double scale = 0;
};

struct refusal {
    explicit refusal(refusal_reason code) noexcept : reason(code) {}

    refusal(const refusal& other) noexcept : reason(other.reason) {
        auto* tail = &fields_;
        for (auto* entry = other.fields_.get(); entry != nullptr; entry = entry->next.get()) {
            tail->reset(entry->copy());
            if (!*tail) {
                reason = refusal_reason::out_of_memory;
                fields_.reset();
                return;
            }
            tail = &(*tail)->next;
        }
    }

    refusal& operator=(const refusal& other) noexcept {
        if (this != &other)
            *this = refusal(other);
        return *this;
    }

    refusal(refusal&&) noexcept = default;
    refusal& operator=(refusal&&) noexcept = default;

    [[nodiscard]] bool has(refusal_field field) const noexcept { return find(field) != nullptr; }

#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    [[nodiscard]] const type& name() const noexcept { return get<type>(refusal_field::name); }                         \
    refusal& name(const type& value) noexcept { return set(refusal_field::name, value); }
#include "refusal_fields.inc"
#undef KHAOZ_MAP_FIELD

    refusal_reason reason;

  private:
    struct field_entry {
        explicit field_entry(refusal_field id) noexcept : field(id) {}
        virtual ~field_entry() = default;
        [[nodiscard]] virtual field_entry* copy() const noexcept = 0;

        refusal_field field;
        std::unique_ptr<field_entry> next;
    };

    template <typename T> struct typed_entry final : field_entry {
        typed_entry(refusal_field field_id, const T& initial) noexcept : field_entry(field_id), value(initial) {}

        [[nodiscard]] field_entry* copy() const noexcept override {
            return new (std::nothrow) typed_entry(this->field, value);
        }

        T value;
    };

    [[nodiscard]] field_entry* find(refusal_field field) const noexcept {
        for (auto* entry = fields_.get(); entry != nullptr; entry = entry->next.get()) {
            if (entry->field == field)
                return entry;
        }
        return nullptr;
    }

    template <typename T> [[nodiscard]] const T& get(refusal_field field) const noexcept {
        static const T absent{};
        const auto* entry = static_cast<const typed_entry<T>*>(find(field));
        return entry ? entry->value : absent;
    }

    template <typename T> refusal& set(refusal_field field, const T& value) noexcept {
        if (reason == refusal_reason::out_of_memory)
            return *this;
        if (auto* entry = static_cast<typed_entry<T>*>(find(field))) {
            entry->value = value;
            return *this;
        }
        auto added = std::unique_ptr<field_entry>(new (std::nothrow) typed_entry<T>(field, value));
        if (!added) {
            reason = refusal_reason::out_of_memory;
            return *this;
        }
        added->next = std::move(fields_);
        fields_ = std::move(added);
        return *this;
    }

    std::unique_ptr<field_entry> fields_;
};

/// The resolution status of an input that is invalid.
inline constexpr std::uint8_t invalid_resolution = 2;

/// "name[index]suffix", as the managed field paths read.
[[nodiscard]] refusal_text indexed_path(std::string_view name, std::int32_t index,
                                        std::string_view suffix = {}) noexcept;

} // namespace khaoz::worlddata::map
