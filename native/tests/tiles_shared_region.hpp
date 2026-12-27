#pragma once

#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "worlddata/tiles/layer.hpp"
#include "worlddata/tiles/region.hpp"
#include "worlddata/tiles/region_rows.hpp"

#include <cstddef>
#include <cstdint>
#include <functional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

// The program that measures patches uses this without a test framework, so a fault throws.
namespace khaoz::test {

/// The token of a layer and the pointer that writes it. The token goes with the object, unless a test released it.
class owned_layer {
  public:
    template <worlddata::tiles::layer_element T> explicit owned_layer(std::span<const T> values) {
        if (khaoz_tiles_layer_create(sizeof(T), static_cast<std::uint32_t>(values.size()), values.data(), &token,
                                     &data) != KHAOZ_OK)
            throw std::runtime_error("No layer");
    }
    owned_layer(owned_layer&& other) noexcept
        : token(std::exchange(other.token, 0)), data(std::exchange(other.data, nullptr)) {}
    ~owned_layer() {
        if (token != 0)
            khaoz_tiles_layer_release(token);
    }
    owned_layer(const owned_layer&) = delete;
    owned_layer& operator=(const owned_layer&) = delete;

    khaoz_status release() noexcept { return khaoz_tiles_layer_release(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
    void* data{};
};

/// The token of a block of one marker without texts, which is no layer. It goes with the object.
class owned_marker_block {
  public:
    owned_marker_block() {
        khaoz_tiles_marker_slot row{};
        row.name = row.tags = {0, KHAOZ_TILES_NO_TEXT};
        void* data = nullptr;
        if (khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_MARKERS, 1, &row, nullptr, 0, &token, &data) != KHAOZ_OK)
            throw std::runtime_error("No block of rows");
    }
    ~owned_marker_block() { khaoz_tiles_block_release(token); }
    owned_marker_block(const owned_marker_block&) = delete;
    owned_marker_block& operator=(const owned_marker_block&) = delete;

    khaoz_worldstore_token token{};
};

/// One field of some rows with its whole header.
struct wire_field {
    std::uint32_t id;
    std::string bytes;
};

inline std::uint32_t read_word(std::string_view bytes) {
    std::uint32_t value = 0;
    for (std::size_t i = 0; i < 4; ++i)
        value |= std::uint32_t{static_cast<std::uint8_t>(bytes.at(i))} << (8U * i);
    return value;
}

inline std::vector<wire_field> split_rows(std::string_view rows) {
    constexpr std::size_t header = 10;
    std::vector<wire_field> fields;
    for (auto left = rows.substr(4); !left.empty();) {
        const auto size = header + read_word(left.substr(6));
        fields.push_back({read_word(left), std::string(left.substr(0, size))});
        left.remove_prefix(size);
    }
    if (fields.size() != read_word(rows))
        throw std::runtime_error("The rows count other fields than they have");
    return fields;
}

inline std::string join_rows(const std::vector<wire_field>& fields) {
    std::string rows;
    for (unsigned i = 0; i < 4; ++i)
        rows.push_back(static_cast<char>((fields.size() >> (8U * i)) & 0xffU));
    for (const auto& field : fields)
        rows += field.bytes;
    return rows;
}

/// Changes the fields of some rows and counts them again.
inline void edit_rows(std::string& rows, const std::function<void(std::vector<wire_field>&)>& change) {
    auto fields = split_rows(rows);
    change(fields);
    rows = join_rows(fields);
}

[[nodiscard]] inline std::string without_layers(std::string rows) {
    edit_rows(rows, [](auto& fields) {
        std::erase_if(fields, [](const wire_field& field) { return field.id >= 6 && field.id <= 11; });
    });
    return rows;
}

/// One region as a shared patch names it: its rows, the table of its planes and the tokens in it.
struct shared_region {
    std::string rows;
    std::vector<khaoz_tiles_shared_plane> planes;
    std::vector<owned_layer> layers;

    explicit shared_region(const worlddata::tiles::region_block& body)
        : rows(without_layers(worlddata::tiles::encode_region_rows(body))) {
        for (const auto& plane : body.planes) {
            auto& row = planes.emplace_back();
            row.coverage = plane.coverage;
            std::size_t slot = 0;
            const auto share = [&](const auto& values) {
                const auto bit = 1U << slot;
                if (values && (plane.coverage & bit) != 0) {
                    layers.emplace_back(std::span(values->data(), values->size()));
                    std::span(row.layers)[slot] = layers.back().token;
                    row.presence = static_cast<std::uint8_t>(row.presence | bit);
                }
                ++slot;
            };
            share(plane.heights);
            share(plane.underlay);
            share(plane.overlay);
            share(plane.overlay_shape);
            share(plane.overlay_rotation);
            share(plane.settings);
        }
    }
};

} // namespace khaoz::test
