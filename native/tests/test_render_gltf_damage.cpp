#include "gltf_test_models.hpp"
#include "render/gltf/animations.hpp"
#include "render/gltf/coverage_source.hpp"
#include "render/gltf/geometry.hpp"
#include "render/gltf/limits.hpp"
#include "render/gltf/skeleton.hpp"
#include "render/gltf/skinned_geometry.hpp"
#include "render/gltf/world_matrices.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cctype>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <optional>
#include <random>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

// Damaged copies of two models that between them use every part of the reader. Each must be answered with a refusal
// or with a document whose every range and index holds, which the address and undefined behaviour job watches.
namespace {

using namespace khaoz::test::gltf;

constexpr std::uint32_t seed = 20261227;

// The reasons no damaged copy meets. Each has a row of its own in the test case named above it, and a reason that is
// in neither place fails the run.
constexpr std::array<refusal_reason, 44> rows_elsewhere{
    // geometry: ComposedParentMustStillInvert, InstancingAndDegenerateIndexTriplesConsumeTheCornerBudget,
    // AnAdversarialBucketStopsAtItsProbeLimit
    refusal_reason::invalid_world_transform,
    refusal_reason::no_triangles,
    refusal_reason::weld_probes_over_budget,
    // content: InstancedPrimitivesAreBoundedBeforeGeometryAllocates
    refusal_reason::corners_over_budget,
    // container: AFileAndAJsonChunkPastTheirLimitsAreRefusedBeforeTheyAreRead
    refusal_reason::file_too_large,
    refusal_reason::json_too_large,
    // container: EachContainerRuleRefusesWithItsOwnReason
    refusal_reason::glb_bad_magic,
    refusal_reason::glb_chunk_repeated,
    refusal_reason::glb_binary_not_second,
    // container: ArithmeticOnFileNumbersRefusesInsteadOfWrapping
    refusal_reason::arithmetic_overflow,
    // container: ByteViewsLoadUnalignedLittleEndianAndRefuseEveryReadPastTheirEnd
    refusal_reason::range_outside_bytes,
    // accessors: DecodedBytesOfAllAccessorsAreBoundedEvenWithoutBytesBehindThem
    refusal_reason::decoded_bytes_over_budget,
    // accessors: TheVisitBudgetRefusesAndCountsNothingPastIt
    refusal_reason::visits_over_budget,
    // document: TheTextStopsAtItsDepthStringAndTableLimits
    refusal_reason::table_too_long,
    refusal_reason::too_many_primitives,
    refusal_reason::too_many_attributes,
    refusal_reason::string_too_long,
    // document: EveryRuleOfTheTextRefusesWithItsOwnReason
    refusal_reason::mesh_morph_targets_differ,
    refusal_reason::morph_target_empty,
    // document: BuffersComeFromTheChunkADataUriOrAFile
    refusal_reason::external_without_files,
    // document: ExternalFilesAndAllBuffersTogetherStopAtTheirLimits
    refusal_reason::external_files_too_large,
    // document: PathsAreDecodedOnceNormalisedAndCountedAboveTheFolder
    refusal_reason::external_path_rooted,
    refusal_reason::external_path_names_no_file,
    refusal_reason::external_path_device_name,
    refusal_reason::external_path_part_ending,
    // content: EveryVertexAndIndexRuleRefusesWithItsOwnReason
    refusal_reason::position_not_finite,
    refusal_reason::joint_invalid,
    refusal_reason::weight_sets_differ,
    refusal_reason::index_sparse,
    refusal_reason::index_view_strided,
    refusal_reason::index_past_vertices_undrawn,
    // content: AnIndexOfTheRestartValueIsRefusedEvenInsideTheVertices
    refusal_reason::index_restart_value,
    // content: EveryNodeSkinAndSamplerRuleRefusesWithItsOwnReason
    refusal_reason::node_matrix_with_parts,
    refusal_reason::node_translation_not_finite,
    refusal_reason::node_scale_not_finite,
    refusal_reason::morph_weights_without_mesh,
    refusal_reason::inverse_binds_view_target,
    // skin_budget: SkinBudgetChargesEachPrimitiveEvenWithOneSharedAccessor
    refusal_reason::vertices_over_budget,
    // skin_budget: AnimationBudgetChargesEveryUseOfASharedSamplerAcrossClips
    refusal_reason::keys_over_budget,
    // skinned: SkinAdmissionRefusesMissingSkinAndJointLimitBeforeJointIndices
    refusal_reason::no_skinned_mesh,
    refusal_reason::skin_joint_limit,
    // skinned: JointChecksUseTheFirstMeshSkinAndReportTheFirstBadVertex
    refusal_reason::skin_joint_index,
    // animations: SparseQuaternionRefusalIdentifiesItsSamplerAndAccessor
    refusal_reason::animation_sparse_rotation,
    // coverage: SkinnedCoverageRefusesDistinctSkinReferencesOnEligibleMeshes
    refusal_reason::incompatible_skin,
};
constexpr std::size_t least_cases = 20'000;

struct tally {
    std::size_t cases = 0;
    std::size_t refused = 0;
    std::set<refusal_reason> met;
};

void add_bytes(unsigned& sum, const byte_view& bytes) {
    for (const std::byte value : bytes.bytes())
        sum ^= std::to_integer<unsigned>(value);
}

void walk_sparse(const checked_sparse& sparse, const checked_accessor& accessor, unsigned& sum) {
    const std::uint32_t width = component_bytes(sparse.key_type);
    for (std::uint32_t entry = 0; entry < sparse.count; ++entry) {
        const std::uint64_t at = std::uint64_t{entry} * width;
        const std::uint32_t key = width == 1   ? sparse.keys.u8(at)
                                  : width == 2 ? sparse.keys.u16(at)
                                               : sparse.keys.u32(at);
        if (key >= accessor.count)
            FAIL("a sparse key past its accessor");
        add_bytes(sum, sparse.values.slice(std::uint64_t{entry} * accessor.element_bytes, accessor.element_bytes));
    }
}

// Reads every byte and checks every index the document lets a caller reach.
void walk(const loaded_document& document) {
    unsigned sum = 0;
    for (const checked_view& view : document.content.views)
        add_bytes(sum, view.bytes);
    for (const byte_view& image : document.images)
        add_bytes(sum, image);
    for (const checked_accessor& accessor : document.content.accessors) {
        for (std::uint32_t element = 0; accessor.view && element < accessor.count; ++element)
            add_bytes(sum, accessor.base.slice(std::uint64_t{element} * accessor.stride, accessor.element_bytes));
        if (const std::optional<checked_sparse>& sparse = accessor.sparse)
            walk_sparse(*sparse, accessor, sum);
    }
    for (const mesh_row& mesh : document.tables.meshes) {
        for (const primitive_row& primitive : mesh.primitives) {
            if (!primitive.indices)
                continue;
            const checked_accessor& indices = document.content.accessors[primitive.indices->get()];
            const std::uint32_t vertices =
                document.content.accessors[primitive.attributes.front().accessor.get()].count;
            const std::uint32_t width = component_bytes(indices.component);
            for (std::uint32_t element = 0; indices.view && element < indices.count; ++element) {
                const std::uint64_t at = std::uint64_t{element} * indices.stride;
                const std::uint32_t index = width == 1   ? indices.base.u8(at)
                                            : width == 2 ? indices.base.u16(at)
                                                         : indices.base.u32(at);
                if (index >= vertices)
                    FAIL("an index past its vertices");
            }
        }
    }
    // Kept in a volatile, so that no optimiser drops the reads.
    [[maybe_unused]] const volatile unsigned kept = sum;
}

void check_geometry(const loaded_document& document, work_count initial, tally& counts) {
    constexpr khaoz::fp::runtime_math math{true, true};
    const auto mesh_is_valid = [](const rigid_mesh& mesh) {
        REQUIRE_FALSE(mesh.indices.empty());
        REQUIRE(mesh.indices.size() % 3 == 0);
        CHECK(std::all_of(mesh.indices.begin(), mesh.indices.end(),
                          [&](auto vertex) { return vertex < mesh.vertices.size(); }));
    };
    const auto attempt = [&](const auto& call) {
        auto work = initial;
        try {
            call(work);
        } catch (const refused& error) {
            counts.met.insert(error.record().reason);
            if (error.record().reason == refusal_reason::range_outside_bytes)
                FAIL("a range past the bytes reached geometry: " << error.record());
        }
    };
    attempt([&](work_count& work) { mesh_is_valid(load_geometry(document, math, work)); });
    attempt([&](work_count& work) {
        const auto groups = load_groups(document, math, work);
        REQUIRE_FALSE(groups.empty());
        for (const auto& mesh : groups)
            mesh_is_valid(mesh);
    });
    attempt([&](work_count& work) {
        coverage_source source;
        const auto parts = load_material_parts(document, math, work, {}, &source);
        REQUIRE_FALSE(parts.empty());
        for (const auto& part : parts)
            mesh_is_valid(part.mesh);
    });
    attempt([&](work_count&) { static_cast<void>(load_named_nodes(document, math)); });
    const auto check_skin = [](const skinned_part& part) {
        REQUIRE(part.indices.size() % 3 == 0);
        CHECK(std::ranges::all_of(part.indices, [&](const auto vertex) { return vertex < part.vertices.size(); }));
    };
    attempt([&](work_count& work) { check_skin(load_skinned(document, math, work).geometry); });
    attempt([&](work_count& work) {
        const auto result = load_skinned_part_geometry(document, math, work);
        for (const auto& part : result.parts)
            check_skin(part);
    });
    attempt([&](work_count& work) {
        coverage_source source;
        static_cast<void>(load_skinned_part_geometry(document, math, work, {}, &source));
    });
    attempt([&](work_count& work) {
        for (const auto& part : load_skinned_part_indices(document, work))
            CHECK(part.size() % 3 == 0);
    });
    attempt([&](work_count& work) {
        const auto rig = load_attachment_skeleton(document, math, work);
        CHECK(std::ranges::all_of(rig.joint_to_node, [&](const auto node) { return node < rig.rest_local.size(); }));
    });
    attempt([&](work_count& work) {
        const auto clips = read_animations(document, work);
        CHECK(clips.size() == document.tables.animations.size());
    });
}

void answer(const std::vector<std::byte>& file, tally& counts) {
    static const std::array<std::byte, 4> png{std::byte{0x89}, std::byte{0x50}, std::byte{0x4E}, std::byte{0x47}};
    ++counts.cases;
    try {
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        const std::vector<std::span<const std::byte>> files(opened.requests.size(), png);
        const auto document = load_document(std::move(opened), files, work);
        walk(document);
        check_geometry(document, work, counts);
    } catch (const refused& thrown) {
        ++counts.refused;
        counts.met.insert(thrown.record().reason);
        // The trap of the byte view. It is hit only when an earlier check has let a wrong range through.
        if (thrown.record().reason == refusal_reason::range_outside_bytes)
            FAIL("a range past the bytes reached a read: " << thrown.record());
    }
}

struct span_of_text {
    std::size_t begin;
    std::size_t length;
};

// Every number of the text that does not stand inside a string.
std::vector<span_of_text> numbers_of(std::string_view text) {
    std::vector<span_of_text> result;
    bool in_string = false;
    for (std::size_t index = 0; index < text.size(); ++index) {
        const char here = text[index];
        if (here == '"')
            in_string = !in_string;
        if (in_string || (here != '-' && std::isdigit(static_cast<unsigned char>(here)) == 0))
            continue;
        std::size_t end = index + 1;
        while (end < text.size() && std::string_view{"0123456789.eE+-"}.find(text[end]) != std::string_view::npos)
            ++end;
        result.push_back({index, end - index});
        index = end - 1;
    }
    return result;
}

std::string exchanged(const std::string& text, const span_of_text& part, std::string_view value) {
    std::string result = text;
    result.replace(part.begin, part.length, value);
    return result;
}

void damage_the_container(const std::vector<std::byte>& file, tally& counts) {
    for (std::size_t length = 0; length < file.size(); ++length)
        answer({file.begin(), file.begin() + static_cast<std::ptrdiff_t>(length)}, counts);
    std::uint32_t json_length = 0;
    std::memcpy(&json_length, file.data() + 12, sizeof(json_length));
    const std::array<std::size_t, 7> words{
        0, 4, 8, 12, 16, 20 + std::size_t{json_length}, 24 + std::size_t{json_length}};
    for (const std::size_t word : words) {
        std::uint32_t original = 0;
        std::memcpy(&original, file.data() + word, sizeof(original));
        const std::array<std::uint32_t, 12> values{
            0,          1,          3,          4,         original - 4, original - 1, original + 1, original + 4,
            0x7FFFFFFF, 0x80000000, 0xFFFFFFFC, 0xFFFFFFFF};
        for (const std::uint32_t value : values) {
            std::vector<std::byte> copy = file;
            set_u32(copy, word, value);
            answer(copy, counts);
        }
        for (unsigned bit = 0; bit < 32; ++bit) {
            std::vector<std::byte> copy = file;
            set_u32(copy, word, original ^ (1U << bit));
            answer(copy, counts);
        }
    }
}

void damage_the_numbers(const std::string& model, const std::vector<std::byte>& binary, tally& counts) {
    for (const span_of_text& number : numbers_of(model)) {
        const std::string original = model.substr(number.begin, number.length);
        for (const std::string_view value :
             {"-1", "0", "1", "2147483648", "4294967295", "4294967296", "1e400", "1.5", "null", "\"1\"", "[]", "{}"})
            answer(model_file(exchanged(model, number, value), binary), counts);
        // Offsets, counts and strides near the end of what they point into.
        if (original.find_first_of(".eE-") == std::string::npos && original.size() < 7) {
            const long whole = std::stol(original);
            for (const long step : {-4L, -2L, -1L, 1L, 2L, 4L, 8L, 12L, 16L, 252L, 348L})
                answer(model_file(exchanged(model, number, std::to_string(whole + step)), binary), counts);
        }
    }
}

void swap_the_types(const std::string& model, const std::vector<std::byte>& binary, tally& counts) {
    constexpr std::array<std::string_view, 7> components{"5120", "5121", "5122", "5123", "5124", "5125", "5126"};
    constexpr std::array<std::string_view, 8> elements{"SCALAR", "VEC2", "VEC3", "VEC4",
                                                       "MAT2",   "MAT3", "MAT4", "VEC9"};
    const std::string_view key = "\"componentType\":";
    for (std::size_t at = model.find(key); at != std::string::npos; at = model.find(key, at + 1)) {
        for (const std::string_view component : components) {
            const span_of_text part{at + key.size(), 4};
            answer(model_file(exchanged(model, part, component), binary), counts);
            // Normalised as well, which only the integer types allow.
            answer(model_file(exchanged(model, part, std::string{component} + ",\"normalized\":true"), binary), counts);
        }
    }
    const std::string_view type = "\"type\":\"";
    for (std::size_t at = model.find(type); at != std::string::npos; at = model.find(type, at + 1)) {
        const std::size_t begin = at + type.size();
        const std::size_t length = model.find('"', begin) - begin;
        for (const std::string_view element : elements)
            answer(model_file(exchanged(model, {begin, length}, element), binary), counts);
    }
}

void damage_the_graph(const std::vector<std::byte>& binary, tally& counts) {
    const std::string_view children = R"("children":[3])";
    for (const std::string_view value :
         {R"("children":[0])", R"("children":[2])", R"("children":[3,3])", R"("children":[1])", R"("children":[3,0])"})
        answer(model_file(with(rich_json(), children, value), binary), counts);
    for (const std::size_t length : {2U, 255U, 256U, 257U, 4000U}) {
        std::string chain = R"({"asset":{"version":"2.0"},"nodes":[)";
        for (std::size_t index = 0; index + 1 < length; ++index)
            chain += R"({"children":[)" + std::to_string(index + 1) + "]},";
        answer(model_file(chain + "{}]}"), counts);
        answer(model_file(chain + R"({"children":[0]}]})"), counts);
    }
    for (std::size_t depth = 1; depth <= 200; ++depth) {
        std::string nested = R"({"asset":{"version":"2.0"},"extras":)";
        for (std::size_t level = 0; level < depth; ++level)
            nested += level % 2 == 0 ? "[" : "{\"a\":";
        nested += '0';
        for (std::size_t level = depth; level > 0; --level)
            nested += (level - 1) % 2 == 0 ? "]" : "}";
        answer(model_file(nested + "}"), counts);
    }
    std::string accessors = R"({"asset":{"version":"2.0"},"buffers":[{"byteLength":64}],)"
                            R"("bufferViews":[{"buffer":0,"byteLength":64}],"accessors":[)";
    for (int index = 0; index < 65536; ++index)
        accessors += R"({"bufferView":0,"componentType":5126,"count":4,"type":"VEC4","min":[0,0,0,0],)"
                     R"("max":[1,1,1,1]},)";
    accessors.back() = ']';
    answer(model_file(accessors + "}", std::vector<std::byte>(64)), counts);
}

// Random edits at a constant seed. The generator is fixed by the language, so every run damages the same way.
void damage_at_random(const std::string& model, const std::vector<std::byte>& binary, std::size_t until,
                      tally& counts) {
    // NOLINTNEXTLINE(bugprone-random-generator-seed): a constant seed makes every run damage the same copies.
    std::mt19937 random{seed};
    const auto below = [&](std::size_t limit) { return static_cast<std::size_t>(random()) % limit; };
    const std::vector<std::byte> file = model_file(model, binary);
    constexpr std::string_view alphabet = "0123456789-.e\"{}[],:/ abcxyz\\";
    while (counts.cases < until) {
        std::vector<std::byte> copy = file;
        for (std::size_t edit = 0, edits = 1 + below(4); edit < edits; ++edit)
            copy[below(copy.size())] ^= static_cast<std::byte>(1U << below(8));
        answer(copy, counts);

        std::vector<std::byte> bytes = binary;
        for (std::size_t edit = 0, edits = 1 + below(8); edit < edits; ++edit)
            bytes[below(bytes.size())] = static_cast<std::byte>(random());
        answer(model_file(model, bytes), counts);

        std::string text = model;
        for (std::size_t edit = 0, edits = 1 + below(3); edit < edits; ++edit)
            text[below(text.size())] = alphabet[below(alphabet.size())];
        answer(model_file(text, binary), counts);

        const std::vector<span_of_text> numbers = numbers_of(model);
        const span_of_text number = numbers[below(numbers.size())];
        answer(model_file(exchanged(model, number, std::to_string(below(400))), binary), counts);
    }
}

void check_reasons_met(const tally& counts) {
    for (int value = 0; value <= static_cast<int>(refusal_reason::accessor_value_not_finite); ++value) {
        const auto reason = static_cast<refusal_reason>(value);
        if (counts.met.contains(reason))
            continue;
        MESSAGE("never met: reason " << value);
        CHECK(std::find(rows_elsewhere.begin(), rows_elsewhere.end(), reason) != rows_elsewhere.end());
    }
}

} // namespace

