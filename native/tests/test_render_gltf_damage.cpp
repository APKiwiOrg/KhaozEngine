#include "gltf_test_json.hpp"
#include "render/gltf/limits.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cctype>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <random>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

// Damaged copies of one model that uses every part of the reader. Each must be answered with a document or a
// refusal, which the address and undefined behaviour job checks for what a plain run cannot see.
namespace {

using namespace khaoz::test::gltf;

constexpr std::uint32_t seed = 20261227;
constexpr std::size_t least_cases = 20'000;

template <class Value> void append(std::vector<std::byte>& bytes, std::initializer_list<Value> values) {
    for (const Value value : values) {
        const std::size_t at = bytes.size();
        bytes.resize(at + sizeof(Value));
        std::memcpy(bytes.data() + at, &value, sizeof(Value));
    }
    bytes.resize((bytes.size() + 3) / 4 * 4);
}

std::vector<std::byte> rich_binary() {
    std::vector<std::byte> bytes;
    append<float>(bytes, {0, 0, 0, 1, 0, 0, 0, 1, 0});                        // 0: positions
    append<float>(bytes, {0, 0, 1, 7, 0, 0, 1, 7, 0, 0, 1, 7});               // 36: strided normals
    append<std::uint16_t>(bytes, {0, 1, 2});                                  // 84: indices
    append<std::uint8_t>(bytes, {0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0});        // 92: joints
    append<float>(bytes, {0.5F, 0.5F, 0, 0, 1, 0, 0, 0, 0.25F, 0.75F, 0, 0}); // 104: weights
    for (int matrix = 0; matrix < 2; ++matrix)                                // 152: bind matrices
        append<float>(bytes, {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1});
    append<float>(bytes, {0, 1});                                      // 280: times
    append<float>(bytes, {0, 0, 0, 1, 1, 1});                          // 288: moves
    append<std::uint16_t>(bytes, {1, 0});                              // 312: sparse keys, out of order
    append<float>(bytes, {0, 1, 0, 0, 0, 1});                          // 316: sparse values
    append<std::uint8_t>(bytes, {0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4}); // 340: png
    return bytes;
}

const std::string& rich_json() {
    static const std::string text = R"json({
"asset":{"version":"2.0","extras":{"note":"x","list":[1,2,{"a":null}]}},
"extensionsUsed":["KHR_materials_emissive_strength","KHR_texture_basisu"],
"scene":0,"scenes":[{"nodes":[0]}],
"nodes":[{"children":[1,2],"matrix":[1,0,0,0,0,1,0,0,0,0,1,0,1,2,3,1]},{"mesh":0,"skin":0},
{"children":[3],"translation":[1,2,3],"rotation":[0,0,0,1],"scale":[1,1,1]},{}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0,"NORMAL":1,"JOINTS_0":3,"WEIGHTS_0":4},
"indices":2,"material":0,"mode":4,"targets":[{"POSITION":0}]}],"weights":[0.5]}],
"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0},"baseColorFactor":[1,1,1,1]},
"normalTexture":{"index":0,"scale":1.5},"alphaMode":"BLEND",
"extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":2}}}],
"textures":[{"source":0,"sampler":0,"extensions":{"KHR_texture_basisu":{"source":1}}}],
"samplers":[{"magFilter":9729,"wrapT":33648}],
"images":[{"bufferView":10,"mimeType":"image/png"},{"uri":"a/../b%20c.png"},{"uri":"data:image/jpeg;base64,/9j/"}],
"skins":[{"joints":[2,3],"inverseBindMatrices":5,"skeleton":2}],
"animations":[{"samplers":[{"input":6,"output":7,"interpolation":"STEP"}],
"channels":[{"sampler":0,"target":{"node":3,"path":"translation"}}]}],
"buffers":[{"byteLength":348}],
"bufferViews":[{"buffer":0,"byteLength":36,"target":34962},
{"buffer":0,"byteOffset":36,"byteLength":48,"byteStride":16,"target":34962},
{"buffer":0,"byteOffset":84,"byteLength":6,"target":34963},{"buffer":0,"byteOffset":92,"byteLength":12},
{"buffer":0,"byteOffset":104,"byteLength":48},{"buffer":0,"byteOffset":152,"byteLength":128},
{"buffer":0,"byteOffset":280,"byteLength":8},{"buffer":0,"byteOffset":288,"byteLength":24},
{"buffer":0,"byteOffset":312,"byteLength":4},{"buffer":0,"byteOffset":316,"byteLength":24},
{"buffer":0,"byteOffset":340,"byteLength":8}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
{"bufferView":1,"byteOffset":0,"componentType":5126,"count":3,"type":"VEC3"},
{"bufferView":2,"componentType":5123,"count":3,"type":"SCALAR"},
{"bufferView":3,"componentType":5121,"count":3,"type":"VEC4"},
{"bufferView":4,"componentType":5126,"count":3,"type":"VEC4"},
{"bufferView":5,"componentType":5126,"count":2,"type":"MAT4"},
{"bufferView":6,"componentType":5126,"count":2,"type":"SCALAR"},
{"componentType":5126,"count":2,"type":"VEC3","sparse":{"count":2,
"indices":{"bufferView":8,"componentType":5123},"values":{"bufferView":9}}}]
})json";
    return text;
}

struct tally {
    std::size_t cases = 0;
    std::size_t refused = 0;
};

