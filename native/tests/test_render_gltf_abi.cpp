#include "gltf_test_models.hpp"
#include "khaoz/khaoz_native.h"
#include "render/gltf/limits.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::test::gltf;

khaoz_gltf_file borrow(std::span<const std::byte> bytes) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Unsigned characters can inspect byte storage.
    return {reinterpret_cast<const uint8_t*>(bytes.data()), bytes.size()};
}

struct document {
    khaoz_gltf_token token = 0;
    khaoz_gltf_refusal refusal{};

    document() = default;
    document(const document&) = delete;
    document& operator=(const document&) = delete;
    ~document() {
        if (token != 0)
            static_cast<void>(khaoz_gltf_release(token, nullptr));
    }

    khaoz_status open(std::span<const std::byte> file, uint32_t flags = KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL) {
        const khaoz_gltf_open_desc desc{sizeof(desc), KHAOZ_GLTF_DESCRIPTOR_VERSION, borrow(file), flags, 0};
        return khaoz_gltf_open(&desc, &token, &refusal);
    }

    khaoz_status build(uint32_t kinds, khaoz_gltf_counts& counts) {
        const khaoz_gltf_build_desc desc{sizeof(desc), KHAOZ_GLTF_DESCRIPTOR_VERSION, kinds, 1, 0, 0, nullptr};
        return khaoz_gltf_build(token, &desc, &counts, &refusal);
    }
};

std::vector<std::byte> corner_budget_model(uint32_t zero_indices = 3'000'000) {
    const auto text = with(R"({
"asset":{"version":"2.0"},
"buffers":[{"byteLength":44}],"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"},
{"componentType":5123,"count":3000000,"type":"SCALAR"}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1},{"attributes":{"POSITION":0},"indices":2}]}]})",
                           "3000000", std::to_string(zero_indices));
    return model_file(text, triangle_bytes());
}

const char* utf8(const uint8_t* bytes) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Character views can alias byte storage.
    return reinterpret_cast<const char*>(bytes);
}

std::string_view text_at(const uint8_t* text, khaoz_gltf_range range) {
    return {utf8(text + range.first), range.count};
}

template <class T> std::vector<T> bind_output(T*& pointer, uint32_t count) {
    std::vector<T> values(count);
    pointer = values.data();
    return values;
}

} // namespace