TEST_SUITE("RenderGltfDamage") {
    TEST_CASE("EveryDamagedCopyIsAnsweredWithADocumentOrARefusal") {
        const std::vector<std::byte> binary = rich_binary();
        const std::vector<std::byte> other = varied_binary();
        REQUIRE(binary.size() == 348);
        REQUIRE(other.size() == 240);
        std::vector<std::byte> past = other;
        past[236] = std::byte{3};
        CHECK(refusal_of_model(model_file(varied_json(), past)) ==
              refusal{refusal_reason::index_past_vertices, gltf_table::primitives, 1, 3, 3});
        tally counts;
        const std::array<std::pair<const std::string*, const std::vector<std::byte>*>, 2> models{
            {{&rich_json(), &binary}, {&varied_json(), &other}}};
        for (const auto& [text, bytes] : models) {
            const std::vector<std::byte> file = model_file(*text, *bytes);
            REQUIRE_FALSE(refusal_of_model(file));
            damage_the_container(file, counts);
            damage_the_numbers(*text, *bytes, counts);
            swap_the_types(*text, *bytes, counts);
        }
        damage_the_graph(binary, counts);
        damage_at_random(rich_json(), binary, counts.cases + 6000, counts);
        damage_at_random(varied_json(), other, counts.cases + 6000, counts);
        MESSAGE("damaged cases " << counts.cases << ", refused " << counts.refused);
        CHECK(counts.cases >= least_cases);
        // The damage reaches both answers, so the run is not stopped by one early check.
        CHECK(counts.refused > counts.cases / 4);
        CHECK(counts.cases - counts.refused > counts.cases / 50);
        check_reasons_met(counts);
    }

    TEST_CASE("ManyUsersOfOneLargeAccessorCostOnePassOverIt") {
        constexpr std::uint32_t elements = 100'000;
        constexpr std::uint32_t users = 65'536;
        // Positions and two weight sets, each half of every sum.
        std::vector<std::byte> binary(std::size_t{elements} * (12 + 16 + 16));
        for (std::size_t element = 0; element < elements; ++element) {
            const float half = 0.5F;
            std::memcpy(binary.data() + std::size_t{elements} * 12 + element * 16, &half, sizeof(half));
            std::memcpy(binary.data() + std::size_t{elements} * 28 + element * 16, &half, sizeof(half));
        }
        std::string text = R"({"asset":{"version":"2.0"},"meshes":[{"primitives":[)";
        for (std::uint32_t user = 0; user < users; ++user)
            text += R"({"attributes":{"POSITION":0,"WEIGHTS_0":1,"WEIGHTS_1":2}},)";
        text.back() = ']';
        const std::string count = std::to_string(elements);
        text += "}],\"buffers\":[{\"byteLength\":" + std::to_string(binary.size()) + "}],\"bufferViews\":[";
        text += R"({"buffer":0,"byteLength":)" + std::to_string(std::size_t{elements} * 12) + "},";
        text += R"({"buffer":0,"byteOffset":)" + std::to_string(std::size_t{elements} * 12) + R"(,"byteLength":)" +
                std::to_string(std::size_t{elements} * 32) + "}],\"accessors\":[";
        text += R"({"bufferView":0,"componentType":5126,"type":"VEC3","count":)" + count + "},";
        text += R"({"bufferView":1,"componentType":5126,"type":"VEC4","count":)" + count + "},";
        text += R"({"bufferView":1,"byteOffset":)" + std::to_string(std::size_t{elements} * 16) +
                R"(,"componentType":5126,"type":"VEC4","count":)" + count + "}]}";
        const std::vector<std::byte> file = model_file(text, binary);
        work_count work;
        opened_document opened = open_document(file, file_access::none, work);
        static_cast<void>(load_document(std::move(opened), {}, work));
        // One pass over the positions and one over each of the pair, not one for each of the users.
        CHECK(work.elements() == 3 * std::uint64_t{elements});
    }

    TEST_CASE("AMillionMembersOfOneObjectAreComparedInNLogNSteps") {
        constexpr std::uint32_t members = 1'000'000;
        std::string text = R"({"asset":{"version":"2.0"},"extras":{)";
        for (std::uint32_t member = 0; member < members; ++member)
            text += "\"" + std::to_string(member) + "\":0,";
        text.back() = '}';
        text += '}';
        work_count work;
        const std::vector<std::byte> file = model_file(text);
        static_cast<void>(open_document(file, file_access::files, work));
        // A million members sort in about 20 million comparisons. Each with each would be 500 thousand million.
        CHECK(work.members() >= members);
        CHECK(work.members() < 50 * std::uint64_t{members});
        const std::vector<std::byte> twice = model_file(with(text, R"("999999":0)", R"("999998":0)"));
        CHECK(refusal_of([&] { static_cast<void>(open_document(twice, file_access::files, work)); }) ==
              refusal{refusal_reason::json_duplicate_member, gltf_table::json, 0, members - 1, 0});
    }
}
