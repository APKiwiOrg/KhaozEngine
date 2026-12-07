#include <doctest/doctest.h>

#include "khaoz/khaoz_native.h"
#include "physics/shapes/box_face_query.hpp"
#include "physics/shapes/mesh_cast_clearance.hpp"
#include "physics/world/fp_scope.hpp"
#include "physics/world/world.hpp"

#include <Jolt/Physics/Collision/BroadPhase/BroadPhaseQuery.h>
#include <Jolt/Physics/Collision/Shape/MeshShape.h>
#include <Jolt/Physics/Collision/Shape/StaticCompoundShape.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <limits>
#include <memory>
#include <shared_mutex>
#include <span>

namespace {

constexpr khaoz_pose identity{{0, 0, 0}, {0, 0, 0, 1}};

class ShapeWorld {
  public:
    explicit ShapeWorld(uint32_t body_capacity = 16) {
        const khaoz_world_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION, {0, 0, 0}, body_capacity, 64, 64,
                                    1024 * 1024,  KHAOZ_WORKER_SINGLE};
        REQUIRE(khaoz_physics_world_create(&desc, &token) == KHAOZ_OK);
    }
    ~ShapeWorld() { khaoz_physics_world_destroy(token); }
    ShapeWorld(const ShapeWorld&) = delete;
    ShapeWorld& operator=(const ShapeWorld&) = delete;

    khaoz_token token{};
};

khaoz_body_install body(uint64_t id, khaoz_pose pose = identity) {
    return {id, pose, KHAOZ_MOBILITY_STATIC, 1, 1, 0, 0};
}

khaoz_installed_shape add_leaves(const ShapeWorld& world, const khaoz_body_install& install,
                                 std::span<const khaoz_shape_leaf_desc> leaves) {
    const khaoz_shape_desc desc{leaves.data(), nullptr, nullptr, uint32_t(leaves.size()), 0, 0};
    khaoz_installed_shape result{};
    khaoz_operation_error error{};
    REQUIRE(khaoz_physics_install_shape(world.token, &desc, &install, &result, &error) == KHAOZ_OK);
    return result;
}

khaoz_installed_shape add_box(const ShapeWorld& world, const khaoz_body_install& install, khaoz_vec3 half = {1, 1, 1}) {
    const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, half};
    return add_leaves(world, install, std::span(&leaf, 1));
}

khaoz_selection shifted_compound(const ShapeWorld& world, float shift) {
    const std::array leaves{
        khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{shift, 0, 0}, identity.orientation}, {1, 1, 1}},
        khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{-shift, 8, 0}, identity.orientation}, {1, 1, 1}},
    };
    const auto placed = add_leaves(world, body(1, {{2048, 0, 0}, identity.orientation}), leaves);
    return {nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
}

struct BalancedCompound {
    float offset;
    khaoz_vec3 half;
    float first_z = 0;
    float pair_gap = 8;
};

khaoz_installed_shape add_balanced_compound(const ShapeWorld& world, const BalancedCompound& shape) {
    std::array<khaoz_shape_leaf_desc, 12> leaves{};
    for (size_t i = 0; i < leaves.size() / 2; ++i) {
        const float z = i == 0 ? shape.first_z : 16 * static_cast<float>(i);
        leaves[2 * i] = {KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{shape.offset, 0, z}, identity.orientation}, shape.half};
        leaves[2 * i + 1] = {
            KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{-shape.offset, 0, -z - shape.pair_gap}, identity.orientation}, shape.half};
    }
    return add_leaves(world, body(1, {{-shape.offset, 0, 0}, identity.orientation}), leaves);
}

// A capsule turned half a revolution about X is the same solid, and only the upright one takes the face path.
khaoz_query_result jolt_result(const ShapeWorld& world, const khaoz_selection& selection, khaoz_query request) {
    request.pose.orientation = {1, 0, 0, 0};
    khaoz_query_result hit{};
    khaoz_counts counts{};
    REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
    return hit;
}

void check_keeps_jolt_result(const ShapeWorld& world, const khaoz_selection& selection, const khaoz_query& request) {
    const auto expected = jolt_result(world, selection, request);
    khaoz_query_result hit{};
    khaoz_counts counts{};
    REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
    CHECK(hit.fields == expected.fields);
    CHECK(hit.leaf_id == expected.leaf_id);
    CHECK(hit.distance == expected.distance);
}

class CountBodies final : public JPH::CollideShapeBodyCollector {
  public:
    void AddHit(const JPH::BodyID&) override { ++count; }

    uint32_t count = 0;
};

uint32_t box_face_candidates(const ShapeWorld& world, const khaoz_query& request) {
    std::shared_ptr<khaoz::physics::World> owner;
    REQUIRE(khaoz::physics::World::acquire(world.token, owner) == KHAOZ_OK);
    const std::shared_lock lock(owner->mutex);
    const khaoz::physics::FpScope fp;
    const auto probe = khaoz::physics::BoxFaceProbe::make(request, 0.5f * request.length);
    CountBodies bodies;
    if (probe)
        owner->physics().GetBroadPhaseQuery().CollideAABox(probe->search_bounds(), bodies);
    REQUIRE(probe.has_value());
    return bodies.count;
}

void check_compound_face(const ShapeWorld& world, uint64_t generation, khaoz_vec3 face, float penetration_x) {
    const khaoz_selection selection{nullptr, generation, 0, KHAOZ_MOBILITY_STATIC, 0};
    const khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP,
                            0,
                            {{face.x + 0.5f, face.y, face.z}, identity.orientation},
                            {-1, 0, 0},
                            0.25f,
                            0.25f,
                            0.5f};
    auto penetration = sweep;
    penetration.kind = KHAOZ_QUERY_CAPSULE_PENETRATION;
    penetration.pose.position.x = penetration_x;
    const std::array requests{sweep, penetration};
    std::array<khaoz_query_result, 2> hits{};
    khaoz_counts counts{};
    REQUIRE(khaoz_physics_query(world.token, &selection, requests.data(), 2, hits.data(), 2, &counts) == KHAOZ_OK);
    for (const auto& hit : hits) {
        CHECK((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.leaf_id == 0);
        CHECK(hit.normal.x == 1);
        CHECK(hit.normal.y == 0);
        CHECK(hit.normal.z == 0);
    }
    CHECK(hits[0].distance == sweep.max_distance);
    CHECK(hits[1].distance == (face.x + sweep.radius) - penetration.pose.position.x);
}

void check_only_existing_leaf(const ShapeWorld& world, const khaoz_installed_shape& existing) {
    khaoz_counts counts{};
    khaoz_leaf_bounds row{};
    REQUIRE(khaoz_physics_read(world.token, existing.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &row, 1, &counts) ==
            KHAOZ_OK);
    REQUIRE(counts.written == 1);
    CHECK(row.shape == existing.shape);
    CHECK(row.generation == existing.generation);
}

} // namespace