TEST_SUITE("RenderGltfAbi") {
    TEST_CASE("ADocumentTokenChecksCallOrderAndExpiresAtRelease") {
        const auto file = model_file(R"({"asset":{"version":"2.0"}})");
        document model;
        REQUIRE(model.open(file, 0) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        CHECK(model.build(KHAOZ_GLTF_NAMED_NODES, counts) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_NOT_LOADED);
        REQUIRE(khaoz_gltf_load(model.token, nullptr, 0, &model.refusal) == KHAOZ_OK);
        CHECK(khaoz_gltf_load(model.token, nullptr, 0, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_ALREADY_LOADED);
        khaoz_gltf_buffers buffers{};
        buffers.size = sizeof(buffers);
        buffers.version = KHAOZ_GLTF_DESCRIPTOR_VERSION;
        CHECK(khaoz_gltf_read(model.token, &buffers, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_NOT_BUILT);
        const auto released = model.token;
        REQUIRE(khaoz_gltf_release(released, nullptr) == KHAOZ_OK);
        model.token = 0;
        REQUIRE(model.open(file) == KHAOZ_OK);
        CHECK(khaoz_gltf_release(released, &model.refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_STALE_TOKEN);
        CHECK(model.build(KHAOZ_GLTF_NAMED_NODES, counts) == KHAOZ_OK);
        CHECK(khaoz_gltf_load(model.token, nullptr, 0, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_ALREADY_LOADED);
    }

    TEST_CASE("DescriptorsAndArrayRangesAreCheckedBeforeTheFileIsRead") {
        const std::array<uint8_t, 1> storage{};
        khaoz_gltf_open_desc desc{sizeof(desc), KHAOZ_GLTF_DESCRIPTOR_VERSION, {nullptr, 1}, 0, 0};
        khaoz_gltf_token token = 99;
        khaoz_gltf_refusal refusal{};
        CHECK(khaoz_gltf_open(&desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GLTF_REASON_ARGUMENT);
        CHECK(token == 0);
        desc.file = {storage.data(), std::numeric_limits<uint64_t>::max()};
        CHECK(khaoz_gltf_open(&desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GLTF_REASON_ARGUMENT);
        desc.size = 8;
        CHECK(khaoz_gltf_open(&desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GLTF_REASON_DESCRIPTOR_SIZE);
        desc.size = sizeof(desc);
        desc.version = KHAOZ_GLTF_DESCRIPTOR_VERSION + 1;
        CHECK(khaoz_gltf_open(&desc, &token, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_GLTF_REASON_DESCRIPTOR_VERSION);
    }

    TEST_CASE("RequestsKeepTheFirstReferenceInBufferThenImageOrder") {
        const auto file = model_file(R"({"asset":{"version":"2.0"},
"images":[{"uri":"z.png"},{"uri":"../b%20c.png"},{"uri":"a.png"}],
"buffers":[{"byteLength":4,"uri":"z.bin"},{"byteLength":4,"uri":"../a/../b%20c.png"}]})");
        const std::array<uint8_t, 12> png{0x89, 0x50, 0x4E, 0x47};
        const khaoz_gltf_file external{png.data(), png.size()};
        std::array files{external, external, external, external};
        document model;
        REQUIRE(model.open(file, uint32_t{KHAOZ_GLTF_OPEN_FILES} | KHAOZ_GLTF_OPEN_LOAD_IF_LOCAL) == KHAOZ_OK);
        khaoz_gltf_request_counts counts{};
        std::array<khaoz_gltf_request, 4> rows{};
        rows.front().index = KHAOZ_GLTF_NONE;
        CHECK(khaoz_gltf_requests(model.token, rows.data(), count_of(rows), nullptr, 0, &counts, &model.refusal) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(rows.front().index == KHAOZ_GLTF_NONE);
        REQUIRE(counts.requests == rows.size());
        std::vector<uint8_t> text(counts.text_bytes);
        REQUIRE(khaoz_gltf_requests(model.token, rows.data(), count_of(rows), text.data(), counts.text_bytes, &counts,
                                    &model.refusal) == KHAOZ_OK);
        const std::array<std::string_view, 4> paths{"z.bin", "../b c.png", "z.png", "a.png"};
        const std::array<std::string_view, 4> uris{"z.bin", "../a/../b%20c.png", "z.png", "a.png"};
        const std::array<uint32_t, 4> tables{KHAOZ_GLTF_TABLE_BUFFERS, KHAOZ_GLTF_TABLE_BUFFERS,
                                             KHAOZ_GLTF_TABLE_IMAGES, KHAOZ_GLTF_TABLE_IMAGES};
        const std::array<uint32_t, 4> indices{0, 1, 0, 2};
        const std::array<uint32_t, 4> levels{0, 1, 0, 0};
        for (std::size_t i = 0; i < rows.size(); ++i) {
            CAPTURE(i);
            CHECK(text_at(text.data(), rows[i].path) == paths[i]);
            CHECK(text_at(text.data(), rows[i].uri) == uris[i]);
            CHECK(rows[i].table == tables[i]);
            CHECK(rows[i].index == indices[i]);
            CHECK(rows[i].levels_up == levels[i]);
        }
        files.front() = {nullptr, 1};
        CHECK(khaoz_gltf_load(model.token, files.data(), count_of(files), &model.refusal) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_ARGUMENT);
        CHECK(khaoz_gltf_load(model.token, nullptr, 0, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        files.front() = external;
        REQUIRE(khaoz_gltf_load(model.token, files.data(), count_of(files), &model.refusal) == KHAOZ_OK);
    }

    TEST_CASE("ARefusedLoadKeepsTheRequestsAndCanBeRetried") {
        const auto file = model_file(R"({"asset":{"version":"2.0"},
"buffers":[{"byteLength":4,"uri":"buffer.bin"}]})");
        const std::array<uint8_t, 4> bytes{};
        document model;
        REQUIRE(model.open(file, KHAOZ_GLTF_OPEN_FILES) == KHAOZ_OK);
        const khaoz_gltf_file short_file{bytes.data(), 2};
        CHECK(khaoz_gltf_load(model.token, &short_file, 1, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_BUFFER_TOO_SHORT);
        CHECK(model.refusal.table == KHAOZ_GLTF_TABLE_BUFFERS);
        CHECK(model.refusal.found == 2);
        CHECK(model.refusal.bound == 4);

        khaoz_gltf_request row{};
        khaoz_gltf_request_counts counts{};
        std::array<uint8_t, 24> text{};
        REQUIRE(khaoz_gltf_requests(model.token, &row, 1, text.data(), count_of(text), &counts, nullptr) == KHAOZ_OK);
        CHECK(counts.requests == 1);
        CHECK(row.table == KHAOZ_GLTF_TABLE_BUFFERS);
        CHECK(text_at(text.data(), row.path) == "buffer.bin");

        const khaoz_gltf_file correct{bytes.data(), bytes.size()};
        CHECK(khaoz_gltf_load(model.token, &correct, 1, &model.refusal) == KHAOZ_OK);
    }

    TEST_CASE("TextGlTfLoadsExternalFilesAndDataUrisWithFileAccess") {
        const auto json = with(
            with(
                rich_json(), R"("buffers":[{"byteLength":348}])",
                R"("buffers":[{"byteLength":348,"uri":"mesh.bin"},{"byteLength":4,"uri":"data:application/octet-stream;base64,iVBORw=="}])"),
            R"({"buffer":0,"byteOffset":340,"byteLength":8}])", R"({"buffer":1,"byteLength":4}])");
        const auto file = std::as_bytes(std::span{json});
        const auto binary = rich_binary();
        const std::array<uint8_t, 4> png{0x89, 0x50, 0x4E, 0x47};
        const std::array files{borrow(binary), khaoz_gltf_file{png.data(), png.size()}};

        document model;
        CHECK(model.open(file, 0) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_GLB_BAD_MAGIC);
        REQUIRE(model.open(file, KHAOZ_GLTF_OPEN_FILES) == KHAOZ_OK);
        REQUIRE(khaoz_gltf_load(model.token, files.data(), count_of(files), &model.refusal) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        REQUIRE(model.build(KHAOZ_GLTF_RIGID_PARTS, counts) == KHAOZ_OK);
        CHECK(counts.indices == 3);

        khaoz_gltf_surface_counts surfaces{};
        std::array<khaoz_gltf_image, 3> images{};
        khaoz_gltf_material material{};
        REQUIRE(khaoz_gltf_surfaces(model.token, images.data(), count_of(images), &material, 1, &surfaces, nullptr) ==
                KHAOZ_OK);
        CHECK(images[0].origin == KHAOZ_GLTF_IMAGE_ORIGIN_VIEW);
        CHECK(images[0].source == KHAOZ_GLTF_IMAGE_SOURCE_OWNED);
        REQUIRE(images[0].length == png.size());
        REQUIRE(images[0].owned != nullptr);
        CHECK(std::ranges::equal(std::span{images[0].owned, png.size()}, png));
        CHECK(images[1].source == KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL);
        CHECK(images[1].file == 1);
        CHECK(images[2].origin == KHAOZ_GLTF_IMAGE_ORIGIN_DATA_URI);
        CHECK(images[2].source == KHAOZ_GLTF_IMAGE_SOURCE_OWNED);
    }

    TEST_CASE("TextGlTfUsesJsonRefusalsForInvalidAndShortFiles") {
        struct sample {
            std::string_view file;
            uint32_t reason;
        };
        constexpr std::array cases{
            sample{"\xEF\xBB\xBF"
                   R"({"asset":{"version":"2.0"}})",
                   KHAOZ_GLTF_REASON_JSON_INVALID},
            sample{R"({"asset":{"version":"2.0"})", KHAOZ_GLTF_REASON_JSON_INVALID},
            sample{"{}", KHAOZ_GLTF_REASON_JSON_WRONG_TYPE},
            sample{"", KHAOZ_GLTF_REASON_JSON_INVALID},
        };
        for (const auto& [file, reason] : cases) {
            CAPTURE(file.size());
            CAPTURE(reason);
            document model;
            CHECK(model.open(std::as_bytes(std::span{file}), KHAOZ_GLTF_OPEN_FILES) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(model.refusal.reason == reason);
            CHECK(model.refusal.table == KHAOZ_GLTF_TABLE_JSON);
        }
    }

    TEST_CASE("TextGlTfCountsTheEntireFileAgainstTheJsonLimit") {
        std::string json = R"({"asset":{"version":"2.0"}})";
        json.resize(limits::json_bytes.most + 1, ' ');
        document model;
        CHECK(model.open(std::as_bytes(std::span{json}), KHAOZ_GLTF_OPEN_FILES) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_JSON_TOO_LARGE);
        CHECK(model.refusal.table == KHAOZ_GLTF_TABLE_JSON);
        CHECK(model.refusal.found == json.size());
        CHECK(model.refusal.bound == limits::json_bytes.most);
    }

    TEST_CASE("TextGlTfDoesNotSupplyAnImplicitBuffer") {
        constexpr std::string_view json = R"({"asset":{"version":"2.0"},"buffers":[{"byteLength":4}]})";
        document model;
        CHECK(model.open(std::as_bytes(std::span{json}), KHAOZ_GLTF_OPEN_FILES) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_BUFFER_WITHOUT_DATA);
        CHECK(model.refusal.table == KHAOZ_GLTF_TABLE_BUFFERS);
        CHECK(model.refusal.index == 0);
    }

    TEST_CASE("SurfacesLocateModelExternalAndOwnedImageBytes") {
        const auto file = model_file(rich_json(), rich_binary());
        const std::array<uint8_t, 12> png{0x89, 0x50, 0x4E, 0x47};
        const khaoz_gltf_file external{png.data(), png.size()};
        document model;
        REQUIRE(model.open(file, KHAOZ_GLTF_OPEN_FILES) == KHAOZ_OK);
        REQUIRE(khaoz_gltf_load(model.token, &external, 1, nullptr) == KHAOZ_OK);
        khaoz_gltf_surface_counts counts{};
        std::array<khaoz_gltf_image, 3> images{};
        khaoz_gltf_material material{};
        material.base_color = KHAOZ_GLTF_NONE;
        CHECK(khaoz_gltf_surfaces(model.token, images.data(), 2, &material, 1, &counts, nullptr) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(images[0].source == KHAOZ_GLTF_IMAGE_SOURCE_NONE);
        CHECK(material.base_color == KHAOZ_GLTF_NONE);
        REQUIRE(khaoz_gltf_surfaces(model.token, images.data(), 3, &material, 1, &counts, nullptr) == KHAOZ_OK);
        CHECK(counts.single_material == 0);
        CHECK(images[0].source == KHAOZ_GLTF_IMAGE_SOURCE_MODEL);
        CHECK(images[0].length == 8);
        REQUIRE(images[0].offset < file.size());
        CHECK(file[images[0].offset] == std::byte{0x89});
        CHECK(images[1].source == KHAOZ_GLTF_IMAGE_SOURCE_EXTERNAL);
        CHECK(images[1].file == 0);
        CHECK(std::string_view(utf8(images[1].uri), images[1].uri_length) == "a/../b%20c.png");
        CHECK(images[2].source == KHAOZ_GLTF_IMAGE_SOURCE_OWNED);
        REQUIRE(images[2].owned != nullptr);
        CHECK(images[2].owned[images[2].offset] == 0xFF);
        CHECK(material.base_color == 1);
        CHECK(material.normal == 1);
        CHECK(material.has_pbr == 1);
    }

    TEST_CASE("OnlyAnOptionalUndecodableOverrideYieldsToAUsableCoreImage" *
              doctest::description("https://github.com/APKiwiOrg/KhaozEngine/issues/1993")) {
        constexpr std::array extensions{"EXT_texture_webp", "KHR_texture_basisu", "MSFT_texture_dds"};
        const std::array<uint8_t, 12> png{0x89, 0x50, 0x4E, 0x47};
        const std::array<uint8_t, 12> dds{'D', 'D', 'S', ' '};
        const std::array<uint8_t, 12> bad{};
        struct scenario {
            bool required;
            bool core_available;
            bool override_decodes;
            uint32_t expected;
        };
        constexpr std::array scenarios{scenario{false, true, false, 0}, scenario{true, true, false, 1},
                                       scenario{false, false, false, 1}, scenario{false, true, true, 1}};
        for (const std::string_view extension : extensions) {
            CAPTURE(extension);
            for (const auto& scenario : scenarios) {
                CAPTURE(scenario.required);
                CAPTURE(scenario.core_available);
                CAPTURE(scenario.override_decodes);
                const std::string name = '"' + std::string(extension) + '"';
                auto json = with(R"({"asset":{"version":"2.0"},"extensionsUsed":[NAME],
"images":[{"uri":"core.png"},{"uri":"extension.bin"}],
"textures":[{"source":0,"extensions":{"OVERRIDE":{"source":1}}}],
"materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}},"normalTexture":{"index":0}}]})",
                                 "NAME", name);
                json = with(json, "\"OVERRIDE\"", name);
                if (scenario.required) {
                    std::string required = "\"extensionsRequired\":[";
                    required += name;
                    required += "],\"images\":";
                    json = with(std::move(json), "\"images\":", required);
                }
                const auto file = model_file(std::move(json));
                const std::array external{
                    khaoz_gltf_file{scenario.core_available ? png.data() : bad.data(), png.size()},
                    khaoz_gltf_file{scenario.override_decodes ? png.data() : dds.data(), dds.size()}};
                document model;
                REQUIRE(model.open(file, KHAOZ_GLTF_OPEN_FILES) == KHAOZ_OK);
                REQUIRE(khaoz_gltf_load(model.token, external.data(), count_of(external), nullptr) == KHAOZ_OK);
                std::array<khaoz_gltf_image, 2> images{};
                khaoz_gltf_material material{};
                khaoz_gltf_surface_counts counts{};
                REQUIRE(khaoz_gltf_surfaces(model.token, images.data(), count_of(images), &material, 1, &counts,
                                            nullptr) == KHAOZ_OK);
                CHECK(material.base_color == scenario.expected);
                CHECK(material.normal == scenario.expected);
                CHECK(material.textured == (uint32_t{KHAOZ_GLTF_MATERIAL_BASE_COLOR} | KHAOZ_GLTF_MATERIAL_NORMAL));
            }
        }
    }

    TEST_CASE("ReadPreflightsEveryBufferBeforeCopyingAnyPartOfTheBuild") {
        std::vector<std::byte> binary;
        append<float>(binary, {0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 0});
        append<uint16_t>(binary, {0, 1, 2, 1, 3, 2});
        const auto file = model_file(R"({"asset":{"version":"2.0"},
"buffers":[{"byteLength":60}],"bufferViews":[{"buffer":0,"byteLength":48},{"buffer":0,"byteOffset":48,"byteLength":12}],
"accessors":[{"bufferView":0,"componentType":5126,"count":4,"type":"VEC3"},
{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"},
{"bufferView":1,"byteOffset":6,"componentType":5123,"count":3,"type":"SCALAR"}],
"materials":[{},{}],"meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0},
{"attributes":{"POSITION":0},"indices":2,"material":1}]}]})",
                                     binary);
        document model;
        REQUIRE(model.open(file) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        constexpr uint32_t kinds = uint32_t{KHAOZ_GLTF_SCENE} | KHAOZ_GLTF_RIGID_PARTS | KHAOZ_GLTF_COVERAGE;
        REQUIRE(model.build(kinds, counts) == KHAOZ_OK);
        REQUIRE(counts.parts == 3);
        std::vector<khaoz_gltf_vertex> vertices(counts.vertices);
        std::vector<uint32_t> indices(counts.indices, KHAOZ_GLTF_NONE);
        std::vector<khaoz_gltf_part> parts(counts.parts);
        khaoz_gltf_buffers buffers{};
        buffers.size = sizeof(buffers);
        buffers.version = KHAOZ_GLTF_DESCRIPTOR_VERSION;
        buffers.capacity = counts;
        buffers.vertices = vertices.data();
        buffers.indices = indices.data();
        buffers.parts = parts.data();
        const auto coverage = bind_output(buffers.coverage, counts.coverage);
        const auto uses = bind_output(buffers.coverage_uses, counts.coverage_uses);
        const auto corners = bind_output(buffers.rigid_corner_indices, counts.rigid_corner_indices);
        const auto occurrences = bind_output(buffers.coverage_occurrences, counts.coverage_occurrences);
        const auto materials = bind_output(buffers.coverage_materials, counts.coverage_materials);
        --buffers.capacity.parts;
        CHECK(khaoz_gltf_read(model.token, &buffers, &model.refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(indices.front() == KHAOZ_GLTF_NONE);
        CHECK(parts.front().kind == 0);
        buffers.capacity = counts;
        buffers.parts = nullptr;
        CHECK(khaoz_gltf_read(model.token, &buffers, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(indices.front() == KHAOZ_GLTF_NONE);
        buffers.parts = parts.data();
        REQUIRE(khaoz_gltf_read(model.token, &buffers, nullptr) == KHAOZ_OK);
        CHECK(parts[0].kind == KHAOZ_GLTF_SCENE);
        CHECK(parts[1].kind == KHAOZ_GLTF_RIGID_PARTS);
        CHECK(parts[1].vertices.first == parts[0].vertices.count);
        CHECK(parts[1].indices.first == parts[0].indices.count);
        CHECK(indices == std::vector<uint32_t>{0, 1, 2, 1, 3, 2, 0, 1, 2, 0, 1, 2});
        REQUIRE(coverage.size() == 1);
        const auto& source = coverage.front();
        CHECK(source.kind == KHAOZ_GLTF_RIGID_PARTS);
        REQUIRE(source.uses.count == 2);
        REQUIRE(source.uses.first <= uses.size());
        REQUIRE(source.uses.count <= uses.size() - source.uses.first);
        REQUIRE(source.rigid_corner_indices.first <= corners.size());
        REQUIRE(source.rigid_corner_indices.count <= corners.size() - source.rigid_corner_indices.first);
        const auto source_uses = std::span{uses}.subspan(source.uses.first, source.uses.count);
        const auto source_corners =
            std::span{corners}.subspan(source.rigid_corner_indices.first, source.rigid_corner_indices.count);
        const std::array<std::array<uint32_t, 3>, 2> expected_corners{{{0, 1, 2}, {1, 3, 2}}};
        std::size_t corner = 0;
        for (std::size_t i = 0; i < source_uses.size(); ++i) {
            CAPTURE(i);
            const auto& use = source_uses[i];
            REQUIRE(use.part == i);
            const auto& part = parts[1 + use.part];
            CHECK(part.kind == source.kind);
            CHECK(part.material == i);
            CHECK(use.first_element == 0);
            CHECK(use.first_triangle == 0);
            CHECK(use.triangle_count == 1);
            REQUIRE(use.element_count == part.indices.count);
            REQUIRE(corner + use.element_count <= source_corners.size());
            CHECK(std::ranges::equal(source_corners.subspan(corner, use.element_count), expected_corners[i]));
            corner += use.element_count;
        }
        CHECK(corner == source_corners.size());
    }

    TEST_CASE("ARigAndClipShareOneReadWithoutChangingTheirLocalRanges") {
        const auto file =
            model_file(with(rich_json(), R"("children":[1,2])", R"("name":"root","children":[1,2])"), rich_binary());
        const std::array<uint8_t, 12> png{0x89, 0x50, 0x4E, 0x47};
        const khaoz_gltf_file external{png.data(), png.size()};
        document model;
        REQUIRE(model.open(file, KHAOZ_GLTF_OPEN_FILES) == KHAOZ_OK);
        REQUIRE(khaoz_gltf_load(model.token, &external, 1, nullptr) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        constexpr uint32_t kinds = uint32_t{KHAOZ_GLTF_SKINNED_PARTS} | KHAOZ_GLTF_CLIPS | KHAOZ_GLTF_COVERAGE |
                                   KHAOZ_GLTF_SKELETON | KHAOZ_GLTF_NAMED_NODES;
        REQUIRE(model.build(kinds, counts) == KHAOZ_OK);
        khaoz_gltf_buffers buffers{};
        buffers.size = sizeof(buffers);
        buffers.version = KHAOZ_GLTF_DESCRIPTOR_VERSION;
        buffers.capacity = counts;
        const auto vertices = bind_output(buffers.skinned_vertices, counts.skinned_vertices);
        const auto indices = bind_output(buffers.indices, counts.indices);
        const auto parts = bind_output(buffers.parts, counts.parts);
        const auto rigs = bind_output(buffers.rigs, counts.rigs);
        const auto parents = bind_output(buffers.parents, counts.parents);
        const auto rest = bind_output(buffers.rest_poses, counts.rest_poses);
        const auto logical_nodes = bind_output(buffers.logical_nodes, counts.logical_nodes);
        const auto joints = bind_output(buffers.joint_to_node, counts.joint_to_node);
        const auto node_names = bind_output(buffers.node_names, counts.node_names);
        const auto inverse_binds = bind_output(buffers.inverse_binds, counts.inverse_binds);
        const auto rest_worlds = bind_output(buffers.rest_worlds, counts.rest_worlds);
        const auto clips = bind_output(buffers.clips, counts.clips);
        const auto tracks = bind_output(buffers.tracks, counts.tracks);
        const auto times = bind_output(buffers.times, counts.times);
        const auto vectors = bind_output(buffers.vectors, counts.vectors);
        const auto rotations = bind_output(buffers.quaternions, counts.quaternions);
        const auto named = bind_output(buffers.named_nodes, counts.named_nodes);
        const auto coverage = bind_output(buffers.coverage, counts.coverage);
        const auto uses = bind_output(buffers.coverage_uses, counts.coverage_uses);
        const auto influences = bind_output(buffers.skin_influences, counts.skin_influences);
        const auto occurrences = bind_output(buffers.coverage_occurrences, counts.coverage_occurrences);
        const auto coverage_materials = bind_output(buffers.coverage_materials, counts.coverage_materials);
        const auto text = bind_output(buffers.text_bytes, counts.text_bytes);
        REQUIRE(khaoz_gltf_read(model.token, &buffers, &model.refusal) == KHAOZ_OK);
        REQUIRE(parts.size() == 1);
        CHECK(parts[0].material == 0);
        CHECK(vertices[parts[0].vertices.first].weights[0] == 0.5F);
        CHECK(indices[parts[0].indices.first] == 0);
        REQUIRE(rigs.size() == 2);
        const auto& rig = rigs[0];
        CHECK(parents[rig.nodes.first + 1] == 0);
        CHECK(logical_nodes[rig.nodes.first + 2] == 3);
        CHECK(joints[rig.joint_to_node.first + 1] == 2);
        CHECK(rest[rig.nodes.first].translation[0] == 1);
        CHECK(inverse_binds[rig.matrices.first].values[0] == 1);
        CHECK(rest_worlds[rig.matrices.first].values[12] == 2);
        CHECK(rigs[1].kind == KHAOZ_GLTF_SKELETON);
        CHECK(rigs[1].matrices.count == 0);
        CHECK(text_at(text.data(), node_names[rigs[1].nodes.first]) == "root");
        REQUIRE(named.size() == 1);
        CHECK(text_at(text.data(), named[0].name) == "root");
        CHECK(named[0].world.values[12] == 1);
        REQUIRE(clips.size() == 1);
        const auto& clip = clips[0];
        const auto& track = tracks[clip.tracks.first];
        CHECK(track.node == 3);
        CHECK(track.translation.step == 1);
        CHECK(times[clip.times.first + track.translation.first_time + 1] == 1);
        CHECK(vectors[clip.vectors.first + track.translation.first_value + 1].values[1] == 1);
        REQUIRE(coverage.size() == 1);
        const auto& source = coverage[0];
        CHECK(source.kind == KHAOZ_GLTF_SKINNED_PARTS);
        CHECK(uses[source.uses.first].element_count == 3);
        CHECK(influences[source.skin_influences.first].weights.values[0] == 0.5F);
        CHECK(occurrences[source.occurrences.first].node == -1);
        CHECK(coverage_materials[source.materials.first].opaque == 0);
    }

    TEST_CASE("FiniteBaseColorsCannotProduceAnInfiniteVertexColor") {
        auto binary = triangle_bytes();
        append<float>(binary, {2, 1, 1, 2, 1, 1, 2, 1, 1});
        const auto file = model_file(R"({
"asset":{"version":"2.0"},
"buffers":[{"byteLength":80}],
"bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6},
{"buffer":0,"byteOffset":44,"byteLength":36}],
"accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},
{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"},
{"bufferView":2,"componentType":5126,"count":3,"type":"VEC3"}],
"materials":[{}],
"meshes":[{"primitives":[{"attributes":{"POSITION":0,"COLOR_0":2},"indices":1,"material":0}]}]})",
                                     binary);
        document model;
        REQUIRE(model.open(file) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        const khaoz_gltf_vec4 color{{std::numeric_limits<float>::max(), 1, 1, 1}};
        const khaoz_gltf_build_desc desc{sizeof(desc), KHAOZ_GLTF_DESCRIPTOR_VERSION, KHAOZ_GLTF_SCENE, 0, 0, 1,
                                         &color};
        CHECK(khaoz_gltf_build(model.token, &desc, &counts, &model.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_ARITHMETIC_OVERFLOW);
        CHECK(model.refusal.table == KHAOZ_GLTF_TABLE_PRIMITIVES);
    }

    TEST_CASE("AllRequestedGeometryKindsUseOneCornerBudget") {
        const auto file = corner_budget_model();
        document model;
        REQUIRE(model.open(file) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        for (const auto kind : {KHAOZ_GLTF_SCENE, KHAOZ_GLTF_GROUPS, KHAOZ_GLTF_RIGID_PARTS})
            REQUIRE(model.build(kind, counts) == KHAOZ_OK);
        CHECK(model.build(uint32_t{KHAOZ_GLTF_SCENE} | KHAOZ_GLTF_GROUPS | KHAOZ_GLTF_RIGID_PARTS, counts) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(model.refusal.reason == KHAOZ_GLTF_REASON_CORNERS_OVER_BUDGET);
        CHECK(model.refusal.found > model.refusal.bound);
        CHECK(model.refusal.bound == limits::geometry_corners.most);
    }

    TEST_CASE("RepeatedBuildsDoNotAccumulateDocumentWork") {
        const auto file = corner_budget_model();
        document model;
        REQUIRE(model.open(file) == KHAOZ_OK);
        khaoz_gltf_counts counts{};
        constexpr auto builds = limits::visited_elements.most / 3'000'000 + 1;
        for (uint64_t i = 0; i < builds; ++i)
            REQUIRE(model.build(KHAOZ_GLTF_SCENE, counts) == KHAOZ_OK);
        CHECK(counts.indices == 3);
    }
}
