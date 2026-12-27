#pragma once

#include "../json/json_writer.hpp"
#include "map_text.hpp"
#include "patch_limits.hpp"
#include "refusal_error.hpp"
#include "surface_patch.hpp"

#include <charconv>

namespace khaoz::worlddata::map::patch_wire {

using json::writer;

inline void decimal(writer& json, std::string_view name, std::int64_t value) {
    char text[20];
    const auto end = std::to_chars(text, text + sizeof(text), value).ptr;
    json.name(name);
    json.value(std::string_view(text, static_cast<std::size_t>(end - text)));
}

template <typename T> void value(writer& json, std::string_view name, T value) {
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
    std::vector<const T*> ordered;
    ordered.reserve(items.size());
    for (const auto& item : items)
        ordered.push_back(&item);
    std::sort(ordered.begin(), ordered.end(), [&](const T* a, const T* b) {
        const auto order = compare(*a, *b);
        return order == 0 ? a < b : order < 0;
    });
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
void write_records(writer& json, std::span<const topology_record> records);

} // namespace khaoz::worlddata::map::patch_wire
