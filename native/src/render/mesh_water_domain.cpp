#include "asset_checks.hpp"
#include "asset_store.hpp"
#include "water_domain_layout.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {
namespace {

using vec4 = std::array<float, 4>;

constexpr uint32_t header_bytes = sizeof(vec4);
constexpr uint32_t triangle_bytes = 3 * sizeof(vec4);

} // namespace

uint32_t water_domain_triangles(uint32_t bytes) {
    constexpr uint32_t smallest = header_bytes + triangle_bytes;
    require_field(bytes >= smallest, KHAOZ_ASSETS_VERTEX_BYTES, smallest, bytes);
    require_field(bytes <= KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES, KHAOZ_ASSETS_VERTEX_BYTES,
                  KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES, bytes);
    const uint32_t triangles = (bytes - header_bytes) / triangle_bytes;
    const uint32_t whole = header_bytes + triangles * triangle_bytes;
    require_field(bytes == whole, KHAOZ_ASSETS_VERTEX_BYTES, whole, bytes);
    return triangles;
}

void require_water_domain_header(uint32_t triangles, std::span<const std::byte> bytes, uint64_t offset) {
    const vec4 expected{static_cast<float>(KHAOZ_ASSETS_WATER_DOMAIN_VERSION), static_cast<float>(triangles)};
    constexpr std::array fields{KHAOZ_ASSETS_FORMAT, KHAOZ_ASSETS_VERTEX_COUNT, KHAOZ_ASSETS_FORMAT,
                                KHAOZ_ASSETS_FORMAT};
    require_lanes(bytes, offset, expected, fields);
}

void asset_store::attach_water_domain(resource_token token, const void* domain, uint32_t bytes) {
    auto& mesh = require_entry(meshes_, token, KHAOZ_ASSETS_MESH)->second;
    require_field(domain != nullptr, KHAOZ_ASSETS_VERTICES, 1, 0);
    require_water_domain_header(water_domain_triangles(bytes), byte_span(domain, bytes), 0);
    if (mesh.water_domain.borrow().id() != 0)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The renderer mesh already has a water domain",
                            {0, mesh.caller_key}};
    mesh.water_domain = upload(gfx::buffer_usage::structured_read, domain, bytes);
    mesh.water_domain_bytes = bytes;
}

} // namespace khaoz::render
