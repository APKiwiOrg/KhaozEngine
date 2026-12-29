#include "common/matrix_inverse.hpp"
#include "fp_test_environment.hpp"
#include "gltf_test_tables.hpp"
#include "render/gltf/accessor_scans.hpp"
#include "render/gltf/geometry_budget.hpp"
#include "render/gltf/materials.hpp"
#include "render/gltf/skinned_geometry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::test::gltf;

constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
constexpr float infinity = std::numeric_limits<float>::infinity();

struct rule {
    const char* name;
    void (*bend)(skinned_triangle&);
    refusal expected;
};

void expect(std::span<const rule> rules) {
    for (const rule& each : rules) {
        INFO(std::string_view{each.name});
        skinned_triangle document;
        each.bend(document);
        CHECK_REFUSAL(document.refused(), each.expected);
    }
}

constexpr refusal of_primitive(refusal_reason reason, std::uint64_t found = 0, std::uint64_t bound = 0) {
    return {reason, gltf_table::primitives, 0, found, bound};
}

constexpr refusal of_node(std::uint32_t index, refusal_reason reason, std::uint64_t found = 0,
                          std::uint64_t bound = 0) {
    return {reason, gltf_table::nodes, index, found, bound};
}

void add_second_weights(skinned_triangle& d, const std::vector<float>& weights) {
    d.primitive().attributes.push_back({attribute_semantic::weights_1, d.floats(element_type::vec4, weights)});
}

// A sparse part on the two bind matrices, one matrix of sixteen values for each key.
void lay_over_binds(skinned_triangle& d, const std::vector<std::uint16_t>& keys, const std::vector<float>& values) {
    d.row(d.binds).sparse = sparse_row{keys.size(), d.values(keys), 0, component_type::u16, d.values(values), 0};
}

void draw(skinned_triangle& d, std::uint32_t mode, const std::vector<std::uint16_t>& indices) {
    d.primitive().mode = mode;
    d.primitive().indices = d.of(component_type::u16, element_type::scalar, indices, view_target::indices);
}

void index_in(skinned_triangle& d, view_target target, std::uint64_t stride = 0) {
    d.primitive().indices =
        d.of(component_type::u32, element_type::scalar, std::vector<std::uint32_t>{0, 1, 2}, target);
    d.tables.views.back().stride = stride;
}