TEST_SUITE("physics_shapes") {
    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2142
    TEST_CASE("Packed mesh seam rays retain the witness and select the more opposed incident triangle") {
        ShapeWorld world;
        const std::array points{khaoz_vec3{0, 63, 0}, khaoz_vec3{7, 0, 0}, khaoz_vec3{7, 0, 2}, khaoz_vec3{16, 0, 0}};
        const std::array<uint32_t, 6> indices{0, 1, 2, 1, 3, 2};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, uint32_t(points.size()), 0, uint32_t(indices.size()),
                                         identity,         {}};
        const khaoz_shape_desc desc{&leaf, points.data(),           indices.data(),
                                    1,     uint32_t(points.size()), uint32_t(indices.size())};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        const auto target = body(1);
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &target, &installed, &error) == KHAOZ_OK);

        khaoz_counts counts{};
        std::array<khaoz_geometry_triangle, 2> triangles{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_TRIANGLE, triangles.data(),
                                             uint32_t(triangles.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == triangles.size());
        khaoz_leaf_evidence evidence{};
        REQUIRE(khaoz_physics_read(world.token, installed.generation, KHAOZ_RECORD_LIVE_LEAF_EVIDENCE, &evidence, 1,
                                   &counts) == KHAOZ_OK);
        const float packed_edge = triangles[0].b.x;
        REQUIRE(packed_edge > points[1].x);
        CHECK(packed_edge - points[1].x <= evidence.authored_drift);
        const float exterior = packed_edge - 2 * evidence.authored_drift;
        REQUIRE(packed_edge - exterior > evidence.authored_drift);

        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const auto cast = [&](float x) {
            const khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{x, 64, 1}, identity.orientation}, {0, -1, 0}, 80, 0, 0};
            khaoz_query_result hit{};
            REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
            REQUIRE((hit.fields & KHAOZ_HIT_FEATURE) != 0);
            CHECK(hit.logical_id == target.logical_id);
            CHECK(hit.leaf_id == 0);
            return hit;
        };

        SUBCASE("authored seam") {
            const auto hit = cast(points[1].x);
            CHECK(hit.feature_id == triangles[1].feature_id);
            CHECK(hit.normal.y == 1);
            CHECK(hit.witness.y > triangles[1].a.y);
            CHECK(hit.distance < 64);
        }
        SUBCASE("interior and outside the drift bound") {
            const auto interior = cast(5);
            const auto outside = cast(exterior);
            CHECK(interior.feature_id == triangles[0].feature_id);
            CHECK(outside.feature_id == interior.feature_id);
            CHECK(outside.normal.x == interior.normal.x);
            CHECK(outside.normal.y == interior.normal.y);
            CHECK(outside.normal.z == interior.normal.z);
        }
    }

    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2141
    TEST_CASE("Box rays report their entry face at a shared edge or corner") {
        ShapeWorld world;
        khaoz_installed_shape installed{};
        khaoz_vec3 origin{};
        khaoz_vec3 direction{0, -1, 0};
        float range = 80;
        uint32_t leaf = 0;
        constexpr khaoz_vec3 half{1, 0.6f, 1};
        SUBCASE("top edge") {
            installed = add_box(world, body(1), half);
            origin = {1, 40, 0};
        }
        SUBCASE("top corner") {
            installed = add_box(world, body(1), half);
            origin = {1, 40, 1};
        }
        SUBCASE("quarter turn") {
            constexpr khaoz_quat quarter{0, 0.70710677f, 0, 0.70710677f};
            installed = add_box(world, body(1, {{0, 0, 0}, quarter}), {1, half.y, 2});
            origin = {1, 40, -1};
        }
        SUBCASE("compound child") {
            const std::array children{
                khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{-4, 0, 0}, identity.orientation}, half},
                khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{4, 0, 0}, identity.orientation}, half},
            };
            installed = add_leaves(world, body(1), children);
            origin = {5, 40, 0};
            leaf = 1;
        }
        SUBCASE("oblique entry against two faces") {
            installed = add_box(world, body(1), half);
            origin = {4, 4.6f, 0};
            direction = {-0.6f, -0.8f, 0};
            range = 10;
        }
        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query ray{KHAOZ_QUERY_RAY, 0, {origin, identity.orientation}, direction, range, 0, 0};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.leaf_id == leaf);
        CHECK(hit.normal.x == 0);
        CHECK(hit.normal.y == 1);
        CHECK(hit.normal.z == 0);
    }

    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2141
    TEST_CASE("Hull rays report the entry plane selected by their direction") {
        ShapeWorld world;
        const std::array points{
            khaoz_vec3{-1, -1, -1}, khaoz_vec3{1, -1, -1}, khaoz_vec3{-1, 1, -1}, khaoz_vec3{1, 1, -1},
            khaoz_vec3{-1, -1, 1},  khaoz_vec3{1, -1, 1},  khaoz_vec3{-1, 1, 1},  khaoz_vec3{1, 1, 1},
        };
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_HULL, 0, uint32_t(points.size()), 0, 0, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), nullptr, 1, uint32_t(points.size()), 0};
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        const auto target = body(1);
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &target, &installed, &error) == KHAOZ_OK);
        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const std::array rays{
            khaoz_query{KHAOZ_QUERY_RAY, 0, {{3, 1, 1}, identity.orientation}, {-1, 0, 0}, 4, 0, 0},
            khaoz_query{KHAOZ_QUERY_RAY, 0, {{1, 3, 1}, identity.orientation}, {0, -1, 0}, 4, 0, 0},
            khaoz_query{KHAOZ_QUERY_RAY, 0, {{1, 1, 3}, identity.orientation}, {0, 0, -1}, 4, 0, 0},
        };
        std::array<khaoz_query_result, rays.size()> hits{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, rays.data(), uint32_t(rays.size()), hits.data(),
                                    uint32_t(hits.size()), &counts) == KHAOZ_OK);
        for (size_t i = 0; i < hits.size(); ++i) {
            REQUIRE((hits[i].fields & KHAOZ_HIT_NORMAL) != 0);
            CHECK(hits[i].normal.x == -rays[i].direction.x);
            CHECK(hits[i].normal.y == -rays[i].direction.y);
            CHECK(hits[i].normal.z == -rays[i].direction.z);
        }
    }

    // Regression: https://github.com/APKiwiOrg/KhaozEngine/issues/2141
    TEST_CASE("A ray along a cylinder cap enters through the rim side") {
        ShapeWorld world;
        const khaoz_shape_leaf_desc cylinder{KHAOZ_SHAPE_CYLINDER, 0, 0, 0, 0, identity, {1, 2, 0}};
        const auto installed = add_leaves(world, body(1), std::span(&cylinder, 1));
        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{3, 2, 0}, identity.orientation}, {-1, 0, 0}, 4, 0, 0};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.normal.x == 1);
        CHECK(hit.normal.y == 0);
        CHECK(hit.normal.z == 0);
    }

    TEST_CASE("Coplanar padding preserves all authored stock cook corners") {
        ShapeWorld world;
        std::vector<khaoz_vec3> points;
        for (float x : {-1.f, 1.f})
            for (float y : {-1.f, 1.f})
                for (float z : {-1.f, 1.f})
                    points.push_back({x, y, z});
        const float bump = std::nextafter(1.f, 2.f);
        points.push_back({0, bump, 0});
        for (int i = -8; i <= 8; ++i)
            for (int j = -8; j <= 8; ++j)
                points.push_back({float(i) / 16, -1, float(j) / 16});
        khaoz::physics::RepresentedGeometry geometry;
        const auto cook = khaoz::physics::cook_partitioned_hull(points, geometry);
        REQUIRE(cook.stock_points.size() == 9);
        CHECK(std::any_of(cook.stock_points.begin(), cook.stock_points.end(),
                          [bump](auto p) { return p.x == 0 && p.y == bump && p.z == 0; }));
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_HULL, 0, uint32_t(points.size()), 0, 0, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), nullptr, 1, uint32_t(points.size()), 0};
        const auto install = body(1);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        CHECK(khaoz_physics_install_shape(world.token, &desc, &install, &installed, &error) == KHAOZ_OK);
    }

    TEST_CASE("InstalledLeavesUseSolverGeometryOrRefuse") {
        ShapeWorld world;
        std::array<khaoz_vec3, 29> points{};
        std::array<uint32_t, 30> indices{};
        for (uint32_t i = 0; i < 9; ++i) {
            const float x = float(i * 4);
            const uint32_t first = i * 3;
            points[first] = {x, 0, 0};
            points[first + 1] = {x + 2, 0, 0};
            points[first + 2] = {x, 0, 2};
            indices[first] = first;
            indices[first + 1] = first + 1;
            indices[first + 2] = first + 2;
        }
        points[27] = {1, 0, 0};
        points[28] = {1.0000001f, 0, 0};
        indices[27] = 27;
        indices[28] = 28;
        indices[29] = 2;

        khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 29, 0, 27, identity, {}};
        khaoz_shape_desc desc{&leaf, points.data(), indices.data(), 1, 29, 30};
        const auto mesh = body(3);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &mesh, &installed, &error) == KHAOZ_OK);
        khaoz_counts counts{};
        std::array<khaoz_geometry_triangle, 9> triangles{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_TRIANGLE, triangles.data(),
                                             uint32_t(triangles.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == triangles.size());
        for (const auto& triangle : triangles) {
            REQUIRE(triangle.feature_id < triangles.size());
            CHECK(triangle.leaf_id == 0);
            const float x = float(triangle.feature_id * 4);
            CHECK(triangle.a.x == doctest::Approx(x).epsilon(0.000002));
            CHECK(triangle.b.x == doctest::Approx(x + 2).epsilon(0.000002));
            CHECK(triangle.c.z == doctest::Approx(2).epsilon(0.000002));
        }

        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{28.25f, 1, 0.25f}, identity.orientation}, {0, -1, 0}, 2, 0, 0};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == 7);
        CHECK(hit.normal.y == doctest::Approx(1));
        ray.pose.position.y = -1;
        ray.direction.y = 1;
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);

        khaoz_query sweep{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{28.25f, 1, 0.25f}, identity.orientation}, {0, -1, 0}, 2, 0.125f, 0.25f};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == 7);
        CHECK(hit.normal.y == doctest::Approx(1));
        sweep.flags = KHAOZ_QUERY_CULL_BACK_FACES;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == 7);
        CHECK(hit.normal.y == doctest::Approx(1));
        sweep.pose.position.y = -1;
        sweep.direction.y = 1;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);

        sweep.flags = 0;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.logical_id == mesh.logical_id);
        CHECK(hit.feature_id == 7);
        CHECK(hit.normal.y == doctest::Approx(-1));
        CHECK(hit.distance == doctest::Approx(0.75f));

        sweep.pose.position.y = -0.1875f;
        sweep.max_distance = 0;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == 7);
        CHECK(hit.normal.y == doctest::Approx(-1));
        CHECK(hit.distance == 0);
        sweep.flags = KHAOZ_QUERY_CULL_BACK_FACES;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);

        sweep.direction.y = -1;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.logical_id == mesh.logical_id);
        CHECK(hit.feature_id == 7);
        CHECK(hit.distance == 0);

        leaf.index_count = 30;
        const auto incomplete = body(4);
        const auto before = installed;
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &incomplete, &installed, &error) ==
                KHAOZ_ERROR_UNSUPPORTED);
        CHECK(error.reason == KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS);
        CHECK(installed.body == before.body);
        CHECK(installed.shape == before.shape);
        CHECK(installed.generation == before.generation);
        CHECK(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);

        const std::array hull_points{khaoz_vec3{0, 0, 0}, khaoz_vec3{2, 0, 0}, khaoz_vec3{0, 0, 2},
                                     khaoz_vec3{0, 2, 0}};
        leaf = {KHAOZ_SHAPE_HULL, 0, 4, 0, 0, identity, {}};
        desc = {&leaf, hull_points.data(), nullptr, 1, 4, 0};
        const auto hull = body(4);
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &hull, &installed, &error) == KHAOZ_OK);
        std::array<khaoz_geometry_face, 4> faces{};
        std::array<khaoz_geometry_vertex, 12> vertices{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_FACE, faces.data(),
                                             uint32_t(faces.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == faces.size());
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_VERTEX, vertices.data(),
                                             uint32_t(vertices.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == vertices.size());
        constexpr std::array expected{7u, 11u, 13u, 14u};
        for (const auto& face : faces) {
            REQUIRE(face.vertex_count == 3);
            REQUIRE(face.first_vertex <= vertices.size() - face.vertex_count);
            uint32_t features = 0;
            for (uint32_t i = 0; i < face.vertex_count; ++i) {
                const auto id = vertices[face.first_vertex + i].feature_id;
                REQUIRE(id < 4);
                features |= 1u << id;
            }
            REQUIRE(face.feature_id < expected.size());
            CHECK(expected[face.feature_id] == features);
        }
    }

    TEST_CASE("SmallMeshTriangleKeepsItsAuthoredAddressAndCollides") {
        ShapeWorld world;
        constexpr float leg = 0x1.1p-10f;
        const std::array points{khaoz_vec3{0, 0, 0},   khaoz_vec3{leg, 0, 0}, khaoz_vec3{0, 0, leg},
                                khaoz_vec3{leg, 0, 0}, khaoz_vec3{0, 0, leg}, khaoz_vec3{0, 0, 0}};
        const std::array<uint32_t, 9> indices{0, 0, 1, 0, 1, 2, 3, 4, 5};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 6, 0, 9, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), indices.data(), 1, 6, 9};
        const auto mesh = body(3);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &mesh, &installed, &error) == KHAOZ_OK);

        khaoz_counts counts{};
        khaoz_geometry_triangle triangle{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_TRIANGLE, &triangle, 1,
                                             &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 1);
        CHECK(triangle.feature_id == 1);

        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query ray{KHAOZ_QUERY_RAY,
                              KHAOZ_QUERY_CULL_BACK_FACES,
                              {{leg / 4, 1, leg / 4}, identity.orientation},
                              {0, -1, 0},
                              2,
                              0,
                              0};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == triangle.feature_id);
        CHECK(hit.distance == doctest::Approx(1));
        CHECK(hit.normal.y == doctest::Approx(1));

        constexpr float radius = leg / 8;
        const khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP,
                                KHAOZ_QUERY_CULL_BACK_FACES,
                                {{leg / 4, 2 * radius, leg / 4}, identity.orientation},
                                {0, -1, 0},
                                4 * radius,
                                radius,
                                0};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields != 0);
        CHECK(hit.feature_id == triangle.feature_id);
        CHECK(hit.distance == doctest::Approx(radius));

        auto smaller = points;
        for (auto& point : smaller) {
            point.x *= 0.5f;
            point.z *= 0.5f;
        }
        const khaoz_shape_desc below_threshold{&leaf, smaller.data(), indices.data(), 1, 6, 9};
        const auto other = body(4);
        const auto existing = installed;
        REQUIRE(khaoz_physics_install_shape(world.token, &below_threshold, &other, &installed, &error) ==
                KHAOZ_ERROR_UNSUPPORTED);
        CHECK(error.reason == KHAOZ_SHAPE_REFUSAL_COOKING_TRIANGLE_LOSS);
        CHECK(installed.shape == existing.shape);
        CHECK(installed.generation == existing.generation);
        check_only_existing_leaf(world, existing);
    }

    TEST_CASE("SkinnyMeshFaceSupportsSphereCastAndOverlapAtItsAltitude") {
        ShapeWorld world;
        constexpr float width = 0x1p-12f;
        const std::array points{khaoz_vec3{0, 0, 0}, khaoz_vec3{1, 0, 0}, khaoz_vec3{2, 0, width}};
        const std::array indices{0u, 1u, 2u};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 3, 0, 3, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), indices.data(), 1, 3, 3};
        const auto mesh = body(3);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &mesh, &installed, &error) == KHAOZ_OK);
        khaoz_geometry_triangle triangle{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_TRIANGLE, &triangle, 1,
                                             &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 1);
        const auto ab = khaoz::physics::to_vec(triangle.b) - khaoz::physics::to_vec(triangle.a);
        const auto ac = khaoz::physics::to_vec(triangle.c) - khaoz::physics::to_vec(triangle.a);
        const auto normal = ab.Cross(ac);
        REQUIRE(normal.LengthSq() > 1e-10f);
        const float altitude = normal.Length() / std::max({ab.Length(), ac.Length(), (ab - ac).Length()});
        constexpr float radius = width;
        REQUIRE(radius >= altitude);
        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        for (bool overlapping : {false, true}) {
            CAPTURE(overlapping);
            const float height = overlapping ? radius / 2 : 2 * radius;
            const khaoz_query query{KHAOZ_QUERY_CAPSULE_SWEEP,
                                    0,
                                    {{1, height, width / 4}, identity.orientation},
                                    {0, -1, 0},
                                    overlapping ? 0.0f : 0.25f,
                                    radius,
                                    0};
            khaoz_query_result hit{};
            REQUIRE(khaoz_physics_query(world.token, &selection, &query, 1, &hit, 1, &counts) == KHAOZ_OK);
            REQUIRE((hit.fields & KHAOZ_HIT_WITNESS) != 0);
            CHECK(hit.logical_id == mesh.logical_id);
            CHECK(hit.feature_id == triangle.feature_id);
            CHECK(std::hypot(hit.witness.x - 1, hit.witness.y, hit.witness.z - width / 4) <= altitude);
        }
    }

    TEST_CASE("QuarterTurnPlacementEnclosesTheIdealBoxCorner") {
        constexpr float half_extent = 2048;
        const khaoz_shape_leaf_desc leaf{
            KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {half_extent, half_extent, half_extent}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        for (float component : {0.707106769f, 0.707106829f}) {
            CAPTURE(component);
            ShapeWorld world;
            const auto box = body(3, {{}, {0, 0, component, component}});
            khaoz_installed_shape installed{};
            khaoz_operation_error error{};
            REQUIRE(khaoz_physics_install_shape(world.token, &desc, &box, &installed, &error) == KHAOZ_OK);

            khaoz_counts counts{};
            khaoz_geometry_leaf geometry{};
            REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_LEAF, &geometry, 1,
                                                 &counts) == KHAOZ_OK);
            khaoz_leaf_bounds live{};
            REQUIRE(khaoz_physics_read(world.token, installed.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &live, 1,
                                       &counts) == KHAOZ_OK);
            const float z = live.pose.orientation.z, w = live.pose.orientation.w;
            const float diagonal = 1 - (2 * z) * z, sine = (2 * z) * w;
            const double x = (double(diagonal) - sine) * half_extent;
            const double y = (double(diagonal) + sine) * half_extent;
            const double displacement = std::hypot(x + half_extent, y - half_extent);
            CHECK(geometry.max_vertex_error >= displacement);
        }
    }

    TEST_CASE("BaseAuthoredPrimitivePublishesItsPlacementDrift") {
        ShapeWorld world;
        constexpr khaoz_pose tilt{{0, 0, 0}, {0, 0, 0.25881904f, 0.965925f}};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_CYLINDER, 0, 0, 0, 0, identity, {0.5f, 2, 0}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        const auto cylinder = body(3, tilt);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &cylinder, &installed, &error) == KHAOZ_OK);

        khaoz_counts counts{};
        khaoz_geometry_leaf geometry{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_LEAF, &geometry, 1,
                                             &counts) == KHAOZ_OK);
        khaoz_leaf_bounds live{};
        REQUIRE(khaoz_physics_read(world.token, installed.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &live, 1,
                                   &counts) == KHAOZ_OK);
        const double z = tilt.orientation.z, w = tilt.orientation.w;
        const double norm = z * z + w * w;
        const double x = -2 * z * w / norm, y = (w * w - z * z) / norm;
        const double drift = std::hypot(x - live.pose.position.x, y - live.pose.position.y);
        CHECK(geometry.max_vertex_error >= drift);
    }

    TEST_CASE("PrimitiveDriftEnclosesTheCompoundCollisionTransform") {
        ShapeWorld world;
        constexpr khaoz_pose tilt{{}, {0, 0, 0.04361938685178757f, 0.9990482330322266f}};
        constexpr khaoz_pose child{{}, {0, 0, 0.2164396196603775f, 0.9762960076332092f}};
        const std::array leaves{khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {1, 1, 1}},
                                khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, child, {1, 1, 1}}};
        const khaoz_shape_desc desc{leaves.data(), nullptr, nullptr, 2, 0, 0};
        const auto box = body(3, tilt);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &box, &installed, &error) == KHAOZ_OK);

        khaoz_counts counts{};
        std::array<khaoz_geometry_leaf, 2> geometry{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_LEAF, geometry.data(), 2,
                                             &counts) == KHAOZ_OK);
        std::array<khaoz_leaf_bounds, 2> live{};
        REQUIRE(khaoz_physics_read(world.token, installed.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, live.data(), 2,
                                   &counts) == KHAOZ_OK);
        const auto basis = [](khaoz_quat q) { return std::array{1 - (2 * q.z) * q.z, (2 * q.z) * q.w}; };
        const auto ideal_basis = [](khaoz_quat q) {
            const double z = q.z, w = q.w;
            const double norm = z * z + w * w;
            return std::array{(w * w - z * z) / norm, 2 * z * w / norm};
        };
        const auto parent = ideal_basis(tilt.orientation), local = ideal_basis(child.orientation);
        const auto body_basis = basis(live[0].pose.orientation), leaf_basis = basis(geometry[1].pose.orientation);
        const float collision_x = body_basis[0] * leaf_basis[0] - body_basis[1] * leaf_basis[1];
        const float collision_y = body_basis[1] * leaf_basis[0] + body_basis[0] * leaf_basis[1];
        const double authored_x = parent[0] * local[0] - parent[1] * local[1];
        const double authored_y = parent[1] * local[0] + parent[0] * local[1];
        CHECK(geometry[1].max_vertex_error >= std::hypot(authored_x - collision_x, authored_y - collision_y));
    }

    TEST_CASE("DecodedMeshAuditRefusesDriftWithoutPublishing") {
        ShapeWorld world;
        const auto existing = add_box(world, body(3));
        const std::array points{khaoz_vec3{0, 0, 0}, khaoz_vec3{16384, 0, 0}, khaoz_vec3{0.00390625f, 0, 4}};
        const std::array<uint32_t, 3> indices{0, 1, 2};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 3, 0, 3, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), indices.data(), 1, 3, 3};
        const auto mesh = body(4);

        const khaoz_installed_shape sentinel{19, 23, 29};
        auto result = sentinel;
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &mesh, &result, &error) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(error.reason == KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED);
        CHECK(error.operation_index == 0);
        CHECK(error.logical_id == mesh.logical_id);
        CHECK(result.body == sentinel.body);
        CHECK(result.shape == sentinel.shape);
        CHECK(result.generation == sentinel.generation);

        khaoz_counts counts{};
        khaoz_leaf_bounds row{};
        REQUIRE(khaoz_physics_read(world.token, existing.generation, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, &row, 1, &counts) ==
                KHAOZ_OK);
        REQUIRE(counts.written == 1);
        CHECK(row.shape == existing.shape);
        CHECK(row.generation == existing.generation);
    }

    TEST_CASE("HullAuditAcceptsExactlyRepresentedLargeCorners") {
        ShapeWorld world;
        std::array<khaoz_vec3, 8> points{};
        for (uint32_t i = 0; i < points.size(); ++i)
            points[i] = {(i & 1u) ? 0x1p19f : -0x1p19f, (i & 2u) ? 0x1p19f : -0x1p19f, (i & 4u) ? 0x1p38f : -0x1p38f};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_HULL, 0, uint32_t(points.size()), 0, 0, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), nullptr, 1, uint32_t(points.size()), 0};
        const auto install = body(1);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &install, &installed, &error) == KHAOZ_OK);

        khaoz_geometry_leaf represented{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_LEAF, &represented, 1,
                                             &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 1);
        CHECK(represented.max_vertex_error == 0);
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_VERTEX, nullptr, 0,
                                             &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<khaoz_geometry_vertex> vertices(counts.required);
        REQUIRE(khaoz_physics_shape_geometry(world.token, installed.shape, KHAOZ_GEOMETRY_VERTEX, vertices.data(),
                                             uint32_t(vertices.size()), &counts) == KHAOZ_OK);
        REQUIRE(counts.written == vertices.size());
        std::array<bool, points.size()> seen{};
        for (const auto& vertex : vertices) {
            REQUIRE(vertex.feature_id < points.size());
            const auto authored = points[vertex.feature_id];
            CHECK(double(vertex.position.x) + represented.pose.position.x == authored.x);
            CHECK(double(vertex.position.y) + represented.pose.position.y == authored.y);
            CHECK(double(vertex.position.z) + represented.pose.position.z == authored.z);
            seen[vertex.feature_id] = true;
        }
        CHECK(std::all_of(seen.begin(), seen.end(), [](bool value) { return value; }));
    }

    TEST_CASE("HullAuditBoundsCombinedEdgeSeparation") {
        ShapeWorld world;
        std::array<khaoz_vec3, 9> points{};
        for (uint32_t i = 0; i < 8; ++i)
            points[i] = {(i & 1u) ? 1.f : -1.f, (i & 2u) ? 1.f : -1.f, (i & 4u) ? 4096.f : -4096.f};
        points.back() = {1.0006f, 1.0006f, 0};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_HULL, 0, uint32_t(points.size()), 0, 0, identity, {}};
        const khaoz_shape_desc desc{&leaf, points.data(), nullptr, 1, uint32_t(points.size()), 0};
        const auto control = body(1);
        khaoz_installed_shape accepted{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &control, &accepted, &error) == KHAOZ_OK);
        khaoz_geometry_leaf represented{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_shape_geometry(world.token, accepted.shape, KHAOZ_GEOMETRY_LEAF, &represented, 1,
                                             &counts) == KHAOZ_OK);
        REQUIRE(counts.written == 1);
        CHECK(represented.max_vertex_error <= 0.001f);

        points.back() = {1.0008f, 1.0008f, 0};
        const auto protruding = body(2);
        const khaoz_installed_shape sentinel{19, 23, 29};
        auto output = sentinel;
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &protruding, &output, &error) ==
                KHAOZ_ERROR_UNSUPPORTED);
        CHECK(error.reason == KHAOZ_SHAPE_REFUSAL_GEOMETRY_AUDIT_FAILED);
        CHECK(error.logical_id == protruding.logical_id);
        CHECK(output.body == sentinel.body);
        CHECK(output.shape == sentinel.shape);
        CHECK(output.generation == sentinel.generation);
        check_only_existing_leaf(world, accepted);
    }

    TEST_CASE("ShapeInstallRefusesUnrepresentableLeafBounds") {
        ShapeWorld world;
        const auto existing = add_box(world, body(1));
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {1, 1, 1}};
        const khaoz_shape_desc desc{&leaf, nullptr, nullptr, 1, 0, 0};
        auto pose = identity;
        pose.position.x = std::numeric_limits<float>::max();
        const auto extreme = body(2, pose);
        const khaoz_installed_shape sentinel{19, 23, 29};
        auto output = sentinel;
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &extreme, &output, &error) ==
                KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.logical_id == extreme.logical_id);
        CHECK(output.body == sentinel.body);
        CHECK(output.shape == sentinel.shape);
        CHECK(output.generation == sentinel.generation);
        check_only_existing_leaf(world, existing);

        CHECK(add_box(world, body(extreme.logical_id)).generation == existing.generation + 1);
    }

    TEST_CASE("BatchBoxPreflightRefusesUnrepresentableLeafBounds") {
        ShapeWorld world;
        const auto existing = add_box(world, body(1));
        std::array payloads{khaoz_static_box{2, {1, 1, 1}, identity, 1, 0},
                            khaoz_static_box{3, {1, 1, 1}, identity, 1, 0}};
        payloads[1].pose.position.x = std::numeric_limits<float>::max();
        const std::array operations{
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, 0, sizeof(khaoz_static_box)},
            khaoz_operation{KHAOZ_OP_ADD_STATIC_BOX, sizeof(khaoz_static_box), sizeof(khaoz_static_box)},
        };
        const khaoz_operation_result sentinel{19, 23};
        std::array results{sentinel, sentinel};
        const khaoz_batch_view batch{operations.data(), payloads.data(), results.data(), 2, sizeof(payloads), 2};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_apply(world.token, &batch, &error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.operation_index == 1);
        CHECK(error.logical_id == payloads[1].logical_id);
        for (const auto& result : results) {
            CHECK(result.token == sentinel.token);
            CHECK(result.logical_id == sentinel.logical_id);
        }
        check_only_existing_leaf(world, existing);

        payloads[1].pose = identity;
        REQUIRE(khaoz_physics_apply(world.token, &batch, &error) == KHAOZ_OK);
        khaoz_counts counts{};
        CHECK(khaoz_physics_read(world.token, existing.generation + 1, KHAOZ_RECORD_LIVE_LEAF_BOUNDS, nullptr, 0,
                                 &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == 3);
    }

    TEST_CASE("BulkQueryRefusesInsufficientCapacityAndStaleSelection") {
        ShapeWorld world;
        auto install = body(4);
        install.layer_mask = 2;
        const auto placed = add_box(world, install);
        const khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{0, 3, 0}, identity.orientation}, {0, -1, 0}, 5, 0, 0};
        const std::array requests{ray, ray};
        std::array<khaoz_query_result, 2> results{};
        results[0].logical_id = 42;
        khaoz_counts counts{};
        khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 2};
        REQUIRE(khaoz_physics_query(world.token, &selection, requests.data(), 2, results.data(), 1, &counts) ==
                KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.written == 0);
        CHECK(counts.required == 2);
        CHECK(results[0].logical_id == 42);
        REQUIRE(khaoz_physics_query(world.token, &selection, requests.data(), 2, results.data(), 2, &counts) ==
                KHAOZ_OK);
        REQUIRE(counts.written == 2);
        CHECK(results[0].logical_id == 4);
        CHECK(results[1].distance == doctest::Approx(2));
        selection.layer_mask = 1;
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, results.data(), 1, &counts) == KHAOZ_OK);
        CHECK(results[0].fields == 0);
        selection.expected_generation = 0;
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, results.data(), 1, &counts) ==
                KHAOZ_ERROR_STALE_HANDLE);
        CHECK(results[0].fields == 0);
    }

    TEST_CASE("EqualDistanceHitsPreferAuthoredLeafIdentityWithinOneBody") {
        ShapeWorld world;
        auto left = identity;
        left.position.x = -0.5f;
        auto right = identity;
        right.position.x = 0.5f;
        const std::array leaves{
            khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, right, {1, 1, 1}},
            khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, left, {1, 1, 1}},
        };
        const khaoz_shape_desc desc{leaves.data(), nullptr, nullptr, uint32_t(leaves.size()), 0, 0};
        const auto install = body(7);
        khaoz_installed_shape installed{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_shape(world.token, &desc, &install, &installed, &error) == KHAOZ_OK);

        const khaoz_selection selection{nullptr, installed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query ray{KHAOZ_QUERY_RAY, 0, {{0, 3, 0}, identity.orientation}, {0, -1, 0}, 4, 0, 0};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_FEATURE) != 0);
        CHECK(hit.leaf_id == 0);
        CHECK(hit.distance == 2);

        ray.pose.position.x = -1;
        REQUIRE(khaoz_physics_query(world.token, &selection, &ray, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_FEATURE) != 0);
        CHECK(hit.leaf_id == 1);
        CHECK(hit.distance == 2);
    }

    TEST_CASE("SeparatingMeshClearanceKeepsTouchAtTheRoundedCapsuleHeight") {
        const khaoz::physics::FpScope fp;
        const float radius = std::numeric_limits<float>::min();
        const float length = std::bit_cast<float>(0x00800003u);
        const float half_height = 0.5f * length;
        REQUIRE(std::bit_cast<uint32_t>(half_height) == 0x00400002u);
        const float touching = std::bit_cast<float>(0x00c00002u);
        const khaoz_geometry_triangle triangle{0, 0, {-2, 0, -2}, {0, 0, 2}, {2, 0, -2}};
        khaoz_query cast{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{0, touching, 0}, identity.orientation}, {0, 1, 0}, radius, radius, length};
        CHECK_FALSE(khaoz::physics::mesh_cast_has_clearance(cast, triangle, JPH::DVec3::sZero(), JPH::Vec3::sAxisY(),
                                                            half_height));
        cast.pose.position.y = std::nextafter(touching, std::numeric_limits<float>::infinity());
        CHECK(khaoz::physics::mesh_cast_has_clearance(cast, triangle, JPH::DVec3::sZero(), JPH::Vec3::sAxisY(),
                                                      half_height));
    }

    TEST_CASE("BoxFaceSweepIncludesItsClosedEndpoint") {
        ShapeWorld world;
        const auto placed =
            add_box(world, body(1, {{0.275f, 4.9f, 0}, identity.orientation}), {0.225f, 0.099999905f, 1});
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const float contact = 0.049999997f;
        khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP,
                          0,
                          {{-0.19999999f, 4.95f, 0}, identity.orientation},
                          {1, 0, 0},
                          contact,
                          0.2f,
                          0.70000005f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == contact);
        CHECK(hit.normal.x == -1);
        sweep.max_distance = std::nextafter(contact, 0.0f);
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);
    }

    TEST_CASE("TangentBoxSweepSkipsTouchAndRetainsPenetration") {
        ShapeWorld world;
        const auto placed = add_box(world, body(1));
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query sweep{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{1.25f, 0, 0}, identity.orientation}, {0, 0, 1}, 0.25f, 0.25f, 0.5f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);
        sweep.pose.position.x = 1.24f;
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == 0);
        CHECK(hit.normal.x == 1);
    }

    TEST_CASE("BoxPenetrationPublishesTheInteriorFaceDirection") {
        ShapeWorld world;
        const auto placed = add_box(world, body(1, {{0, -0.1f, 0}, identity.orientation}), {8, 0.1f, 8});
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query overlap{KHAOZ_QUERY_CAPSULE_PENETRATION,
                                  0,
                                  {{-0.25000682f, 0.20076923f, 0.24999265f}, identity.orientation},
                                  {},
                                  0,
                                  0.04f + 0.01f,
                                  2 * (0.2f - 0.04f)};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &overlap, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.normal.x == 0);
        CHECK(hit.normal.y == 1);
        CHECK(hit.normal.z == 0);
    }

    TEST_CASE("CompoundBoxPreservesOverlapFromAnInwardLeafOffset") {
        ShapeWorld world;
        constexpr float shift = 0x1p-15f;
        const auto selection = shifted_compound(world, -shift);
        khaoz_query request{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{2046.75f, 0, 0}, identity.orientation}, {0, 0, 1}, 0.25f, 0.25f, 0.5f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == 0);
        CHECK(hit.normal.x == -1);
        request.kind = KHAOZ_QUERY_CAPSULE_PENETRATION;
        REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == shift);
        CHECK(hit.normal.x == -1);
    }

    TEST_CASE("CompoundBoxPreservesEndpointClearanceFromAnOutwardLeafOffset") {
        ShapeWorld world;
        const auto selection = shifted_compound(world, 0x1p-15f);
        const khaoz_query sweep{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{2046.5f, 0, 0}, identity.orientation}, {1, 0, 0}, 0.25f, 0.25f, 0.5f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);
    }

    TEST_CASE("BoxSweepRetainsOverlapWhenTheStoredRotationsNearlyCancel") {
        ShapeWorld world;
        constexpr khaoz_quat body_rotation{0, 0, 0.605186522f, 0.796083689f};
        constexpr khaoz_quat leaf_rotation{0, 0, -0.605186582f, 0.796083748f};
        // The request and the box fit the face domain, so only the two unqualified factors keep Jolt's contact.
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{0, 0, 0}, leaf_rotation}, {1, 2048, 4}};
        const auto placed = add_leaves(world, body(1, {{0, 0, 0}, body_rotation}), std::span(&leaf, 1));
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query request{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{1.25f, 2040, 0}, identity.orientation}, {0, 0, 1}, 0.25f, 0.25f, 0.5f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == 0);
        CHECK(hit.normal.x > 0);
        request.kind = KHAOZ_QUERY_CAPSULE_PENETRATION;
        REQUIRE(khaoz_physics_query(world.token, &selection, &request, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance > 0);
        CHECK(hit.normal.x > 0);
    }

    TEST_CASE("ExactAxisPermutationsRetainClosedFaceContact") {
        ShapeWorld world;
        constexpr khaoz_quat body_rotation{0, 0, 1, 0};
        constexpr khaoz_quat leaf_rotation{0.5f, 0.5f, 0.5f, 0.5f};
        const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{0, 0, 0}, leaf_rotation}, {1, 2, 3}};
        const auto placed = add_leaves(world, body(1, {{0, 0, 0}, body_rotation}), std::span(&leaf, 1));
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query sweep{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{-3.5f, 0, 0}, identity.orientation}, {1, 0, 0}, 0.25f, 0.25f, 0.5f};
        khaoz_counts counts{};
        khaoz_query_result hit{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == sweep.max_distance);
        CHECK(hit.normal.x == -1);
        CHECK(hit.normal.y == 0);
        CHECK(hit.normal.z == 0);
        sweep.pose.position.x += sweep.max_distance;
        sweep.direction = {0, 0, 1};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);
    }

    TEST_CASE("CompoundFaceDiscoveryIncludesClosedEndpointsAndShallowOverlaps") {
        ShapeWorld world;
        auto transform = identity;
        khaoz_vec3 offset{4, 0, -2048};
        SUBCASE("identity compound") {}
        SUBCASE("quarter-turn compound") {
            transform.orientation = {0, 0.70710677f, 0, 0.70710677f};
            offset = {2048, 0, 4};
        }
        const std::array leaves{
            khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {offset, identity.orientation}, {0.5f, 4, 0.5f}},
            khaoz_shape_leaf_desc{
                KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{-offset.x, 0, -offset.z}, identity.orientation}, {0.5f, 4, 0.5f}},
        };
        const auto placed = add_leaves(world, body(1, transform), leaves);
        check_compound_face(world, placed.generation, {4.5f, 0, -2048}, 4.7499f);
    }

    TEST_CASE("CapsuleAxisInsideBoxEscapesThroughTheNearestFace") {
        ShapeWorld world;
        constexpr khaoz_vec3 center{0.5f, 1, 0};
        constexpr khaoz_vec3 half{0.2f, 0.3f, 2};
        const auto placed = add_box(world, body(1, {center, identity.orientation}), half);
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query overlap{KHAOZ_QUERY_CAPSULE_PENETRATION,
                                  0,
                                  {{0.7f, 0.90099996f, 0}, identity.orientation},
                                  {},
                                  0,
                                  0.25f,
                                  0.70000005f};
        const double clearance = double(center.x) + half.x - overlap.pose.position.x;
        REQUIRE(clearance > 0);
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &overlap, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(hit.distance == static_cast<float>(clearance + overlap.radius));
        CHECK(hit.normal.x == 1);
        CHECK(hit.normal.y == 0);
        CHECK(hit.normal.z == 0);

        // The segment's half length widens the Y clearance to 0.625 m, so X wins. Without it Y would win.
        ShapeWorld unit;
        const auto cube = add_box(unit, body(1, identity), {1, 1, 1});
        const khaoz_selection cube_selection{nullptr, cube.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query tall{
            KHAOZ_QUERY_CAPSULE_PENETRATION, 0, {{0.75f, 0.875f, 0.125f}, identity.orientation}, {}, 0, 0.25f, 1};
        khaoz_query_result exit{};
        REQUIRE(khaoz_physics_query(unit.token, &cube_selection, &tall, 1, &exit, 1, &counts) == KHAOZ_OK);
        REQUIRE((exit.fields & KHAOZ_HIT_NORMAL) != 0);
        CHECK(exit.distance == 0.5f);
        CHECK(exit.normal.x == 1);
        CHECK(exit.normal.y == 0);
        CHECK(exit.normal.z == 0);
    }

    TEST_CASE("TranslatedCompoundCachedBoundsRetainIdealFaceContacts") {
        ShapeWorld world;
        constexpr float half_x = 1 + 0x1p-14f;
        float offset = 0;
        SUBCASE("untranslated control") {}
        SUBCASE("translated compound") { offset = 2048; }
        SUBCASE("exact oblique endpoint inside the face edge") {
            const auto placed = add_balanced_compound(world, {2048, {half_x, 4, 1}, 0x1p-43f, 0});
            const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
            // Every operation is exact. The contact lands 2^-43 m inside the face edge at the closed endpoint.
            const khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP,
                                    0,
                                    {{half_x + 0.75f, 0, -1023}, identity.orientation},
                                    {-0x1p-11f, 0, 1},
                                    1024,
                                    0.25f,
                                    0.5f};
            CHECK(jolt_result(world, selection, sweep).fields == 0);
            khaoz_query_result hit{};
            khaoz_counts counts{};
            REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
            REQUIRE((hit.fields & KHAOZ_HIT_NORMAL) != 0);
            CHECK(hit.leaf_id == 0);
            CHECK(hit.distance == sweep.max_distance);
            CHECK(hit.normal.x == 1);
            CHECK(hit.normal.y == 0);
            CHECK(hit.normal.z == 0);
            return;
        }
        const auto placed = add_balanced_compound(world, {offset, {half_x, 4, 0.5f}});
        check_compound_face(world, placed.generation, {half_x, 0, 0}, half_x + 0.25f - 0x1p-12f);
    }

    TEST_CASE("CompoundsBeyondTheFaceDomainKeepTheJoltResult") {
        ShapeWorld world;
        constexpr float half_x = 1.001953125f;
        const auto placed = add_balanced_compound(world, {65536, {half_x, 4, 0.5f}});
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query sweep{KHAOZ_QUERY_CAPSULE_SWEEP,
                                0,
                                {{half_x + 0.5f, 0, 0}, identity.orientation},
                                {-1, 0, 0},
                                0.25f,
                                0.25f,
                                0.5f};
        auto penetration = sweep;
        penetration.kind = KHAOZ_QUERY_CAPSULE_PENETRATION;
        penetration.pose.position.x = 1.251708984375f;
        check_keeps_jolt_result(world, selection, sweep);
        check_keeps_jolt_result(world, selection, penetration);
    }

    TEST_CASE("CancellingCompoundOffsetsRetainFaceClearance") {
        ShapeWorld world;
        float offset = 0;
        SUBCASE("untranslated control") {}
        SUBCASE("translated compound") { offset = 0x1p45f; }
        const auto placed = add_balanced_compound(world, {offset, {1, 4, 0.5f}});
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query sweep{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{1.501953125f, 0, 0}, identity.orientation}, {-1, 0, 0}, 0.25f, 0.25f, 0.5f};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &sweep, 1, &hit, 1, &counts) == KHAOZ_OK);
        CHECK(hit.fields == 0);
    }

    TEST_CASE("FaceDecisionsInsideTheirRoundingBoundKeepTheJoltResult") {
        ShapeWorld world;
        constexpr float lost = 0x1p-44f;
        const std::array leaves{
            khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{-2048, 0, 0}, identity.orientation}, {1, 4, 0.5f}},
            khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, {{2048, 0, 0}, identity.orientation}, {1, 4, 0.5f}},
        };
        const auto placed = add_leaves(world, body(1, {{lost, 0, 0}, identity.orientation}), leaves);
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        // The face sits 2^-44 m past the capsule surface, which binary64 drops from the relative start.
        const khaoz_query tangent{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{-2046.75f, 0, 0}, identity.orientation}, {0, 0, 1}, 0.25f, 0.25f, 0.5f};
        REQUIRE(jolt_result(world, selection, tangent).fields != 0);
        check_keeps_jolt_result(world, selection, tangent);
    }

    TEST_CASE("QueriesLeavingTheFaceDomainKeepTheJoltResult") {
        ShapeWorld world;
        const auto placed = add_box(world, body(1));
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        khaoz_query tangent{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{1.25f, 0, 0}, identity.orientation}, {0, 0, 1}, 0.25f, 0.25f, 0.5f};
        khaoz_query_result hit{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, &tangent, 1, &hit, 1, &counts) == KHAOZ_OK);
        REQUIRE(hit.fields == 0);
        tangent.max_distance = 8192;
        REQUIRE(jolt_result(world, selection, tangent).fields != 0);
        check_keeps_jolt_result(world, selection, tangent);
    }

    TEST_CASE("FarBodiesDoNotWidenBoxFaceDiscovery") {
        ShapeWorld world(64);
        uint64_t id = 0;
        for (int x = -3; x <= 3; ++x) {
            for (int z = -3; z <= 3; ++z) {
                const khaoz_pose pose{{static_cast<float>(x), 0, static_cast<float>(z)}, identity.orientation};
                add_box(world, body(++id, pose), {0.25f, 0.25f, 0.25f});
            }
        }
        const khaoz_query overlap{
            KHAOZ_QUERY_CAPSULE_PENETRATION, 0, {{0, 0.5f, 0}, identity.orientation}, {}, 0, 0.25f, 0.5f};
        CHECK(box_face_candidates(world, overlap) == 1);

        const khaoz_shape_leaf_desc box{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {15, 1, 1}};
        const khaoz_shape_desc shape{&box, nullptr, nullptr, 1, 0, 0};
        const khaoz_body_install install{++id, {{0, 64, 0}, identity.orientation}, KHAOZ_MOBILITY_DYNAMIC, 1, 1, 0, 1};
        const khaoz_rigid_motion motion{{0x1p28f, 0, 0}, {0, 0, 0}, 0};
        khaoz_installed_shape far{};
        khaoz_operation_error error{};
        REQUIRE(khaoz_physics_install_dynamic(world.token, &shape, &install, &motion, &far, &error) == KHAOZ_OK);
        uint64_t pending = 0;
        uint64_t completed = 0;
        REQUIRE(khaoz_physics_step_prepare(world.token, 1, 1, &pending) == KHAOZ_OK);
        REQUIRE(khaoz_physics_publish(world.token, pending, 1, &completed) == KHAOZ_OK);
        khaoz_body_record moved{};
        REQUIRE(khaoz_physics_read_dynamic(world.token, far.body, &moved) == KHAOZ_OK);
        REQUIRE(moved.pose.position.x == 0x1p28f);
        CHECK(box_face_candidates(world, overlap) == 1);
    }

    TEST_CASE("QuarterTurnBoxKeepsTangentClearanceOnItsAlignedFace") {
        ShapeWorld world;
        constexpr khaoz_quat quarter_turn{0, 0.70710677f, 0, 0.70710677f};
        const auto placed = add_box(world, body(1, {{0, 0, 0}, quarter_turn}), {2048, 4, 0.5f});
        const khaoz_selection selection{nullptr, placed.generation, 0, KHAOZ_MOBILITY_STATIC, 0};
        const khaoz_query positive_z{
            KHAOZ_QUERY_CAPSULE_SWEEP, 0, {{0.75f, 0, 1536}, identity.orientation}, {0, 1, 0}, 0.25f, 0.25f, 0.5f};
        auto negative_z = positive_z;
        negative_z.pose.position.z = -positive_z.pose.position.z;
        const std::array requests{positive_z, negative_z};
        std::array<khaoz_query_result, 2> hits{};
        khaoz_counts counts{};
        REQUIRE(khaoz_physics_query(world.token, &selection, requests.data(), 2, hits.data(), 2, &counts) == KHAOZ_OK);
        CHECK(hits[0].fields == 0);
        CHECK(hits[1].fields == 0);
    }
}

