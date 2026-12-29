#pragma once

#include "worlddata/common/sha256.hpp"
#include "worlddata/map/terrain_mesh.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <iomanip>
#include <span>
#include <sstream>
#include <string>

namespace map_terrain_mesh_trace {
using namespace khaoz::worlddata::map;

inline std::string mesh_digest(std::span<const terrain_vertex> vertices, std::span<const std::uint32_t> indices,
                               std::span<const terrain_triangle_row> triangles) {
    std::ostringstream out;
    for (std::size_t i = 0; i < vertices.size(); ++i) {
        const auto& vertex = vertices[i];
        const auto& material = triangles[i / 3];
        for (const auto value : {vertex.position.x, vertex.position.y, vertex.position.z, vertex.normal.x,
                                 vertex.normal.y, vertex.normal.z, 1.0F - vertex.blend})
            out << std::hex << std::setw(8) << std::setfill('0') << std::bit_cast<std::uint32_t>(value);
        out << std::dec << '|' << material.underlay << '|' << material.overlay << '\n';
    }
    for (const auto index : indices)
        out << index << ',';
    for (const auto& triangle : triangles) {
        const auto& key = triangle.face;
        out << '|' << key.owner << ',';
        if (const auto patch = key.patch)
            out << patch->surface_id << ',' << patch->slot_x << ',' << patch->slot_z;
        else
            out << "-,,";
        out << ',' << key.primitive << ',' << static_cast<unsigned>(key.parent) << ',' << key.child << ','
            << static_cast<unsigned>(key.side);
    }
    const auto contents = out.str();
    std::ostringstream hex;
    for (const auto value : khaoz::worlddata::sha256(std::as_bytes(std::span(contents))))
        hex << std::hex << std::setw(2) << std::setfill('0') << std::to_integer<unsigned>(value);
    return hex.str();
}

} // namespace map_terrain_mesh_trace
