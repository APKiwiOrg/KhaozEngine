#include <doctest/doctest.h>

#include "khaoz/khaoz_native.h"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Collision/Shape/MeshShape.h>

#include <array>
#include <cmath>
#include <limits>
#include <utility>
#include <vector>

namespace {

constexpr khaoz_pose identity{{0, 0, 0}, {0, 0, 0, 1}};

class SolverWorld {
  public:
    SolverWorld() {
        const khaoz_world_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, {0, 0, 0}, 4, 16, 16,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    ~SolverWorld() { khaoz_physics_world_destroy(token); }
    SolverWorld(const SolverWorld&) = delete;
    SolverWorld& operator=(const SolverWorld&) = delete;

    khaoz_token token{};
};

struct AuthoredMesh {
    std::vector<khaoz_vec3> points;
    std::vector<uint32_t> indices;
    std::vector<uint32_t> features;
};

AuthoredMesh two_triangles() {
    return {{{0, 0, 0}, {4, 0, 0}, {0, 0, 4}, {4, 0, 0}, {4, 0, 4}, {0, 0, 4}}, {0, 1, 2, 3, 4, 5}, {0, 1}};
}

JPH::RefConst<JPH::Shape> cook(const AuthoredMesh& mesh) {
    JPH::MeshShapeSettings settings;
    settings.mPerTriangleUserData = true;
    for (const auto point : mesh.points)
        settings.mTriangleVertices.emplace_back(point.x, point.y, point.z);
    for (size_t i = 0; i < mesh.features.size(); ++i)
        settings.mIndexedTriangles.emplace_back(mesh.indices[3 * i], mesh.indices[3 * i + 2], mesh.indices[3 * i + 1],
                                                0, mesh.features[i]);
    const auto result = settings.Create();
    REQUIRE(result.IsValid());
    return result.Get();
}

struct Audit {
    bool accepted;
    khaoz_shape_refusal_reason refusal;
    float error;
    size_t triangles;
};

Audit audit(const AuthoredMesh& packed, const AuthoredMesh& authored, std::vector<bool> expected, size_t count) {
    const auto shape = cook(packed);
    khaoz::physics::RepresentedGeometry geometry;
    Audit result{false, KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED, 0, 0};
    result.accepted =
        khaoz::physics::audit_mesh(static_cast<const JPH::MeshShape&>(*shape), authored.points, authored.indices,
                                   std::move(expected), count, geometry, result.error, result.refusal);
    result.triangles = geometry.triangles.size();
    return result;
}

} // namespace

TEST_SUITE("physics_mesh_audit") {
    TEST_CASE("A packed mesh that differs from its authored mesh is refused") {
        const SolverWorld solver;
        const auto intact = two_triangles();
        auto packed = intact;
        auto authored = intact;
        std::vector<bool> expected(2, true);
        size_t count = 2;
        auto refusal = KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED;

        const auto accepted = audit(intact, intact, expected, count);
        REQUIRE(accepted.accepted);
        REQUIRE(accepted.triangles == 2);

        SUBCASE("a triangle is missing") { count = 3; }
        SUBCASE("a triangle is left over") { count = 1; }
        SUBCASE("a feature is outside the authored mesh") { packed.features[1] = 2; }
        SUBCASE("a feature was dropped before cooking") { expected[1] = false; }
        SUBCASE("a feature appears twice") {
            packed.points = {{0, 0, 0}, {4, 0, 0}, {0, 0, 4}, {0, 0, 0}, {4, 0, 0}, {0, 0, 4}};
            packed.features = {0, 0};
        }
        SUBCASE("a triangle collapses on the packed grid") {
            packed.points = {{0, 0, 0}, {1, 0, 0}, {2, 0, 0.0005f}, {0, 0, 0}, {4096, 0, 0}, {0, 0, 4096}};
            authored = packed;
            refusal = KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS;
        }
        SUBCASE("a thin triangle turned over within the accepted error") {
            packed.points[1] = {2, 0, 0};
            packed.points[2] = {4, 0, -0.0004f};
            authored = packed;
            authored.points[2].z = 0.0004f;
        }
        SUBCASE("the first corner moved") { authored.points[0].y = 0.002f; }
        SUBCASE("the second corner moved") { authored.points[1].y = 0.002f; }
        SUBCASE("the third corner moved") { authored.points[2].y = 0.002f; }
        SUBCASE("the winding has no finite measure") {
            constexpr float side = 2097151.0f * 8192;
            packed.points = {{0, 0, 0}, {side, 0, 0}, {0, 0, side}, {side, 0, 0}, {side, 0, side}, {0, 0, side}};
            authored = packed;
        }

        const auto broken = audit(packed, authored, expected, count);
        CHECK_FALSE(broken.accepted);
        CHECK(broken.refusal == refusal);
    }

    TEST_CASE("A packed mesh within a millimetre is accepted with its error") {
        const SolverWorld solver;
        auto authored = two_triangles();
        authored.points[4].y = 0.0005f;
        const auto result = audit(two_triangles(), authored, {true, true}, 2);
        CHECK(result.accepted);
        CHECK(result.error >= authored.points[4].y);
        CHECK(result.error <= 0.001f);
    }

    TEST_CASE("Triangles share a seam where their separate points have equal positions") {
        const SolverWorld world;
        std::vector points{khaoz_vec3{0, 63, 0}, khaoz_vec3{7, 0, 0},  khaoz_vec3{7, 0, 2},
                           khaoz_vec3{7, 0, 0},  khaoz_vec3{16, 0, 0}, khaoz_vec3{7, 0, 2}};
        uint32_t feature = 1;
        float z = 1;
        SUBCASE("equal coordinates") {}
        SUBCASE("a zero with the other sign") { points[3].y = points[5].y = -0.0f; }
        SUBCASE("one corner a single step away") {
            points[5].z = std::nextafter(points[5].z, std::numeric_limits<float>::infinity());
            feature = 0;
        }
        SUBCASE("only one corner in common") {
            points[4] = {16, 0, 0};
            points[5] = {16, 0, 2};
            feature = 0;
            z = 0;
        }

        constexpr std::array<uint32_t, 6> indices{0, 1, 2, 3, 4, 5};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, uint32_t(points.size()), 0, uint32_t(indices.size()),
                                         identity,         {}};
        const khaoz_shape_desc desc{&leaf, points.data(),           indices.data(),
                                    1,     uint32_t(points.size()), uint32_t(indices.size())};
        const khaoz_body_install body{1, identity, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &body, &installed, &error) == KHAOZ_OK);

        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{7, 64, z}, identity.orientation}, {0, -1, 0}, 80, 0, 0};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_FEATURE) != 0);
        CHECK(hit.feature_id == feature);
        CHECK((hit.normal.y == 1) == (feature == 1));
    }
}