namespace {

using khaoz::physics::BodyEntry;
using khaoz::physics::RepresentedGeometry;
using khaoz::physics::World;
using BodyStore = khaoz::physics::HandleTable<BodyEntry, khaoz::physics::HandleKind::body>;

struct ShapeStoreAccess {
    using Member = BodyStore World::*;
    friend Member body_store(ShapeStoreAccess);
};

template <ShapeStoreAccess::Member Store> struct ReadShapeStore {
    friend ShapeStoreAccess::Member body_store(ShapeStoreAccess) { return Store; }
};

// Explicit instantiation permits a private member argument without changing the production class.
template struct ReadShapeStore<&World::bodies_>;

const BodyStore& read_shape_store(const World& world) { return world.*body_store(ShapeStoreAccess{}); }

struct ShapeStorage {
    size_t roots = 0;
    size_t geometry = 0;
    size_t mesh_bytes = 0;
    size_t mesh_triangles = 0;
    size_t compound_children = 0;

    bool operator==(const ShapeStorage&) const = default;
};

const JPH::StaticCompoundShape* compound_root(const JPH::Shape& shape) {
    if (shape.GetSubType() != JPH::EShapeSubType::StaticCompound)
        return nullptr;
    return static_cast<const JPH::StaticCompoundShape*>(&shape);
}

ShapeStorage shape_storage(World& world) {
    const std::shared_lock lock(world.mutex);
    ShapeStorage counts;
    read_shape_store(world).for_each([&](const BodyEntry& entry) {
        const auto& shape = entry.shape;
        if (shape.geometry) {
            ++counts.geometry;
            counts.mesh_triangles += shape.geometry->triangles.size();
        }
        if (!shape.solver)
            return;
        ++counts.roots;
        if (shape.solver->GetSubType() == JPH::EShapeSubType::Mesh)
            counts.mesh_bytes += shape.solver->GetStats().mSizeBytes;
        if (const auto* root = compound_root(*shape.solver))
            counts.compound_children += root->GetNumSubShapes();
    });
    return counts;
}

struct ShapeOwners {
    std::weak_ptr<const RepresentedGeometry> geometry;
    JPH::RefConst<JPH::Shape> root;
    std::array<JPH::RefConst<JPH::Shape>, 2> children;

