#include "gltf_test_support.hpp"
#include "render/gltf/byte_view.hpp"
#include "render/gltf/checked.hpp"
#include "render/gltf/glb.hpp"
#include "render/gltf/limits.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <memory>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::render::gltf;
using namespace khaoz::test::gltf;

std::string text_of(const byte_view& view) {
    std::string text;
    for (const std::byte value : view.bytes())
        text.push_back(static_cast<char>(value));
    return text;
}

std::optional<refusal> refusal_of_file(const std::vector<std::byte>& file) {
    return refusal_of([&] { static_cast<void>(read_glb(file)); });
}

std::vector<std::byte> with_word(std::vector<std::byte> file, std::size_t offset, std::uint32_t value) {
    set_u32(file, offset, value);
    return file;
}

} // namespace

TEST_SUITE("RenderGltfContainer") {
    TEST_CASE("TheJsonAndBinaryChunksAreFoundAndOtherChunksAreSkipped") {
        const auto file =
            glb_of({{json_type, "{}  "}, {binary_type, "abcdefgh"}, {other_type, "xxxx"}, {other_type, "yyyy"}});
        glb parts = read_glb(file);
        CHECK(text_of(parts.json) == "{}  ");
        REQUIRE(parts.binary);
        CHECK(text_of(present(parts.binary)) == "abcdefgh");

        const glb bare = read_glb(glb_of({{json_type, "{}  "}}));
        CHECK_FALSE(bare.binary);
        const glb other = read_glb(glb_of({{json_type, "{}  "}, {other_type, "xxxx"}}));
        CHECK_FALSE(other.binary);
    }

    TEST_CASE("EachContainerRuleRefusesWithItsOwnReason") {
        const auto good = glb_of({{json_type, "{}  "}, {binary_type, "abcd"}});
        const std::uint32_t size = static_cast<std::uint32_t>(good.size());
        constexpr auto file_table = gltf_table::file;

        CHECK(refusal_of_file({good.begin(), good.begin() + 11}) ==
              refusal{refusal_reason::glb_header_truncated, file_table, 0, 11, 12});
        CHECK(refusal_of_file(with_word(good, 0, 0x12345678)) ==
              refusal{refusal_reason::glb_bad_magic, file_table, 0, 0x12345678, 0x46546C67});
        CHECK(refusal_of_file(with_word(good, 4, 1)) == refusal{refusal_reason::glb_bad_version, file_table, 0, 1, 2});
        CHECK(refusal_of_file(with_word(good, 8, size + 4)) ==
              refusal{refusal_reason::glb_length_past_file, file_table, 0, size + 4, size});
        CHECK(refusal_of_file(with_word(good, 8, size - 4)) ==
              refusal{refusal_reason::glb_bytes_after_length, file_table, 0, size, size - 4});

        auto leftover = good;
        leftover.resize(leftover.size() + 4);
        set_u32(leftover, 8, size + 4);
        CHECK(refusal_of_file(leftover) == refusal{refusal_reason::glb_chunk_head_truncated, file_table, 2, 4, 8});

        CHECK(refusal_of_file(with_word(good, 12, 0)) == refusal{refusal_reason::glb_chunk_empty, file_table, 0, 0, 0});
        CHECK(refusal_of_file(with_word(good, 12, 3)) ==
              refusal{refusal_reason::glb_chunk_unpadded, file_table, 0, 3, 4});
        CHECK(refusal_of_file(with_word(good, 12, 0xFFFFFFFC)) ==
              refusal{refusal_reason::glb_chunk_past_length, file_table, 0, 0xFFFFFFFC, size - 20});
        CHECK(refusal_of_file(with_word(good, 24, 8)) ==
              refusal{refusal_reason::glb_chunk_past_length, file_table, 1, 8, 4});

        CHECK(refusal_of_file(glb_of({{binary_type, "abcd"}, {json_type, "{}  "}})) ==
              refusal{refusal_reason::glb_json_not_first, file_table, 0, binary_type, json_type});
        CHECK(refusal_of_file(glb_of({})) == refusal{refusal_reason::glb_json_not_first, file_table, 0, 0, json_type});
        CHECK(refusal_of_file(glb_of({{json_type, "{}  "}, {json_type, "{}  "}})) ==
              refusal{refusal_reason::glb_chunk_repeated, file_table, 1, json_type, 0});
        CHECK(refusal_of_file(glb_of({{json_type, "{}  "}, {binary_type, "abcd"}, {binary_type, "abcd"}})) ==
              refusal{refusal_reason::glb_chunk_repeated, file_table, 2, binary_type, 0});
        CHECK(refusal_of_file(glb_of({{json_type, "{}  "}, {other_type, "abcd"}, {binary_type, "abcd"}})) ==
              refusal{refusal_reason::glb_binary_not_second, file_table, 2, 2, 1});
    }

    TEST_CASE("AFileAndAJsonChunkPastTheirLimitsAreRefusedBeforeTheyAreRead") {
        // Neither buffer is filled past what the reader looks at, so no page of them is touched.
        const std::size_t too_long = limits::file_bytes.most + 1;
        const auto huge = std::make_unique_for_overwrite<std::byte[]>(too_long);
        CHECK(refusal_of([&] { static_cast<void>(read_glb({huge.get(), too_long})); }) ==
              refusal{refusal_reason::file_too_large, gltf_table::file, 0, too_long, limits::file_bytes.most});

        const std::uint32_t json_length = static_cast<std::uint32_t>(limits::json_bytes.most) + 4;
        const std::size_t total = 20 + json_length;
        const auto large = std::make_unique_for_overwrite<std::byte[]>(total);
        std::vector<std::byte> head = glb_of({{json_type, ""}});
        set_u32(head, 8, static_cast<std::uint32_t>(total));
        set_u32(head, 12, json_length);
        std::memcpy(large.get(), head.data(), head.size());
        CHECK(refusal_of([&] { static_cast<void>(read_glb({large.get(), total})); }) ==
              refusal{refusal_reason::json_too_large, gltf_table::json, 0, json_length, limits::json_bytes.most});
    }

    TEST_CASE("EveryLimitAllowsItsValueAndRefusesOneMoreWithItsOwnReason") {
        const std::array<std::pair<limit, refusal_reason>, 19> cases{{
            {limits::file_bytes, refusal_reason::file_too_large},
            {limits::json_bytes, refusal_reason::json_too_large},
            {limits::buffer_bytes, refusal_reason::buffers_too_large},
            {limits::external_bytes, refusal_reason::external_files_too_large},
            {limits::json_depth, refusal_reason::json_too_deep},
            {limits::table_entries, refusal_reason::table_too_long},
            {limits::primitives, refusal_reason::too_many_primitives},
            {limits::attributes, refusal_reason::too_many_attributes},
            {limits::node_depth, refusal_reason::node_too_deep},
            {limits::accessor_elements, refusal_reason::accessor_too_long},
            {limits::decoded_bytes, refusal_reason::decoded_bytes_over_budget},
            {limits::visited_elements, refusal_reason::visits_over_budget},
            {limits::skinned_vertices, refusal_reason::vertices_over_budget},
            {limits::welded_vertices, refusal_reason::vertices_over_budget},
            {limits::animation_keys, refusal_reason::keys_over_budget},
            {limits::geometry_corners, refusal_reason::corners_over_budget},
            {limits::weld_probes, refusal_reason::weld_probes_over_budget},
            {limits::string_bytes, refusal_reason::string_too_long},
            {limits::sparse_entries(7), refusal_reason::sparse_over_accessor},
        }};
        const subject at{gltf_table::accessors, 3};
        for (const auto& [allowed, reason] : cases) {
            CAPTURE(static_cast<int>(reason));
            CHECK_FALSE(refusal_of([&] { require_within(allowed, allowed.most, at); }));
            CHECK(refusal_of([&] { require_within(allowed, allowed.most + 1, at); }) ==
                  refusal{reason, gltf_table::accessors, 3, allowed.most + 1, allowed.most});
        }
        CHECK(limits::file_bytes.most == 256 * limits::mebibyte);
        CHECK(limits::json_bytes.most == 16 * limits::mebibyte);
        CHECK(limits::buffer_bytes.most == 512 * limits::mebibyte);
        CHECK(limits::external_bytes.most == 512 * limits::mebibyte);
        CHECK(limits::json_depth.most == 64);
        CHECK(limits::table_entries.most == 65536);
        CHECK(limits::primitives.most == 65536);
        CHECK(limits::attributes.most == 64);
        CHECK(limits::node_depth.most == 256);
        CHECK(limits::accessor_elements.most == 16'777'216);
        CHECK(limits::decoded_bytes.most == 1024 * limits::mebibyte);
        CHECK(limits::visited_elements.most == 268'435'456);
        CHECK(limits::string_bytes.most == 4096);
    }

    TEST_CASE("ArithmeticOnFileNumbersRefusesInsteadOfWrapping") {
        const subject at{gltf_table::buffer_views, 2};
        const refusal overflow{refusal_reason::arithmetic_overflow, gltf_table::buffer_views, 2, 0, 0};
        constexpr std::uint64_t most = UINT64_MAX;

        CHECK((checked{4} * 5 + 2).value(at) == 22);
        CHECK((checked{most - 1} + 1).value(at) == most);
        CHECK((checked{0} * most).value(at) == 0);
        CHECK(refusal_of([&] { static_cast<void>((checked{most} + 1).value(at)); }) == overflow);
        CHECK(refusal_of([&] { static_cast<void>((checked{1} + most).value(at)); }) == overflow);
        CHECK(refusal_of([&] {
                  static_cast<void>((checked{std::uint64_t{1} << 32U} * (std::uint64_t{1} << 32U)).value(at));
              }) == overflow);
        // A later term does not clear an earlier overflow.
        CHECK(refusal_of([&] { static_cast<void>(((checked{most} + 2) * 0 + 1).value(at)); }) == overflow);

        CHECK(narrow_u32(UINT32_MAX, at) == UINT32_MAX);
        CHECK(refusal_of([&] { static_cast<void>(narrow_u32(std::uint64_t{UINT32_MAX} + 1, at)); }) ==
              refusal{refusal_reason::number_over_32_bits, gltf_table::buffer_views, 2, std::uint64_t{UINT32_MAX} + 1,
                      UINT32_MAX});
    }

    TEST_CASE("ByteViewsLoadUnalignedLittleEndianAndRefuseEveryReadPastTheirEnd") {
        const std::array<std::byte, 7> raw{std::byte{0xAA}, std::byte{0x78}, std::byte{0x56}, std::byte{0x34},
                                           std::byte{0x12}, std::byte{0x80}, std::byte{0x3F}};
        const byte_view view{raw, {gltf_table::images, 1}};
        CHECK(view.u8(0) == 0xAA);
        CHECK(view.u16(1) == 0x5678);
        CHECK(view.u32(1) == 0x12345678);
        CHECK(view.slice(1, 4).u32(0) == 0x12345678);

        const auto outside = [](std::uint64_t offset, std::uint64_t size) {
            return refusal{refusal_reason::range_outside_bytes, gltf_table::images, 1, offset, size};
        };
        CHECK(refusal_of([&] { static_cast<void>(view.u8(7)); }) == outside(7, 7));
        CHECK(refusal_of([&] { static_cast<void>(view.u16(6)); }) == outside(6, 7));
        CHECK(refusal_of([&] { static_cast<void>(view.u32(4)); }) == outside(4, 7));
        CHECK(refusal_of([&] { static_cast<void>(view.f32(UINT64_MAX)); }) == outside(UINT64_MAX, 7));
        CHECK(refusal_of([&] { static_cast<void>(view.slice(2, 6)); }) == outside(2, 7));
        CHECK(refusal_of([&] { static_cast<void>(view.slice(1, UINT64_MAX)); }) == outside(1, 7));
        CHECK(view.slice(7, 0).size() == 0);
    }
}
