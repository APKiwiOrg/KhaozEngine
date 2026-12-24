#include "asset_checks.hpp"
#include "asset_store.hpp"

#include <array>
#include <bit>
#include <cstring>

namespace khaoz::render {
namespace {

using vec4 = std::array<float, 4>;

constexpr uint32_t header_bytes = sizeof(vec4);
constexpr uint32_t triangle_bytes = 3 * sizeof(vec4);

} // namespace

void asset_store::attach_water_domain(resource_token token, const void* domain, uint32_t bytes) {
    auto& mesh = require_entry(meshes_, token, KHAOZ_ASSETS_MESH)->second;
    require_field(domain != nullptr, KHAOZ_ASSETS_VERTICES, 1, 0);
    constexpr uint32_t smallest = header_bytes + triangle_bytes;
    require_field(bytes >= smallest, KHAOZ_ASSETS_VERTEX_BYTES, smallest, bytes);
    require_field(bytes <= KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES, KHAOZ_ASSETS_VERTEX_BYTES,
                  KHAOZ_ASSETS_WATER_DOMAIN_MAX_BYTES, bytes);
    const uint32_t triangles = (bytes - header_bytes) / triangle_bytes;
    const uint32_t whole = header_bytes + triangles * triangle_bytes;
    require_field(bytes == whole, KHAOZ_ASSETS_VERTEX_BYTES, whole, bytes);

    vec4 header{};
    std::memcpy(header.data(), domain, sizeof(header));
    const vec4 expected{static_cast<float>(KHAOZ_ASSETS_WATER_DOMAIN_VERSION), static_cast<float>(triangles)};
    constexpr std::array fields{KHAOZ_ASSETS_FORMAT, KHAOZ_ASSETS_VERTEX_COUNT, KHAOZ_ASSETS_FORMAT,
                                KHAOZ_ASSETS_FORMAT};
    for (std::size_t lane = 0; lane < header.size(); ++lane)
        require_field(header[lane] == expected[lane], fields[lane], std::bit_cast<uint32_t>(expected[lane]),
                      std::bit_cast<uint32_t>(header[lane]));
    if (mesh.water_domain.borrow().id() != 0)
        throw asset_failure{KHAOZ_ERROR_INVALID_ARGUMENT,
                            KHAOZ_ASSETS_REASON_DUPLICATE_KEY,
                            "The renderer mesh already has a water domain",
                            {0, mesh.caller_key}};
    mesh.water_domain = upload(gfx::buffer_usage::structured_read, domain, bytes);
    mesh.water_domain_bytes = bytes;
}

} // namespace khaoz::render
