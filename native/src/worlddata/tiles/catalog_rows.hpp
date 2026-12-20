#pragma once

#include "catalog.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] std::string encode_catalog_rows(const catalog_data& value, size_t* archetype_offset = nullptr);
[[nodiscard]] inline std::string encode_catalog_rows(const catalog_block& value) {
    return encode_catalog_rows(value.rows());
}
[[nodiscard]] bool decode_catalog_rows(std::string_view bytes, catalog_block& value);

} // namespace khaoz::worlddata::tiles
