#pragma once

#include "scene_witness.hpp"

#include <cstdint>
#include <string>
#include <vector>

namespace khaoz::worlddata::map {

/// What a new string of this size adds outside itself. The bound holds for the three standard libraries.
constexpr std::uint64_t new_text_bytes(std::size_t size) noexcept { return size < 16 ? 0 : size + 16; }

/// What a string holds outside itself, with the room that it keeps free.
inline std::uint64_t text_bytes(const std::string& text) noexcept {
    return text.capacity() == std::string().capacity() ? 0 : text.capacity() + 1;
}

/// A list with the places that it keeps free.
template <typename Row> std::uint64_t list_bytes(const std::vector<Row>& rows) noexcept {
    return rows.capacity() * sizeof(Row);
}

inline std::uint64_t text_list_bytes(const std::vector<std::string>& rows) noexcept {
    auto bytes = list_bytes(rows);
    for (const auto& row : rows)
        bytes += text_bytes(row);
    return bytes;
}

/// What a witness holds outside itself.
inline std::uint64_t witness_bytes(const scene_witness& witness) noexcept {
    auto bytes = text_bytes(witness.closure_hash) + text_bytes(witness.generation) + text_bytes(witness.scope_digest);
    for (const auto* keys : {&witness.required, &witness.present, &witness.known_empty, &witness.unavailable}) {
        bytes += list_bytes(*keys);
        for (const auto& key : *keys)
            bytes += text_bytes(key.kind) + text_bytes(key.id);
    }
    return bytes;
}

} // namespace khaoz::worlddata::map
