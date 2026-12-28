#include "gltf_test_tables.hpp"
#include "render/gltf/limits.hpp"
#include "render/gltf/matrix_checks.hpp"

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

// One view of 64 bytes and one accessor on it, which each case bends.
struct one_accessor : built_document {
    one_accessor() {
        accessor_row row;
        row.view = view(std::vector<std::byte>(64));
        row.component = component_type::f32;
        row.element = element_type::vec3;
        row.count = 4;
        add(row);
    }

    buffer_view_row& bytes_view() { return tables.views[0]; }
    accessor_row& accessor() { return tables.accessors[0]; }
};

struct rule {
    const char* name;
    void (*bend)(one_accessor&);
    refusal_reason reason;
    gltf_table table;
    std::uint64_t found;
    std::uint64_t bound;
};

constexpr std::uint64_t most = std::numeric_limits<std::uint64_t>::max();

constexpr gltf_table views = gltf_table::buffer_views;
constexpr gltf_table accessors = gltf_table::accessors;

constexpr std::array<rule, 24> range_rules{{
    {"an empty view", [](one_accessor& d) { d.bytes_view().length = 0; }, refusal_reason::view_empty, views, 0, 0},
    {"a view past its buffer", [](one_accessor& d) { d.bytes_view().offset = 4; }, refusal_reason::view_past_buffer,
     views, 68, 64},
    {"a view whose end overflows", [](one_accessor& d) { d.bytes_view().offset = most; },
     refusal_reason::arithmetic_overflow, views, 0, 0},
    {"a stride below four", [](one_accessor& d) { d.bytes_view().stride = 2; }, refusal_reason::view_stride_invalid,
     views, 2, 252},
    {"a stride over 252", [](one_accessor& d) { d.bytes_view().stride = 256; }, refusal_reason::view_stride_invalid,
     views, 256, 252},
    {"a stride not a multiple of four", [](one_accessor& d) { d.bytes_view().stride = 14; },
     refusal_reason::view_stride_invalid, views, 14, 252},
    {"a stride on indices",
     [](one_accessor& d) {
         d.bytes_view().stride = 12;
         d.bytes_view().target = view_target::indices;
     },
     refusal_reason::view_stride_invalid, views, 12, 252},
    {"a stride over the view", [](one_accessor& d) { d.bytes_view().stride = 68; },
     refusal_reason::view_stride_over_length, views, 68, 64},
    {"no element", [](one_accessor& d) { d.accessor().count = 0; }, refusal_reason::accessor_empty, accessors, 0, 0},
    {"too many elements, with no view behind them",
     [](one_accessor& d) {
         d.accessor().view.reset();
         d.accessor().count = limits::accessor_elements.most + 1;
     },
     refusal_reason::accessor_too_long, accessors, 16'777'217, 16'777'216},
    {"normalised floats", [](one_accessor& d) { d.accessor().normalized = true; },
     refusal_reason::accessor_normalized_type, accessors, 5126, 0},
    {"an offset without a view",
     [](one_accessor& d) {
         d.accessor().view.reset();
         d.accessor().offset = 0;
     },
     refusal_reason::accessor_offset_without_view, accessors, 0, 0},
    {"bounds of another size", [](one_accessor& d) { d.accessor().min = {0, 0}; }, refusal_reason::accessor_bounds_size,
     accessors, 2, 3},
    {"a maximum of another size than the minimum",
     [](one_accessor& d) {
         d.accessor().min = {0, 0, 0};
         d.accessor().max = {0, 0};
     },
     refusal_reason::accessor_bounds_size, accessors, 2, 3},
    {"a stride below the element", [](one_accessor& d) { d.bytes_view().stride = 8; },
     refusal_reason::accessor_stride_below_element, accessors, 8, 12},
    {"floats in an index view", [](one_accessor& d) { d.bytes_view().target = view_target::indices; },
     refusal_reason::index_view_format, accessors, 5126, 0},
    {"vertex elements that are no multiple of four",
     [](one_accessor& d) {
         d.bytes_view().target = view_target::vertices;
         d.accessor().component = component_type::u16;
     },
     refusal_reason::vertex_element_unaligned, accessors, 6, 4},
    {"an offset not aligned to the component", [](one_accessor& d) { d.accessor().offset = 2; },
     refusal_reason::accessor_unaligned, accessors, 2, 4},
    {"a view offset that leaves the accessor unaligned",
     [](one_accessor& d) {
         d.bytes_view().offset = 2;
         d.bytes_view().length = 62;
     },
     refusal_reason::accessor_unaligned, accessors, 2, 4},
    {"one element too many", [](one_accessor& d) { d.accessor().count = 6; }, refusal_reason::accessor_past_view,
     accessors, 72, 64},
    {"a last element past the view", [](one_accessor& d) { d.accessor().offset = 20; },
     refusal_reason::accessor_past_view, accessors, 68, 64},
    {"a strided last element past the view", [](one_accessor& d) { d.bytes_view().stride = 20; },
     refusal_reason::accessor_past_view, accessors, 72, 64},
    {"an offset whose end overflows", [](one_accessor& d) { d.accessor().offset = most - 3; },
     refusal_reason::arithmetic_overflow, accessors, 0, 0},
    {"a view offset and an accessor offset whose sum overflows",
     [](one_accessor& d) {
         d.bytes_view().offset = 4;
         d.bytes_view().length = 60;
         d.accessor().offset = most - 3;
     },
     refusal_reason::arithmetic_overflow, accessors, 0, 0},
}};