constexpr std::array<rule, 34> vertex_rules{{
    {"a mode past the fans", [](skinned_triangle& d) { d.primitive().mode = 7; },
     of_primitive(refusal_reason::primitive_mode_unknown, 7, 6)},
    {"attributes of different counts", [](skinned_triangle& d) { d.row(d.normal).count = 2; },
     of_primitive(refusal_reason::attribute_count_mismatch, 2, 3)},
    {"a position of two floats", [](skinned_triangle& d) { d.row(d.position).element = element_type::vec2; },
     of_primitive(refusal_reason::attribute_format, 0)},
    {"a normal of two floats", [](skinned_triangle& d) { d.row(d.normal).element = element_type::vec2; },
     of_primitive(refusal_reason::attribute_format, 1)},
    {"a tangent of two floats", [](skinned_triangle& d) { d.row(d.tangent).element = element_type::vec2; },
     of_primitive(refusal_reason::attribute_format, 2)},
    {"normalised joints", [](skinned_triangle& d) { d.row(d.joints).normalized = true; },
     of_primitive(refusal_reason::attribute_format, 3)},
    {"weights of three floats", [](skinned_triangle& d) { d.row(d.weights).element = element_type::vec3; },
     of_primitive(refusal_reason::attribute_format, 5)},
    {"two attributes over the same bytes of a view",
     [](skinned_triangle& d) { d.row(d.normal).view = d.row(d.position).view; },
     of_primitive(refusal_reason::attribute_overlap, 1)},
    {"a position that is not finite", [](skinned_triangle& d) { d.put(d.position, 4, not_a_number); },
     of_primitive(refusal_reason::position_not_finite, 1)},
    {"a normal just past unit length", [](skinned_triangle& d) { d.put(d.normal, 8, 1.0068F); },
     of_primitive(refusal_reason::normal_not_unit, 2)},
    {"a tangent sign of zero", [](skinned_triangle& d) { d.put(d.tangent, 7, 0.0F); },
     of_primitive(refusal_reason::tangent_sign, 1)},
    {"a tangent of length two", [](skinned_triangle& d) { d.put(d.tangent, 0, 2.0F); },
     of_primitive(refusal_reason::tangent_not_unit, 0)},
    {"a negative joint",
     [](skinned_triangle& d) {
         d.primitive().attributes[3].accessor =
             d.floats(element_type::vec4, {0, 0, 0, 0, 0, -1, 0, 0, 0, 0, 0, 0}, view_target::vertices);
     },
     of_primitive(refusal_reason::joint_invalid, 1)},
    {"a joint that is not finite",
     [](skinned_triangle& d) {
         d.primitive().attributes[3].accessor =
             d.floats(element_type::vec4, {0, 0, 0, 0, 0, 0, 0, 0, 0, 0, infinity, 0}, view_target::vertices);
     },
     of_primitive(refusal_reason::joint_invalid, 2)},
    {"a joint past the skin", [](skinned_triangle& d) { d.put(d.joints, 9, std::uint8_t{2}); },
     of_primitive(refusal_reason::joint_out_of_range, 2, 2)},
    {"a float joint past every integer type",
     [](skinned_triangle& d) {
         d.primitive().attributes[3].accessor =
             d.floats(element_type::vec4, {0, 0, 0, 0, 1e30F, 0, 0, 0, 0, 0, 0, 0}, view_target::vertices);
     },
     of_primitive(refusal_reason::joint_out_of_range, 4294967296, 2)},
    {"second weights without first ones",
     [](skinned_triangle& d) { d.primitive().attributes[4].semantic = attribute_semantic::weights_1; },
     of_primitive(refusal_reason::weight_set_missing, 4)},
    {"weight sets of two component types",
     [](skinned_triangle& d) {
         d.primitive().attributes.push_back(
             {attribute_semantic::weights_1,
              d.of(component_type::u8, element_type::vec4, std::vector<std::uint8_t>(12), view_target::none, true)});
     },
     of_primitive(refusal_reason::weight_sets_differ, 5121, 5126)},
    {"weights that miss one", [](skinned_triangle& d) { d.put(d.weights, 4, 0.999F); },
     of_primitive(refusal_reason::weight_sum, 1)},
    {"a negative weight that still sums to one",
     [](skinned_triangle& d) {
         d.put(d.weights, 8, 1.25F);
         d.put(d.weights, 9, -0.25F);
     },
     of_primitive(refusal_reason::weight_sum, 2)},
    {"a weight that is not a number", [](skinned_triangle& d) { d.put(d.weights, 0, not_a_number); },
     of_primitive(refusal_reason::weight_sum, 0)},
    {"two sets that sum past one",
     [](skinned_triangle& d) { add_second_weights(d, {0, 0, 0, 0, 0.5F, 0, 0, 0, 0, 0, 0, 0}); },
     of_primitive(refusal_reason::weight_sum, 1)},
    {"signed indices",
     [](skinned_triangle& d) {
         d.primitive().indices = d.of(component_type::i16, element_type::scalar, std::vector<std::int16_t>{0, 1, 2});
     },
     of_primitive(refusal_reason::index_format, 5122)},
    {"sparse indices",
     [](skinned_triangle& d) {
         const sparse_row sparse{1,
                                 d.values(std::vector<std::uint16_t>{0}),
                                 0,
                                 component_type::u16,
                                 d.values(std::vector<std::uint16_t>{1}),
                                 0};
         d.row(d.indices).sparse = sparse;
     },
     of_primitive(refusal_reason::index_sparse, 5)},
    {"indices in a vertex view", [](skinned_triangle& d) { index_in(d, view_target::vertices); },
     of_primitive(refusal_reason::index_view_target, 10)},
    {"strided indices", [](skinned_triangle& d) { index_in(d, view_target::none, 4); },
     of_primitive(refusal_reason::index_view_strided, 4)},
    {"two corners of a triangle", [](skinned_triangle& d) { d.row(d.indices).count = 2; },
     of_primitive(refusal_reason::index_count_for_mode, 2, 4)},
    {"an index past the vertices", [](skinned_triangle& d) { d.put(d.indices, 2, std::uint16_t{3}); },
     of_primitive(refusal_reason::index_past_vertices, 3, 3)},
    {"a list names the first index of a drawn triangle, not the largest",
     [](skinned_triangle& d) { draw(d, 4, {0, 9, 9, 0, 1, 7, 8, 1, 0}); },
     of_primitive(refusal_reason::index_past_vertices, 7, 3)},
    {"a strip takes every second triangle in the order that it draws",
     [](skinned_triangle& d) { draw(d, 5, {5, 5, 9, 0}); }, of_primitive(refusal_reason::index_past_vertices, 9, 3)},
    {"a fan", [](skinned_triangle& d) { draw(d, 6, {8, 9, 9, 1}); },
     of_primitive(refusal_reason::index_past_vertices, 8, 3)},
    {"an index that only a dropped triangle holds", [](skinned_triangle& d) { draw(d, 4, {0, 1, 2, 9, 9, 0}); },
     of_primitive(refusal_reason::index_past_vertices_undrawn, 9, 3)},
    {"an index past the vertices of points", [](skinned_triangle& d) { draw(d, 0, {0, 1, 9}); },
     of_primitive(refusal_reason::index_past_vertices_undrawn, 9, 3)},
    {"a drawn index in the primitive behind a dropped one",
     [](skinned_triangle& d) {
         draw(d, 4, {0, 1, 2, 9, 9, 0});
         d.tables.meshes[0].primitives.push_back(d.primitive());
         d.tables.meshes[0].primitives[1].indices =
             d.of(component_type::u16, element_type::scalar, std::vector<std::uint16_t>{0, 1, 7}, view_target::indices);
     },
     {refusal_reason::index_past_vertices, gltf_table::primitives, 1, 7, 3}},
}};

