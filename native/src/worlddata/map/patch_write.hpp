#pragma once

#include "../json/json_writer.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "normal_form.hpp"

#include "patch_limits.hpp"
#include "refusal_error.hpp"
#include "surface_patch.hpp"
#include <type_traits>

namespace khaoz::worlddata::map::patch_wire {

class writer {
  public:
    explicit writer(json::writer& destination) noexcept : destination_(&destination) {}
    writer(form_writer& primitives, std::size_t& bytes) noexcept : primitives_(&primitives), bytes_(&bytes) {}

    [[nodiscard]] std::size_t bytes_written() const noexcept {
        return destination_ != nullptr ? destination_->bytes_written() : *bytes_;
    }
    void begin_object();
    void end_object();
    void begin_array();
    void end_array();
    void name(std::string_view key);
    void base64_value(byte_span bytes);

    template <typename T> void value(T input) {
        if (destination_ != nullptr) {
            destination_->value(input);
        } else {
            before_value();
            if constexpr (std::is_same_v<T, std::nullptr_t>)
                primitives_->null();
            else if constexpr (std::is_same_v<T, std::string_view>)
                primitives_->text(input);
            else if constexpr (std::is_same_v<T, float>)
                primitives_->number(input);
            else
                primitives_->integer(input);
            primitives_->flush();
        }
    }

  private:
    struct level {
        bool object;
        bool first = true;
    };
    void before_value();
    void separator();
    void begin(bool object);
    void end();

    json::writer* destination_ = nullptr;
    form_writer* primitives_ = nullptr;
    std::size_t* bytes_ = nullptr;
    std::vector<level> stack_;
};

inline void decimal(writer& json, std::string_view name, std::int64_t value) {
    with_signed_decimal(value, [&](std::string_view text) {
        json.name(name);
        json.value(text);
    });
}

template <typename Writer, typename T> void value(Writer& json, std::string_view name, T value) {
    json.name(name);
    json.value(value);
}

/// Refuses what C#'s writer refuses at this point. Only the byte count in the refusal can differ.
inline void checkpoint(const writer& json) {
    if (const auto limit = check_patch_encoded_size(json.bytes_written()))
        reject(*limit);
}

template <typename T, typename Emit>
void list(writer& json, std::string_view name, std::span<const T> items, Emit emit) {
    json.name(name);
    json.begin_array();
    for (const auto& item : items)
        emit(json, item);
    json.end_array();
}

/// C#'s WriteArray checks the size after every 64 entries and at the end of the list.
template <typename Emit> auto counted(const writer& json, Emit emit) {
    return [&json, emit, count = std::size_t{0}](writer& w, const auto& item) mutable {
        emit(w, item);
        if (++count % 64 == 0)
            checkpoint(json);
    };
}

template <typename T, typename Emit>
void checked_list(writer& json, std::string_view name, std::span<const T> items, Emit emit) {
    list(json, name, items, counted(json, emit));
    checkpoint(json);
}

template <typename T, typename Compare, typename Emit>
void ordered_list(writer& json, std::string_view name, std::span<const T> items, Compare compare, Emit emit) {
    const auto ordered = stable_row_order(items, compare);
    json.name(name);
    json.begin_array();
    for (const auto* item : ordered)
        emit(json, *item);
    json.end_array();
}

template <typename T, typename Compare, typename Emit>
void checked_ordered_list(writer& json, std::string_view name, std::span<const T> items, Compare compare, Emit emit) {
    ordered_list(json, name, items, compare, counted(json, emit));
    checkpoint(json);
}

template <typename T> int compare(T a, T b) noexcept { return a < b ? -1 : b < a ? 1 : 0; }

void wire_count(std::size_t count, std::size_t minimum_item_bytes);
void write_key(writer& json, patch_key_view key);
void write_address(writer& json, lattice_address address);
void write_water_domain(writer& json, const water_domain& domain);
void write_record(writer& json, const topology_record& record);
void write_records(writer& json, std::span<const topology_record> records);

inline void write_key(json::writer& json, patch_key_view key) {
    writer out(json);
    write_key(out, key);
}

inline void write_record(json::writer& json, const topology_record& record) {
    writer out(json);
    write_record(out, record);
}

[[nodiscard]] std::size_t measure_patch(const fp::FpScope& scope, const surface_patch& patch);
[[nodiscard]] std::size_t measure_record(const fp::FpScope& scope, const surface_patch& envelope);

} // namespace khaoz::worlddata::map::patch_wire