struct sparse_rule {
    const char* name;
    void (*bend)(sparse_row&, built_document&);
    refusal_reason reason;
    std::uint64_t found;
    std::uint64_t bound;
};

} // namespace

TEST_SUITE("RenderGltfAccessors") {
    TEST_CASE("EveryRangeStrideAndAlignmentRuleRefusesWithItsOwnReason") {
        CHECK_FALSE(one_accessor{}.refused());
        for (const rule& each : range_rules) {
            INFO(std::string_view{each.name});
            one_accessor document;
            each.bend(document);
            CHECK_REFUSAL(document.refused(), (refusal{each.reason, each.table, 0, each.found, each.bound}));
        }
    }

    TEST_CASE("AStridedOffsetAccessorEndsAtTheLastElementAndNotAtTheLastStride") {
        one_accessor document;
        document.bytes_view().stride = 16;
        document.accessor().offset = 4;
        // 4 + 16 * 3 + 12 is 64, one more stride would be 68.
        CHECK_FALSE(document.refused());
    }

    TEST_CASE("EverySparseRuleRefusesWithItsOwnReason") {
        const auto build = [] {
            one_accessor document;
            sparse_row sparse{2,
                              document.values(std::vector<std::uint16_t>{1, 3}),
                              0,
                              component_type::u16,
                              document.values(std::vector<float>(6)),
                              0};
            document.accessor().sparse = sparse;
            return document;
        };
        CHECK_FALSE(build().refused());

        const std::array<sparse_rule, 9> rules{{
            {"no entry", [](sparse_row& s, built_document&) { s.count = 0; }, refusal_reason::sparse_empty, 0, 0},
            {"more entries than elements", [](sparse_row& s, built_document&) { s.count = 5; },
             refusal_reason::sparse_over_accessor, 5, 4},
            {"float keys", [](sparse_row& s, built_document&) { s.key_type = component_type::f32; },
             refusal_reason::sparse_index_type, 5126, 0},
            {"signed keys", [](sparse_row& s, built_document&) { s.key_type = component_type::i16; },
             refusal_reason::sparse_index_type, 5122, 0},
            {"strided keys", [](sparse_row& s, built_document& d) { d.tables.views[s.key_view.get()].stride = 4; },
             refusal_reason::sparse_view_strided, 4, 0},
            {"targeted values",
             [](sparse_row& s, built_document& d) {
                 d.tables.views[s.value_view.get()].target = view_target::vertices;
             },
             refusal_reason::sparse_view_strided, 0, 0},
            {"keys past their view", [](sparse_row& s, built_document&) { s.key_offset = 2; },
             refusal_reason::accessor_past_view, 6, 4},
            {"unaligned values", [](sparse_row& s, built_document&) { s.value_offset = 2; },
             refusal_reason::accessor_unaligned, 70, 4},
            {"values past their view", [](sparse_row& s, built_document&) { s.value_offset = 4; },
             refusal_reason::accessor_past_view, 28, 24},
        }};
        for (const sparse_rule& each : rules) {
            INFO(std::string_view{each.name});
            auto document = build();
            each.bend(present(document.accessor().sparse), document);
            CHECK_REFUSAL(document.refused(), (refusal{each.reason, accessors, 0, each.found, each.bound}));
        }

        auto outside = build();
        const view_index keys = present(outside.accessor().sparse).key_view;
        outside.bytes[outside.tables.views[keys.get()].offset + 2] = std::byte{4};
        CHECK(outside.refused() == refusal{refusal_reason::sparse_index_out_of_range, accessors, 0, 4, 4});
    }

    TEST_CASE("SparseEntriesReplaceElementsWithTheLastOfAKeyWinningInAnyOrder") {
        built_document document;
        const accessor_index normals = document.floats(element_type::vec3, {0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1});
        const sparse_row sparse{3,
                                document.values(std::vector<std::uint16_t>{2, 0, 2}),
                                0,
                                component_type::u16,
                                document.values(std::vector<float>{5, 0, 0, 0, 1, 0, 1, 0, 0}),
                                0};
        document.tables.accessors[normals.get()].sparse = sparse;
        primitive_row primitive;
        primitive.attributes = {{attribute_semantic::normal, normals}};
        document.tables.meshes.push_back({.primitives = {primitive}});
        CHECK_FALSE(document.refused());

        // Without the last entry, element 2 keeps the first one for its key, which is not unit length.
        present(document.tables.accessors[normals.get()].sparse).count = 2;
        CHECK(document.refused() == refusal{refusal_reason::normal_not_unit, gltf_table::primitives, 0, 2, 0});
    }

    TEST_CASE("DecodedBytesOfAllAccessorsAreBoundedEvenWithoutBytesBehindThem") {
        built_document document;
        accessor_row row;
        row.element = element_type::vec4;
        row.count = limits::accessor_elements.most;
        for (int index = 0; index < 4; ++index)
            document.add(row);
        CHECK_FALSE(document.refused());
        document.add(row);
        CHECK(document.refused() == refusal{refusal_reason::decoded_bytes_over_budget, accessors, 4,
                                            1280 * limits::mebibyte, 1024 * limits::mebibyte});

        // A sparse accessor counts four more bytes for each element, for the table of its replacements.
        built_document sparse;
        accessor_row replaced;
        replaced.component = component_type::u32;
        replaced.count = limits::accessor_elements.most;
        replaced.sparse = sparse_row{1,
                                     sparse.values(std::vector<std::uint16_t>{0}),
                                     0,
                                     component_type::u16,
                                     sparse.values(std::vector<std::uint32_t>{0}),
                                     0};
        for (int index = 0; index < 9; ++index)
            sparse.add(replaced);
        const std::array<byte_view, 1> buffers{byte_view{sparse.bytes, {gltf_table::buffers, 0}}};
        const std::vector<checked_view> checked = check_views(sparse.tables.views, buffers);
        CHECK(refusal_of([&] { static_cast<void>(check_accessors(sparse.tables.accessors, checked)); }) ==
              refusal{refusal_reason::decoded_bytes_over_budget, accessors, 8, 1152 * limits::mebibyte,
                      1024 * limits::mebibyte});
    }

    TEST_CASE("MinAndMaxHoldEveryElementAsStoredAndOnlyTheBaseOfASparseAccessor") {
        built_document document;
        const accessor_index raw = document.of(component_type::u8, element_type::scalar,
                                               std::vector<std::uint8_t>{0, 128, 200, 7}, view_target::none, true);
        const auto bounds = [&](double low, double high) {
            document.tables.accessors[raw.get()].min = {low};
            document.tables.accessors[raw.get()].max = {high};
        };
        bounds(0, 200);
        CHECK_FALSE(document.refused()); // the stored integers are compared, not their normalised value
        bounds(0, 199);
        CHECK(document.refused() == refusal{refusal_reason::accessor_value_outside_bounds, accessors, 0, 2, 0});
        bounds(1, 200);
        CHECK(document.refused() == refusal{refusal_reason::accessor_value_outside_bounds, accessors, 0, 0, 0});

        // The loader of today compares the base data, so a sparse value outside the bounds passes.
        const sparse_row sparse{1,
                                document.values(std::vector<std::uint8_t>{1}),
                                0,
                                component_type::u8,
                                document.values(std::vector<std::uint8_t>{255}),
                                0};
        document.tables.accessors[raw.get()].sparse = sparse;
        bounds(0, 200);
        CHECK_FALSE(document.refused());

        // Signed scalars below zero are compared as they are stored.
        const accessor_index narrow =
            document.of(component_type::i8, element_type::scalar, std::vector<std::int8_t>{-1, 0, 0, 0});
        const accessor_index wide =
            document.of(component_type::i16, element_type::scalar, std::vector<std::int16_t>{-1, 0});
        for (const accessor_index negative : {narrow, wide}) {
            document.tables.accessors[negative.get()].min = {-1};
            document.tables.accessors[negative.get()].max = {0};
        }
        CHECK_FALSE(document.refused());
    }

    TEST_CASE("TheVisitBudgetRefusesAndCountsNothingPastIt") {
        work_count work;
        const subject at{gltf_table::accessors, 9};
        work.visit(limits::visited_elements.most - 1, at);
        work.visit(1, at);
        CHECK(work.elements() == limits::visited_elements.most);
        CHECK(refusal_of([&] { work.visit(1, at); }) == refusal{refusal_reason::visits_over_budget, accessors, 9,
                                                                limits::visited_elements.most + 1,
                                                                limits::visited_elements.most});
        CHECK(work.elements() == limits::visited_elements.most);
    }

    TEST_CASE("AnAccessorAndAWeightPairAreReadOnceHoweverManyPrimitivesUseThem") {
        constexpr std::uint32_t users = 1000;
        constexpr std::uint32_t count = 3000;
        built_document document;
        const accessor_index positions =
            document.floats(element_type::vec3, std::vector<float>(std::size_t{count} * 3));
        std::vector<float> half(std::size_t{count} * 4);
        for (std::size_t element = 0; element < count; ++element)
            half[element * 4] = 0.5F;
        const accessor_index first = document.floats(element_type::vec4, half);
        const accessor_index second = document.floats(element_type::vec4, half);
        primitive_row primitive;
        primitive.attributes = {{attribute_semantic::position, positions},
                                {attribute_semantic::weights_0, first},
                                {attribute_semantic::weights_1, second}};
        document.tables.meshes.push_back({.primitives = std::vector<primitive_row>(users, primitive)});

        work_count work;
        static_cast<void>(document.check(work));
        // One pass over the positions and one over each of the pair.
        CHECK(work.elements() == 3 * count);
    }
}