void add_attribute(skinned_triangle& d, attribute_semantic semantic, element_type element,
                   const std::vector<float>& data) {
    d.primitive().attributes.push_back({semantic, d.floats(element, data)});
}

void animate(skinned_triangle& d, animated_property property) {
    d.tables.animations.push_back({.sampler_count = 1, .channels = {{0, node(d, 2), property}}, .name = {}});
}

constexpr refusal of_accessor(std::uint32_t index, std::uint64_t element) {
    return {refusal_reason::accessor_value_not_finite, gltf_table::accessors, index, element, 0};
}

// The first accessor that a rule adds is number 9.
constexpr std::array<rule, 5> finite_rules{{
    {"a texture coordinate",
     [](skinned_triangle& d) {
         add_attribute(d, attribute_semantic::texcoord_0, element_type::vec2, {0, 0, 0, infinity, 1, 0});
     },
     of_accessor(9, 1)},
    {"a colour",
     [](skinned_triangle& d) {
         add_attribute(d, attribute_semantic::color_0, element_type::vec4,
                       {1, 1, 1, 1, 1, 1, 1, 1, 1, not_a_number, 1, 1});
     },
     of_accessor(9, 2)},
    {"a weight laid over good base data",
     [](skinned_triangle& d) {
         const std::vector<std::uint16_t> keys{1};
         const std::vector<float> weight{not_a_number, 0, 0, 0};
         d.row(d.weights).sparse = sparse_row{1, d.values(keys), 0, component_type::u16, d.values(weight), 0};
     },
     of_accessor(4, 1)},
    {"a key time",
     [](skinned_triangle& d) {
         animate(d, animated_property::translation);
         d.put(d.times, 1, not_a_number);
     },
     of_accessor(7, 1)},
    {"a key value",
     [](skinned_triangle& d) {
         animate(d, animated_property::scale);
         d.put(d.moves, 2, -infinity);
     },
     of_accessor(8, 0)},
}};

