#include "refusal_record.hpp"

#include "khaoz/khaoz_map.h"

#include <bit>
#include <cstdint>
#include <stdexcept>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

class record_writer {
  public:
    explicit record_writer(refusal_reason reason) {
        number(static_cast<std::uint32_t>(reason));
        number(std::uint32_t{0});
    }

    template <typename Value> void field(std::string_view name, const Value& value) {
        const auto start = bytes_.size();
        byte(0);
        byte(static_cast<std::uint8_t>(name.size()));
        number(std::uint32_t{0});
        bytes_.append(name);
        const auto content = bytes_.size();
        bytes_[start] = static_cast<char>(write(value));
        overwrite(start + 2, size(bytes_.size() - content));
        overwrite(sizeof(std::uint32_t), ++fields_);
    }

    [[nodiscard]] std::string take() { return std::move(bytes_); }

  private:
    static std::uint32_t size(std::size_t count) {
        if (count > std::numeric_limits<std::uint32_t>::max())
            throw std::length_error("a field of a refusal has no place in its record");
        return static_cast<std::uint32_t>(count);
    }

    void byte(std::uint8_t value) { bytes_.push_back(static_cast<char>(value)); }

    void number(std::unsigned_integral auto value) {
        for (std::size_t i = 0; i < sizeof(value); ++i)
            byte(static_cast<std::uint8_t>(value >> (8 * i)));
    }

    void overwrite(std::size_t at, std::uint32_t value) {
        for (std::size_t i = 0; i < sizeof(value); ++i)
            bytes_[at + i] = static_cast<char>(static_cast<std::uint8_t>(value >> (8 * i)));
    }

    void integer(std::int64_t value) { number(static_cast<std::uint64_t>(value)); }
    void real(double value) { number(std::bit_cast<std::uint64_t>(value)); }

    khaoz_map_field_kind write(const refusal_text& value) {
        bytes_.append(value.view());
        return value.truncated() ? KHAOZ_MAP_FIELD_CUT_TEXT : KHAOZ_MAP_FIELD_TEXT;
    }

    khaoz_map_field_kind write(std::int64_t value) {
        integer(value);
        return KHAOZ_MAP_FIELD_INTEGER;
    }

    khaoz_map_field_kind write(std::int32_t value) { return write(std::int64_t{value}); }
    khaoz_map_field_kind write(std::uint8_t value) { return write(std::int64_t{value}); }

    khaoz_map_field_kind write(double value) {
        real(value);
        return KHAOZ_MAP_FIELD_NUMBER;
    }

    khaoz_map_field_kind write(const refusal_key& value) {
        integer(value.slot_x);
        integer(value.slot_z);
        bytes_.append(value.surface_id.view());
        return value.surface_id.truncated() ? KHAOZ_MAP_FIELD_CUT_PATCH : KHAOZ_MAP_FIELD_PATCH;
    }

    khaoz_map_field_kind write(const lattice_address& value) {
        integer(value.x);
        integer(value.z);
        integer(value.denominator);
        return KHAOZ_MAP_FIELD_ADDRESS;
    }

    khaoz_map_field_kind write(const refusal_versions& value) {
        for (std::size_t i = 0; i < value.size(); ++i)
            integer(value[i]);
        return KHAOZ_MAP_FIELD_INTEGERS;
    }

    khaoz_map_field_kind write(const refusal_pose& value) {
        for (const auto part : {value.x, value.y, value.z, value.yaw_radians, value.scale})
            real(part);
        return KHAOZ_MAP_FIELD_POSE;
    }

    khaoz_map_field_kind write(const refusal_names& value) {
        for (const auto& name : *value) {
            number(size(name.size()));
            bytes_.append(name);
        }
        return KHAOZ_MAP_FIELD_TEXTS;
    }

    std::string bytes_;
    std::uint32_t fields_ = 0;
};

} // namespace

std::string refusal_record(const refusal& error) {
    record_writer record(error.reason);
#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    static_assert(sizeof(#name) - 1 <= std::numeric_limits<std::uint8_t>::max());                                      \
    if (error.has(refusal_field::name))                                                                                \
        record.field(#name, error.name());
#include "refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
    return record.take();
}

} // namespace khaoz::worlddata::map