// A document or a refusal. Anything else that is thrown fails the test case.
void answer(const std::vector<std::byte>& file, tally& counts) {
    static const std::array<std::byte, 4> png{std::byte{0x89}, std::byte{0x50}, std::byte{0x4E}, std::byte{0x47}};
    ++counts.cases;
    try {
        work_count work;
        opened_document opened = open_document(file, file_access::files, work);
        const std::vector<std::span<const std::byte>> files(opened.requests.size(), png);
        static_cast<void>(load_document(std::move(opened), files, work));
    } catch (const refused&) {
        ++counts.refused;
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

void damage_the_numbers(const std::vector<std::byte>& binary, tally& counts) {
    for (const span_of_text& number : numbers_of(rich_json())) {
        const std::string original = rich_json().substr(number.begin, number.length);
        for (const std::string_view value :
             {"-1", "0", "1", "2147483648", "4294967295", "4294967296", "1e400", "1.5", "null", "\"1\"", "[]", "{}"})
            answer(model_file(exchanged(rich_json(), number, value), binary), counts);
        // Offsets, counts and strides near the end of what they point into.
        if (original.find_first_of(".eE-") == std::string::npos && original.size() < 7) {
            const long whole = std::stol(original);
            for (const long step : {-4L, -2L, -1L, 1L, 2L, 4L, 8L, 12L, 16L, 252L, 348L})
                answer(model_file(exchanged(rich_json(), number, std::to_string(whole + step)), binary), counts);
        }
    }
}

void swap_the_types(const std::vector<std::byte>& binary, tally& counts) {
    constexpr std::array<std::string_view, 7> components{"5120", "5121", "5122", "5123", "5124", "5125", "5126"};
    constexpr std::array<std::string_view, 8> elements{"SCALAR", "VEC2", "VEC3", "VEC4",
                                                       "MAT2",   "MAT3", "MAT4", "VEC9"};
    const std::string_view key = "\"componentType\":";
    for (std::size_t at = rich_json().find(key); at != std::string::npos; at = rich_json().find(key, at + 1)) {
        for (const std::string_view component : components) {
            const span_of_text part{at + key.size(), 4};
            answer(model_file(exchanged(rich_json(), part, component), binary), counts);
            // Normalised as well, which only the integer types allow.
            answer(model_file(exchanged(rich_json(), part, std::string{component} + ",\"normalized\":true"), binary),
                   counts);
        }
    }
    const std::string_view type = "\"type\":\"";
    for (std::size_t at = rich_json().find(type); at != std::string::npos; at = rich_json().find(type, at + 1)) {
        const std::size_t begin = at + type.size();
        const std::size_t length = rich_json().find('"', begin) - begin;
        for (const std::string_view element : elements)
            answer(model_file(exchanged(rich_json(), {begin, length}, element), binary), counts);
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
void damage_at_random(const std::vector<std::byte>& binary, tally& counts) {
    // NOLINTNEXTLINE(bugprone-random-generator-seed): a constant seed makes every run damage the same copies.
    std::mt19937 random{seed};
    const auto below = [&](std::size_t limit) { return static_cast<std::size_t>(random()) % limit; };
    const std::vector<std::byte> file = model_file(rich_json(), binary);
    constexpr std::string_view alphabet = "0123456789-.e\"{}[],:/ abcxyz\\";
    while (counts.cases < least_cases + 4000) {
        std::vector<std::byte> copy = file;
        for (std::size_t edit = 0, edits = 1 + below(4); edit < edits; ++edit)
            copy[below(copy.size())] ^= static_cast<std::byte>(1U << below(8));
        answer(copy, counts);

        std::vector<std::byte> bytes = binary;
        for (std::size_t edit = 0, edits = 1 + below(8); edit < edits; ++edit)
            bytes[below(bytes.size())] = static_cast<std::byte>(random());
        answer(model_file(rich_json(), bytes), counts);

        std::string text = rich_json();
        for (std::size_t edit = 0, edits = 1 + below(3); edit < edits; ++edit)
            text[below(text.size())] = alphabet[below(alphabet.size())];
        answer(model_file(text, binary), counts);

        const std::vector<span_of_text> numbers = numbers_of(rich_json());
        const span_of_text number = numbers[below(numbers.size())];
        answer(model_file(exchanged(rich_json(), number, std::to_string(below(400))), binary), counts);
    }
}

} // namespace

TEST_SUITE("RenderGltfDamage") {
    TEST_CASE("EveryDamagedCopyIsAnsweredWithADocumentOrARefusal") {
        const std::vector<std::byte> binary = rich_binary();
        REQUIRE(binary.size() == 348);
        const std::vector<std::byte> file = model_file(rich_json(), binary);
        REQUIRE_FALSE(refusal_of_model(file));
        tally counts;
        damage_the_container(file, counts);
        damage_the_numbers(binary, counts);
        swap_the_types(binary, counts);
        damage_the_graph(binary, counts);
        damage_at_random(binary, counts);
        MESSAGE("damaged cases " << counts.cases << ", refused " << counts.refused);
        CHECK(counts.cases >= least_cases);
        // The damage reaches both answers, so the run is not stopped by one early check.
        CHECK(counts.refused > counts.cases / 4);
        CHECK(counts.cases - counts.refused > counts.cases / 50);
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
        // One pass over the positions and one over the pair, not one for each of the users.
        CHECK(work.elements() == 2 * std::uint64_t{elements});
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
              refusal{refusal_reason::json_duplicate_member, gltf_table::json, 0, 0, 0});
    }
}
