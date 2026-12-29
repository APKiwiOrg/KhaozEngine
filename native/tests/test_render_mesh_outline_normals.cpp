#include "khaoz/khaoz_assets.h"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>

namespace {

struct outline_fixture {
    std::array<float, 24> vertices{0, 0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 1, 0, 1, 0};
    std::array<std::uint32_t, 8> indices{0, 2, 7, 0, 1, 2, 0, 3};
    std::array<float, 12> normals{8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8};
    khaoz_assets_outline_part part{vertices.data(), sizeof(vertices), 4, sizeof(float) * 6,
                                   indices.data(),  sizeof(indices),  8, normals.data(),
                                   sizeof(normals)};
};

} // namespace

TEST_SUITE("RenderMeshOutlineNormals") {
    TEST_CASE("MalformedAndTrailingIndicesDoNotContributeFaces") {
        outline_fixture mesh;
        const khaoz_assets_outline_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, &mesh.part, 1};
        REQUIRE(khaoz_assets_outline_normals(&desc) == KHAOZ_OK);
        const std::array<float, 12> expected{0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 1, 0};
        CHECK(mesh.normals == expected);
    }

    TEST_CASE("AnInvalidLaterPartLeavesEveryOutputUntouched") {
        outline_fixture mesh;
        outline_fixture later;
        std::array parts{mesh.part, later.part};
        const khaoz_assets_outline_desc desc{sizeof(desc), KHAOZ_ASSETS_DESCRIPTOR_VERSION, parts.data(), 2};
        const auto original = mesh.normals;
        SUBCASE("ShortVertexStride") {
            parts[1].vertex_stride = sizeof(float) * 3;
            parts[1].vertex_bytes = std::uint64_t{parts[1].vertex_count} * parts[1].vertex_stride;
        }
        SUBCASE("ShortIndexStream") { --parts[1].index_bytes; }
        SUBCASE("ShortOutputStream") { --parts[1].normal_bytes; }
        SUBCASE("MissingOutput") { parts[1].normals = nullptr; }
        CHECK(khaoz_assets_outline_normals(&desc) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(mesh.normals == original);
        CHECK(later.normals == original);
    }
}