constexpr std::array<rule, 13> node_rules{{
    {"a node with two parents", [](skinned_triangle& d) { d.tables.nodes[0].children.push_back(node(d, 3)); },
     of_node(3, refusal_reason::node_two_parents, 2)},
    {"a cycle", [](skinned_triangle& d) { d.tables.nodes[3].children.push_back(node(d, 0)); },
     of_node(0, refusal_reason::node_cycle)},
    {"a scene that lists a child",
     [](skinned_triangle& d) { d.tables.scenes[0].roots = {node(d, 1)}; },
     {refusal_reason::scene_root_has_parent, gltf_table::scenes, 0, 1, 0}},
    {"a matrix beside a translation",
     [](skinned_triangle& d) {
         d.tables.nodes[1].matrix = identity;
         d.tables.nodes[1].translation = {{0, 0, 0}};
     },
     of_node(1, refusal_reason::node_matrix_with_parts)},
    {"a matrix with a fourth row",
     [](skinned_triangle& d) {
         d.tables.nodes[1].matrix = identity;
         present(d.tables.nodes[1].matrix)[3] = 1;
     },
     of_node(1, refusal_reason::node_matrix_not_affine)},
    {"a flat matrix",
     [](skinned_triangle& d) {
         d.tables.nodes[1].matrix = identity;
         present(d.tables.nodes[1].matrix)[10] = 0;
     },
     of_node(1, refusal_reason::node_matrix_not_invertible)},
    {"a skewed matrix",
     [](skinned_triangle& d) {
         d.tables.nodes[1].matrix = identity;
         present(d.tables.nodes[1].matrix)[4] = 0.5F;
     },
     of_node(1, refusal_reason::node_matrix_not_decomposable)},
    {"a translation that is not finite",
     [](skinned_triangle& d) { d.tables.nodes[2].translation = {{0, infinity, 0}}; },
     of_node(2, refusal_reason::node_translation_not_finite)},
    {"a rotation just past unit length", [](skinned_triangle& d) { d.tables.nodes[2].rotation = {{0, 0, 0, 1.0078F}}; },
     of_node(2, refusal_reason::node_rotation_not_unit)},
    {"a scale that is not finite", [](skinned_triangle& d) { d.tables.nodes[2].scale = {{1, 1, not_a_number}}; },
     of_node(2, refusal_reason::node_scale_not_finite)},
    {"morph weights on a node without a mesh", [](skinned_triangle& d) { d.tables.nodes[2].weights = {0, 0}; },
     of_node(2, refusal_reason::morph_weights_without_mesh, 2)},
    {"a skin without a mesh", [](skinned_triangle& d) { d.tables.nodes[2].skin = d.tables.nodes[1].skin; },
     of_node(2, refusal_reason::skin_without_mesh, 0)},
    {"a skinned mesh without joints",
     [](skinned_triangle& d) { d.primitive().attributes[3].semantic = attribute_semantic::other; },
     of_node(1, refusal_reason::skinned_mesh_without_joints, 0)},
}};

constexpr std::array<rule, 10> rig_rules{{
    {"a skin without joints",
     [](skinned_triangle& d) { d.tables.skins[0].joints.clear(); },
     {refusal_reason::skin_without_joints, gltf_table::skins, 0, 0, 0}},
    {"joints in two trees",
     [](skinned_triangle& d) {
         d.tables.nodes.emplace_back();
         d.tables.skins[0].joints[1] = node(d, 4);
     },
     {refusal_reason::skin_joints_in_two_trees, gltf_table::skins, 0, 4, 0}},
    {"one bind matrix for two joints",
     [](skinned_triangle& d) { d.row(d.binds).count = 1; },
     {refusal_reason::inverse_binds_count, gltf_table::skins, 0, 1, 2}},
    {"bind matrices of four numbers",
     [](skinned_triangle& d) { d.row(d.binds).element = element_type::vec4; },
     {refusal_reason::inverse_binds_format, gltf_table::skins, 0, 5126, 0}},
    {"bind matrices in a vertex view",
     [](skinned_triangle& d) { d.view_of(d.binds).target = view_target::vertices; },
     {refusal_reason::inverse_binds_view_target, gltf_table::skins, 0, 6, 0}},
    {"a bind matrix that is not affine",
     [](skinned_triangle& d) { d.put(d.binds, 19, 1.0F); },
     {refusal_reason::inverse_bind_matrix, gltf_table::skins, 0, 1, 0}},
    {"vector keys of an animation",
     [](skinned_triangle& d) { d.tables.animation_samplers[0].input = d.moves; },
     {refusal_reason::animation_input_format, gltf_table::animation_samplers, 0, 2, 0}},
    {"strided keys of an animation",
     [](skinned_triangle& d) { d.view_of(d.times).stride = 4; },
     {refusal_reason::animation_view, gltf_table::animation_samplers, 0, 7, 0}},
    {"matrix values of an animation",
     [](skinned_triangle& d) { d.tables.animation_samplers[0].output = d.binds; },
     {refusal_reason::animation_output_format, gltf_table::animation_samplers, 0, 6, 0}},
    {"a cubic sampler with one value for each key",
     [](skinned_triangle& d) { d.tables.animation_samplers[0].mode = interpolation::cubic_spline; },
     {refusal_reason::animation_output_count, gltf_table::animation_samplers, 0, 2, 6}},
}};

} // namespace