    void check_released() {
        CHECK(geometry.expired());
        // Dropping the root probe releases its child references before checking the child probes.
        CHECK(root->GetRefCount() == 1);
        root = nullptr;
        for (auto& child : children) {
            if (!child)
                continue;
            CHECK(child->GetRefCount() == 1);
            child = nullptr;
        }
    }
};

ShapeOwners watch_shape(World& world, khaoz_token body_token) {
    const std::shared_lock lock(world.mutex);
    const BodyEntry* entry = nullptr;
    REQUIRE(read_shape_store(world).find(body_token, entry) == KHAOZ_OK);
    REQUIRE(entry->shape.geometry);
    REQUIRE(entry->shape.solver);
    ShapeOwners owners{entry->shape.geometry, entry->shape.solver, {}};
    if (const auto* compound = compound_root(*owners.root)) {
        REQUIRE(compound->GetNumSubShapes() == owners.children.size());
        for (uint32_t i = 0; i < owners.children.size(); ++i)
            owners.children[i] = compound->GetSubShape(i).mShape;
    }
    return owners;
}

khaoz_status remove_shape(khaoz_token world, const khaoz_installed_shape& installed, uint64_t logical_id) {
    const khaoz_operation operation{KHAOZ_OP_REMOVE_STATIC, 0, sizeof(khaoz_remove_static)};
    const khaoz_remove_static payload{{installed.body, 0, 0}, logical_id};
    khaoz_operation_result result{};
    const khaoz_batch_view batch{&operation, &payload, &result, 1, sizeof(payload), 1};
    khaoz_operation_error error{};
    return khaoz_physics_apply(world, &batch, &error);
}

void check_shape_storage_release(const khaoz_shape_desc& shape, bool mesh) {
    ShapeWorld world(1);
    std::shared_ptr<World> owner;
    REQUIRE(World::acquire(world.token, owner) == KHAOZ_OK);
    const auto baseline = shape_storage(*owner);
    CHECK(baseline == ShapeStorage{});

    const auto install = body(1);
    khaoz_installed_shape first{};
    khaoz_operation_error error{};
    REQUIRE(khaoz_physics_install_shape(world.token, &shape, &install, &first, &error) == KHAOZ_OK);
    const auto installed = shape_storage(*owner);
    CHECK(installed.roots == 1);
    CHECK(installed.geometry == 1);
    CHECK(installed.mesh_triangles == (mesh ? 1 : 0));
    CHECK(installed.compound_children == (mesh ? 0 : 2));
    if (mesh)
        CHECK(installed.mesh_bytes > sizeof(JPH::MeshShape));
    else
        CHECK(installed.mesh_bytes == 0);
    auto old = watch_shape(*owner, first.body);
    CHECK(old.geometry.use_count() == 1);

    REQUIRE(remove_shape(world.token, first, install.logical_id) == KHAOZ_OK);
    CHECK(shape_storage(*owner) == baseline);
    old.check_released();

    khaoz_counts counts{};
    CHECK(khaoz_physics_shape_geometry(world.token, first.shape, KHAOZ_GEOMETRY_MANIFEST, nullptr, 0, &counts) ==
          KHAOZ_ERROR_STALE_HANDLE);
    CHECK(remove_shape(world.token, first, install.logical_id) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(shape_storage(*owner) == baseline);

    khaoz_installed_shape replacement{};
    REQUIRE(khaoz_physics_install_shape(world.token, &shape, &install, &replacement, &error) == KHAOZ_OK);
    CHECK(replacement.shape != first.shape);
    CHECK(shape_storage(*owner) == installed);
    auto current = watch_shape(*owner, replacement.body);
    CHECK(current.geometry.use_count() == 1);

    REQUIRE(remove_shape(world.token, replacement, install.logical_id) == KHAOZ_OK);
    CHECK(shape_storage(*owner) == baseline);
    current.check_released();
}

} // namespace

TEST_SUITE("physics_shape_storage") {
    TEST_CASE("RemovingOwnedShapesReleasesMeshAndCompoundStorage") {
        SUBCASE("mesh") {
            const std::array vertices{khaoz_vec3{0, 0, 0}, khaoz_vec3{2, 0, 0}, khaoz_vec3{0, 0, 2}};
            const std::array indices{0u, 1u, 2u};
            const khaoz_shape_leaf_desc leaf{KHAOZ_SHAPE_MESH, 0, 3, 0, 3, identity, {}};
            check_shape_storage_release({&leaf, vertices.data(), indices.data(), 1, 3, 3}, true);
        }

        SUBCASE("compound") {
            const khaoz_pose right{{2, 0, 0}, identity.orientation};
            const std::array leaves{
                khaoz_shape_leaf_desc{KHAOZ_SHAPE_BOX, 0, 0, 0, 0, identity, {1, 1, 1}},
                khaoz_shape_leaf_desc{KHAOZ_SHAPE_SPHERE, 0, 0, 0, 0, right, {0.5f, 0, 0}},
            };
            check_shape_storage_release({leaves.data(), nullptr, nullptr, 2, 0, 0}, false);
        }
    }
}
