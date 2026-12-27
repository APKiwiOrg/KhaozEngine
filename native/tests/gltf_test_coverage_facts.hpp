#pragma once

#include "gltf_test_fixture_io.hpp"
#include "render/frame_math.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>

namespace khaoz::test::gltf {

template <class T, std::size_t Extent> std::uint64_t hash_values(std::span<T, Extent> values) {
    return hash_bytes(std::as_bytes(values));
}

enum class coverage_array : std::uint8_t { positions, vertices, triangles, skin, influences, occurrences, materials };

class coverage_facts {
  public:
    explicit coverage_facts(const coverage_source& source) {
        hashes_.fill(fnv_start);
        for (const auto& occurrence : source.occurrences) {
            const std::array ids{occurrence.mesh, static_cast<std::uint32_t>(occurrence.node)};
            add(coverage_array::occurrences, std::span{ids});
            add(coverage_array::occurrences, std::span{occurrence.world});
        }
        for (std::uint32_t index = 0; index < source.materials.size(); ++index) {
            const auto& row = source.materials[index];
            const auto material = row.material ? row.material->get() : UINT32_MAX;
            const std::array fields{index, material, row.opaque ? 0U : 1U};
            add(coverage_array::materials, std::span{fields});
        }
    }

    void vertex(const coverage_use& use, std::uint32_t source, std::uint32_t displayed, const render::frame_vec3& pos) {
        const std::array fields{use.mesh, use.primitive, source, static_cast<std::uint32_t>(use.node),
                                use.part, displayed};
        add(coverage_array::vertices, std::span{fields});
        add(coverage_array::positions, std::span{pos});
        ++vertices;
    }

    void triangle(const coverage_use& use, std::uint32_t local, std::uint32_t a, std::uint32_t b, std::uint32_t c) {
        const std::array fields{use.mesh, use.primitive, local, static_cast<std::uint32_t>(use.node), use.part, a, b,
                                c};
        add(coverage_array::triangles, std::span{fields});
        ++triangles;
    }

    void influence(const skinned_vertex& vertex, const coverage_influence& influence) {
        add(coverage_array::skin, std::span{&vertex, 1});
        add(coverage_array::influences, std::span{influence.joints});
        add(coverage_array::influences, std::span{influence.weights});
    }

    [[nodiscard]] std::string row() const {
        std::string result = std::to_string(vertices) + ' ' + std::to_string(triangles);
        for (const auto hash : hashes_)
            result += ' ' + hexadecimal<16>(hash);
        return result + '\n';
    }

    std::uint32_t vertices = 0;
    std::uint32_t triangles = 0;

  private:
    template <class T, std::size_t Extent> void add(coverage_array array, std::span<T, Extent> values) {
        auto& hash = hashes_[static_cast<std::size_t>(array)];
        hash = hash_bytes(std::as_bytes(values), hash);
    }

    std::array<std::uint64_t, 7> hashes_{};
};

inline std::string rigid_coverage_row(const coverage_source& source, std::span<const material_part> parts) {
    coverage_facts facts(source);
    for (const auto& use : source.uses) {
        REQUIRE(use.part < parts.size());
        const auto& part = parts[use.part].mesh;
        const auto start = facts.vertices;
        REQUIRE(use.element_count == use.triangle_count * 3);
        REQUIRE(use.first_element == use.first_triangle * 3);
        for (std::uint32_t corner = 0; corner < use.element_count; ++corner) {
            const auto displayed = part.indices.at(use.first_element + corner);
            facts.vertex(use, source.rigid_corner_indices.at(start + corner), displayed,
                         part.vertices.at(displayed).position);
        }
        for (std::uint32_t triangle = 0; triangle < use.triangle_count; ++triangle) {
            const auto a = start + 3 * triangle;
            facts.triangle(use, triangle, a, a + 1, a + 2);
        }
    }
    CHECK(facts.vertices == source.rigid_corner_indices.size());
    return facts.row();
}

inline std::string skin_coverage_row(const coverage_source& source, std::span<const skinned_part> parts) {
    coverage_facts facts(source);
    for (const auto& use : source.uses) {
        REQUIRE(use.part < parts.size());
        const auto& part = parts[use.part];
        const auto start = facts.vertices;
        for (std::uint32_t vertex = 0; vertex < use.element_count; ++vertex) {
            const auto displayed = use.first_element + vertex;
            const auto& value = part.vertices.at(displayed);
            facts.vertex(use, vertex, displayed, value.position);
            facts.influence(value, source.skin_influences.at(start + vertex));
        }
        const auto source_vertex = [&](std::uint32_t corner) {
            const auto displayed = part.indices.at(corner);
            REQUIRE(displayed >= use.first_element);
            REQUIRE(displayed - use.first_element < use.element_count);
            return start + (displayed - use.first_element);
        };
        for (std::uint32_t triangle = 0; triangle < use.triangle_count; ++triangle) {
            const auto a = 3 * (use.first_triangle + triangle);
            facts.triangle(use, triangle, source_vertex(a), source_vertex(a + 1), source_vertex(a + 2));
        }
    }
    CHECK(facts.vertices == source.skin_influences.size());
    return facts.row();
}

} // namespace khaoz::test::gltf