TEST_SUITE("RenderGltfContent") {
    TEST_CASE("InstancedPrimitivesAreBoundedBeforeGeometryAllocates") {
        built_document document;
        accessor_row positions;
        positions.element = element_type::vec3;
        positions.count = 126;
        primitive_row primitive;
        primitive.attributes = {{attribute_semantic::position, document.add(positions)}};
        document.tables.meshes.push_back({.primitives = {primitive}});
        document.tables.nodes.resize(65536);
        for (auto& row : document.tables.nodes)
            row.mesh = mesh_index::check(0, 1, {});
        work_count work;
        const auto allowed = document.check(work);
        const auto before = work.elements();
        CHECK(budget_geometry(document.tables, allowed, work) == 126 * std::uint32_t{65536});
        CHECK(work.elements() - before == 126 * std::uint64_t{65536});

        document.tables.accessors[0].count = 129;
        const auto denied = document.check(work);
        const auto before_refusal = work.elements();
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(budget_geometry(document.tables, denied, work)); }),
                      of_primitive(refusal_reason::corners_over_budget, 129 * std::uint64_t{65536}, 8388608));
        CHECK(work.elements() == before_refusal);
    }

    TEST_CASE("GeometryUsesTheReaderVisitBudget") {
        skinned_triangle document;
        work_count work;
        const auto content = document.check(work);
        work.visit(limits::visited_elements.most - work.elements() - 2, {});
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(budget_geometry(document.tables, content, work)); }),
                      (refusal{refusal_reason::visits_over_budget, gltf_table::file, 0,
                               limits::visited_elements.most + 1, limits::visited_elements.most}));
    }

    TEST_CASE("APairOfWeightAccessorsIsChargedForBoth") {
        skinned_triangle document;
        const auto second = document.floats(element_type::vec4, std::vector<float>(12));
        work_count admission;
        const auto content = document.check(admission);
        const auto judge = [&](std::uint64_t left) {
            work_count work;
            work.visit(limits::visited_elements.most - left, {});
            accessor_scans scans(content.accessors, document.tables.accessors, work);
            return refusal_of([&] { static_cast<void>(scans.bad_weight_pair(document.weights, second)); });
        };
        CHECK_FALSE(judge(6));
        CHECK_REFUSAL(judge(5),
                      (refusal{refusal_reason::visits_over_budget, gltf_table::accessors, document.weights.get(),
                               limits::visited_elements.most + 1, limits::visited_elements.most}));
    }

    TEST_CASE("EveryVertexAndIndexRuleRefusesWithItsOwnReason") {
        CHECK_FALSE(skinned_triangle{}.refused());
        expect(vertex_rules);
    }

    TEST_CASE("EveryNodeSkinAndSamplerRuleRefusesWithItsOwnReason") {
        expect(node_rules);
        expect(rig_rules);
    }

    TEST_CASE("AValueThatABuildHandsOutHasToBeFinite") {
        expect(finite_rules);

        skinned_triangle unread;
        add_attribute(unread, attribute_semantic::other, element_type::scalar, {0, not_a_number, 0});
        animate(unread, animated_property::weights);
        unread.put(unread.times, 1, not_a_number);
        CHECK_FALSE(unread.refused());
    }

    TEST_CASE("AnEmissiveFactorPastEveryFloatNamesItsMaterial") {
        skinned_triangle source;
        source.tables.materials.resize(2);
        source.tables.materials[1].emissive_factor = {0, 4, 0};
        source.tables.materials[1].emissive_strength = 1e38F;
        const auto document = source.load();
        const auto material = material_index::check(1, 2, {});
        CHECK_REFUSAL(refusal_of([&] { static_cast<void>(material_record_of(document, material)); }),
                      (refusal{refusal_reason::arithmetic_overflow, gltf_table::materials, 1, 0, 0}));
    }

    TEST_CASE("InverseBindsAreJudgedOnTheDataThatIsHandedOut") {
        constexpr refusal first_matrix{refusal_reason::inverse_bind_matrix, gltf_table::skins, 0, 0, 0};
        {
            INFO("a sparse part without base data");
            skinned_triangle document;
            lay_over_binds(document, {0, 1}, skinned_triangle::two_identities());
            document.row(document.binds).view.reset();
            CHECK_REFUSAL(document.refused(), first_matrix);
        }
        {
            INFO("a sparse part over base data that is not a number");
            skinned_triangle document;
            document.put(document.binds, 0, not_a_number);
            lay_over_binds(document, {0, 1}, skinned_triangle::two_identities());
            CHECK_REFUSAL(document.refused(), first_matrix);
        }
        {
            INFO("a zero matrix laid over good base data");
            skinned_triangle document;
            lay_over_binds(document, {1}, std::vector<float>(16));
            const auto refused = document.refused();
            CHECK_FALSE(refused);
            if (!refused) {
                work_count work;
                const auto rig = load_skinned(document.load(), {true, false}, work).rig;
                CHECK(rig.inverse_binds == std::vector<matrix_values>{identity, identity});
            }
        }
    }

    TEST_CASE("ValuesInsideEveryToleranceAreAccepted") {
        const auto accepted = [](void (*bend)(skinned_triangle&)) {
            skinned_triangle document;
            bend(document);
            return !document.refused();
        };
        CHECK(accepted([](skinned_triangle& d) { d.put(d.normal, 8, 1.0067F); }));
        CHECK(accepted([](skinned_triangle& d) { d.tables.nodes[2].rotation = {{0, 0, 0, 1.0076F}}; }));
        CHECK(accepted([](skinned_triangle& d) {
            d.put(d.weights, 0, 0.5F);
            d.put(d.weights, 1, 0.5000003F); // within 2e-7 for each of two weights
        }));
        CHECK_FALSE(accepted([](skinned_triangle& d) { d.put(d.weights, 1, 0.500001F); }));
        CHECK(accepted([](skinned_triangle& d) {
            d.put(d.weights, 4, 0.5F);
            add_second_weights(d, {0, 0, 0, 0, 0.5F, 0, 0, 0, 0, 0, 0, 0});
        }));
        CHECK(accepted([](skinned_triangle& d) {
            std::vector<std::uint8_t> bytes{255, 0, 0, 0, 128, 127, 0, 0, 1, 1, 1, 252};
            d.primitive().attributes[4].accessor =
                d.of(component_type::u8, element_type::vec4, bytes, view_target::vertices, true);
        }));
        CHECK_FALSE(accepted([](skinned_triangle& d) {
            d.primitive().attributes[4].accessor =
                d.of(component_type::u8, element_type::vec4,
                     std::vector<std::uint8_t>{254, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0}, view_target::vertices, true);
        }));
        CHECK(accepted([](skinned_triangle& d) { index_in(d, view_target::none); }));
        // One accessor may stand for two attributes, and a scalar animation output is morph weights of any count.
        CHECK(accepted(
            [](skinned_triangle& d) { d.primitive().attributes.push_back({attribute_semantic::other, d.position}); }));
        CHECK(accepted([](skinned_triangle& d) { d.tables.animation_samplers[0].output = d.times; }));
    }

    TEST_CASE("AJointIsMeasuredAgainstTheLargestSkinOfItsMesh") {
        skinned_triangle document;
        document.put(document.joints, 9, std::uint8_t{2});
        document.tables.skins.push_back({.joints = {node(document, 2), node(document, 3), node(document, 0)}});
        document.tables.nodes[3].mesh = document.tables.nodes[1].mesh;
        document.tables.nodes[3].skin = skin_index::check(1, 2, {});
        CHECK_FALSE(document.refused());
        // Without a skin on any node of the mesh there is no joint count to hold it to.
        document.tables.nodes[1].skin.reset();
        document.tables.nodes[3].skin.reset();
        document.put(document.joints, 9, std::uint8_t{200});
        CHECK_FALSE(document.refused());
        // A joint past every index of the format is refused all the same.
        std::vector<float> huge(12);
        huge[9] = 1e30F;
        document.primitive().attributes[3].accessor =
            document.of(component_type::f32, element_type::vec4, huge, view_target::vertices);
        CHECK(document.refused() == of_primitive(refusal_reason::joint_out_of_range, 4294967296, 2147483647));
    }

    TEST_CASE("DocumentValidationUsesNearestRoundingAndRestoresCallerState") {
        const khaoz::test::RestoreFpEnvironment restore;
        const auto validate = [](float x) {
            skinned_triangle triangle;
            triangle.put(triangle.normal, 0, x);
            triangle.put(triangle.normal, 1, 0.5F);
            triangle.put(triangle.normal, 2, 0.0F);
            triangle.tables.buffers.push_back(
                {triangle.bytes.size(), {.origin = byte_origin::binary_chunk, .data = {}}});
            opened_document opened{
                .tables = std::move(triangle.tables), .binary = byte_view{triangle.bytes, {}}, .requests = {}};
            work_count work;
            const int caller_flags = khaoz::test::seed_fp_exceptions();
            const auto result = refusal_of([&] { static_cast<void>(load_document(std::move(opened), {}, work)); });
            const int flags_after = std::fetestexcept(FE_ALL_EXCEPT);
            CHECK(flags_after == caller_flags);
            return result;
        };
        for (const int rounding : {FE_TONEAREST, FE_UPWARD, FE_DOWNWARD, FE_TOWARDZERO}) {
            CAPTURE(rounding);
            khaoz::test::set_fp_rounding(rounding);
            // sqrt(x*x + 0.25F) rounds to 1.006739974F at nearest and 1.006740093F upward.
            CHECK_FALSE(validate(0.8737994432449341F));
            CHECK(std::fegetround() == rounding);
            CHECK_REFUSAL(validate(0.875F), of_primitive(refusal_reason::normal_not_unit));
            CHECK(std::fegetround() == rounding);
        }
    }

    TEST_CASE("QuantisationAllowsIntegerPositions") {
        skinned_triangle document;
        accessor_row& positions = document.row(document.position);
        positions.view = document.values(std::vector<std::int16_t>(12), view_target::vertices, 8);
        positions.component = component_type::i16;
        CHECK(document.refused() == of_primitive(refusal_reason::attribute_format, 0));
        document.tables.quantized = true;
        CHECK_FALSE(document.refused());
    }

    TEST_CASE("AnIndexOfTheRestartValueIsRefusedEvenInsideTheVertices") {
        built_document document;
        const accessor_index positions = document.floats(element_type::vec3, std::vector<float>(900));
        primitive_row primitive;
        primitive.attributes = {{attribute_semantic::position, positions}};
        primitive.indices = document.of(component_type::u8, element_type::scalar, std::vector<std::uint8_t>{0, 1, 255});
        document.tables.meshes.push_back({.primitives = {primitive}});
        CHECK(document.refused() == of_primitive(refusal_reason::index_restart_value, 2));
    }

    TEST_CASE("NodeTreesStopAtTheirDepthLimit") {
        const auto chain = [](std::uint32_t length) {
            built_document document;
            document.tables.nodes.resize(length);
            for (std::uint32_t index = 0; index + 1 < length; ++index)
                document.tables.nodes[index].children = {node(document, index + 1)};
            return document;
        };
        CHECK_FALSE(chain(256).refused());
        CHECK(chain(257).refused() == of_node(256, refusal_reason::node_too_deep, 257, 256));
    }

    TEST_CASE("AnIndexPastItsTableIsRefused") {
        const subject at{gltf_table::nodes, 3};
        CHECK(accessor_index::check(4, 5, at).get() == 4);
        CHECK(refusal_of([&] { static_cast<void>(accessor_index::check(5, 5, at)); }) ==
              of_node(3, refusal_reason::index_out_of_range, 5, 5));
    }

    TEST_CASE("ImagesAreKnownByTheirFirstBytesAndAnUnknownOneIsNoRefusal") {
        built_document document;
        const std::vector<std::vector<std::uint8_t>> contents{
            {0x89, 0x50, 0x4E, 0x47}, {0xFF, 0xD8, 0xFF, 0xE0}, {0x52, 0x49, 0x46, 0x46}, {0x89, 0x50, 0x4E}};
        for (const auto& content : contents)
            document.tables.images.push_back({.view = document.values(content)});
        document.tables.images.push_back({});
        work_count work;
        const checked_content checked = document.check(work);
        CHECK(checked.images == std::vector<image_kind>{image_kind::png, image_kind::jpeg, image_kind::unreadable,
                                                        image_kind::unreadable, image_kind::unreadable});

        // A view that is meant for the GPU holds no image.
        for (const view_target target : {view_target::vertices, view_target::indices}) {
            document.tables.views[present(document.tables.images[1].view).get()].target = target;
            CHECK(document.refused() == refusal{refusal_reason::image_view_target, gltf_table::images, 1, 0, 0});
        }
    }
}
