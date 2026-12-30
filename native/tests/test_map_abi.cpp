#include "khaoz/khaoz_map.h"
#include "map_open_folder.hpp"
#include "map_root_trace.hpp"
#include "worlddata/map/refusal_record.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <latch>
#include <limits>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <thread>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace map_trace;

template <typename T> std::uint8_t* byte_view(T& value) {
    void* bytes = std::as_writable_bytes(std::span<T, 1>(&value, 1)).data();
    return static_cast<std::uint8_t*>(bytes);
}

khaoz_map_text text_view(std::string_view text) {
    const void* bytes = text.data();
    return {static_cast<const std::uint8_t*>(bytes), text.size()};
}

khaoz_map_open_desc open_desc(khaoz_map_source source, std::string_view content) {
    return {sizeof(khaoz_map_open_desc), khaoz_native_abi_version(), text_view(content),
            static_cast<std::uint32_t>(source), 0};
}

khaoz_map_digest_desc digest_desc(khaoz_map_digest_kind kind) {
    khaoz_map_digest_desc desc{};
    desc.byte_size = sizeof desc;
    desc.abi_version = khaoz_native_abi_version();
    desc.kind = kind;
    desc.resolver_version = 2;
    return desc;
}

struct open_answer {
    khaoz_status status = KHAOZ_OK;
    khaoz_map_token document = 1;
    khaoz_map_refusal refusal{1, 1, 1, 1};
};

open_answer open(const khaoz_map_open_desc& desc) {
    open_answer answer;
    answer.status = khaoz_map_open(&desc, &answer.document, &answer.refusal);
    return answer;
}

khaoz_map_token opened_public(std::string_view map) {
    const auto answer = open(open_desc(KHAOZ_MAP_SOURCE_FOLDER, "fixtures/map/maps/" + std::string(map) + "/tiled"));
    REQUIRE(answer.status == KHAOZ_OK);
    REQUIRE(answer.refusal.present == 0);
    REQUIRE(answer.refusal.detail == 0);
    REQUIRE(answer.document != 0);
    return answer.document;
}

khaoz_map_token leased(khaoz_map_token document) {
    khaoz_map_lease_info info{};
    REQUIRE(khaoz_map_lease_current(document, &info) == KHAOZ_OK);
    REQUIRE(info.lease != 0);
    REQUIRE(info.generation != 0);
    return info.lease;
}

std::string record_of(const khaoz_map_refusal& refusal, std::uint64_t record) {
    std::uint32_t required = 0;
    REQUIRE(khaoz_map_read_refusal(refusal.detail, record, nullptr, 0, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<std::uint8_t> bytes(required);
    REQUIRE(khaoz_map_read_refusal(refusal.detail, record, bytes.data(), required, &required) == KHAOZ_OK);
    return {bytes.begin(), bytes.end()};
}

/// One value for every field a refusal can carry, each number different from its neighbours.
struct field_sample {
    std::string_view name;
    std::int32_t number;

    explicit operator refusal_text() const {
        if (name == "record_type")
            return "MapWallStrip";
        if (name == "expected_record_type")
            return "MapSpaceDoc";
        if (name == "enum_type")
            return "MapPrefabChildKind";
        if (name == "child_kind" || name == "child_key_kind")
            return "Surface";
        if (name == "expected_child_kind" || name == "expected_child_key_kind")
            return "Record";
        return name == "surface_id" ? refusal_text(std::string(200, 's')) : refusal_text(name);
    }
    explicit operator std::int64_t() const { return std::int64_t{-5'000'000'000} - number; }
    explicit operator std::int32_t() const { return name.ends_with("support_recipe") ? 1 : 100 + number; }
    explicit operator std::uint8_t() const { return name.starts_with("expected") ? 0 : 1; }
    explicit operator double() const {
        return name == "actual_number" ? std::numeric_limits<double>::infinity() : 0.1 * number;
    }
    explicit operator refusal_key() const {
        return patch_key_view{name, number, std::numeric_limits<std::int64_t>::min()};
    }
    explicit operator refusal_versions() const { return {7, 9}; }
    explicit operator lattice_address() const { return {-3, 1'099'511'627'776, 2}; }
    explicit operator refusal_pose() const { return {static_cast<double>(number), -0.0, 2.5, 0.25, 1.5}; }
    explicit operator refusal_names() const {
        return std::make_shared<const std::vector<std::string>>(
            std::vector<std::string>{std::string(name), "", std::string(300, 'n')});
    }
};

refusal full_refusal() {
    refusal error(refusal_reason::work_capacity_exceeded);
    std::int32_t number = 0;
#define KHAOZ_MAP_FIELD(type, name) error.name(field_sample{#name, ++number}.operator type());
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
    return error;
}

std::string hex(std::string_view bytes) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string text;
    for (const auto character : bytes) {
        const auto byte = static_cast<unsigned char>(character);
        text.append(1, digits[byte >> 4U]).append(1, digits[byte & 15U]);
    }
    return text;
}

} // namespace

TEST_SUITE_BEGIN("map_abi");

TEST_CASE("a lease outlives its document, and no token serves after its end, twice or for another kind") {
    const auto document = opened_public("shore");
    const auto lease = leased(document);
    CHECK(khaoz_map_release_lease(document) == KHAOZ_ERROR_WRONG_KIND);
    CHECK(khaoz_map_close(lease) == KHAOZ_ERROR_WRONG_KIND);
    CHECK(khaoz_map_release_refusal(lease) == KHAOZ_ERROR_WRONG_KIND);
    CHECK(khaoz_map_close(0) == KHAOZ_ERROR_STALE_HANDLE);
    khaoz_map_facts before{};
    REQUIRE(khaoz_map_read_facts(lease, &before) == KHAOZ_OK);
    REQUIRE(khaoz_map_close(document) == KHAOZ_OK);
    CHECK(khaoz_map_close(document) == KHAOZ_ERROR_STALE_HANDLE);
    khaoz_map_lease_info info{1, 1};
    khaoz_map_refusal refusal{1, 1, 1, 1};
    CHECK(khaoz_map_lease_current(document, &info) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(info.lease == 0);
    CHECK(khaoz_map_reload(document, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(refusal.present == 0);

    khaoz_map_facts facts{};
    CHECK(khaoz_map_read_facts(lease, &facts) == KHAOZ_OK);
    CHECK(facts.generation == before.generation);
    CHECK(facts.one_file == 0);
    CHECK(facts.tiles > 0);
    const auto desc = digest_desc(KHAOZ_MAP_DIGEST_IDENTITY);
    khaoz_map_digest_result digest{};
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_OK);
    // The files are read after the document was closed, and the missing builder is refused before any of them.
    CHECK(refusal.present == 1);
    CHECK(digest.present == 0);
    CHECK(khaoz_map_release_refusal(refusal.detail) == KHAOZ_OK);
    CHECK(khaoz_map_release_refusal(refusal.detail) == KHAOZ_ERROR_STALE_HANDLE);

    CHECK(khaoz_map_release_lease(lease) == KHAOZ_OK);
    CHECK(khaoz_map_release_lease(lease) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(khaoz_map_read_facts(lease, &facts) == KHAOZ_ERROR_STALE_HANDLE);
    CHECK(facts.generation == 0);
}

TEST_CASE("a reload keeps the generation of the same bytes, and a refused one keeps it too") {
    scratch_folder folder;
    const auto place = folder.path / "map.json";
    const auto bytes = bytes_of("fixtures/map/maps/stacked/whole.json");
    write_bytes(place, bytes);
    const auto path = text_of(place);
    const auto answer = open(open_desc(KHAOZ_MAP_SOURCE_FILE, path));
    REQUIRE(answer.status == KHAOZ_OK);
    REQUIRE(answer.document != 0);
    khaoz_map_lease_info first{};
    khaoz_map_lease_info info{};
    khaoz_map_refusal refusal{};
    REQUIRE(khaoz_map_reload(answer.document, &first, &refusal) == KHAOZ_OK);
    write_bytes(place, "{");
    REQUIRE(khaoz_map_reload(answer.document, &info, &refusal) == KHAOZ_OK);
    CHECK(info.lease == 0);
    CHECK(refusal.present == 1);
    CHECK(refusal.reason == static_cast<std::uint32_t>(refusal_reason::schema_malformed));
    CHECK(khaoz_map_release_refusal(refusal.detail) == KHAOZ_OK);
    write_bytes(place, bytes + " ");
    khaoz_map_lease_info again{};
    khaoz_map_refusal other_refusal{};
    khaoz_status first_status = KHAOZ_ERROR_INTERNAL;
    std::latch start(2);
    std::thread peer([&] {
        start.arrive_and_wait();
        first_status = khaoz_map_reload(answer.document, &info, &refusal);
    });
    start.arrive_and_wait();
    const auto second_status = khaoz_map_reload(answer.document, &again, &other_refusal);
    peer.join();
    REQUIRE(first_status == KHAOZ_OK);
    REQUIRE(second_status == KHAOZ_OK);
    CHECK(refusal.present == 0);
    CHECK(other_refusal.present == 0);
    CHECK(info.generation == first.generation + 1);
    CHECK(again.generation == info.generation);
    CHECK(again.lease != info.lease);
    for (const auto lease : {first.lease, info.lease, again.lease})
        CHECK(khaoz_map_release_lease(lease) == KHAOZ_OK);
    CHECK(khaoz_map_close(answer.document) == KHAOZ_OK);
}

TEST_CASE("a call that is made wrongly opens nothing and leaves its answers alone") {
    const std::string folder = "fixtures/map/maps/shore/tiled";
    const auto good = open_desc(KHAOZ_MAP_SOURCE_FOLDER, folder);
    const auto refused_call = [](khaoz_map_open_desc desc) {
        const auto answer = open(desc);
        CHECK(answer.document == 0);
        CHECK(answer.refusal.present == 0);
        return answer.status;
    };
    auto alias = good;
    khaoz_map_token overlapping = 7;
    khaoz_map_refusal separate{};
    alias.content = {byte_view(overlapping), 1};
    CHECK(khaoz_map_open(&alias, &overlapping, &separate) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(overlapping == 7);

    auto desc = good;
    desc.abi_version = khaoz_native_abi_version() + 1;
    CHECK(refused_call(desc) == KHAOZ_ERROR_UNSUPPORTED);
    desc = good;
    desc.byte_size -= 1;
    CHECK(refused_call(desc) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc = good;
    desc.source = 3;
    CHECK(refused_call(desc) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc = good;
    desc.reserved = 1;
    CHECK(refused_call(desc) == KHAOZ_ERROR_INVALID_ARGUMENT);
    using namespace std::string_view_literals;
    for (const auto path : {""sv, "a\0b"sv, "\xc3("sv})
        CHECK(refused_call(open_desc(KHAOZ_MAP_SOURCE_FOLDER, path)) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc = good;
    desc.content.bytes = nullptr;
    CHECK(refused_call(desc) == KHAOZ_ERROR_INVALID_ARGUMENT);

    khaoz_map_token document = 7;
    khaoz_map_refusal refusal{};
    CHECK(khaoz_map_open(nullptr, &document, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    document = 7;
    CHECK(khaoz_map_open(&good, nullptr, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_map_open(&good, &document, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
    // The document's token lies inside the refusal.
    refusal.detail = 7;
    CHECK(khaoz_map_open(&good, &refusal.detail, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(refusal.detail == 7);
    CHECK(document == 7);
}

TEST_CASE("the tiles come whole or not at all") {
    const auto document = opened_public("shore");
    const auto lease = leased(document);
    khaoz_map_tile_buffers buffers{sizeof(khaoz_map_tile_buffers), khaoz_native_abi_version(), nullptr, nullptr, 0, 0};
    khaoz_map_tile_counts counts{};
    REQUIRE(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    REQUIRE(counts.rows > 0);
    REQUIRE(counts.text > 0);
    std::vector<khaoz_map_tile_row> rows(counts.rows, {-9, -9, 9, 9});
    std::vector<std::uint8_t> text(counts.text, 'x');
    buffers.rows = rows.data();
    buffers.text = text.data();
    buffers.row_capacity = counts.rows;
    buffers.text_capacity = counts.text - 1;
    REQUIRE(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(rows.front().x == -9);
    CHECK(text.front() == 'x');
    buffers.text_capacity = counts.text;
    REQUIRE(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_OK);
    std::uint32_t at = 0;
    for (const auto& row : rows) {
        CHECK(row.hash_offset == at);
        at += row.hash_bytes;
    }
    CHECK(at == counts.text);
    buffers.text = byte_view(rows.front());
    buffers.text_capacity = 1;
    CHECK(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_ERROR_INVALID_ARGUMENT);
    buffers.text = byte_view(buffers);
    CHECK(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_ERROR_INVALID_ARGUMENT);
    buffers.text = nullptr;
    CHECK(khaoz_map_read_tiles(lease, &buffers, &counts) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_map_release_lease(lease) == KHAOZ_OK);
    CHECK(khaoz_map_close(document) == KHAOZ_OK);
}

TEST_CASE("a digest is asked for by a known kind, and its text is read as given") {
    const auto document = opened_public("shore");
    const auto lease = leased(document);
    khaoz_map_digest_result digest{};
    khaoz_map_refusal refusal{};
    auto desc = digest_desc(KHAOZ_MAP_DIGEST_WORLD);
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_OK);
    CHECK(digest.present == 1);
    desc.kind = 4;
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(digest.present == 0);
    desc = digest_desc(KHAOZ_MAP_DIGEST_IDENTITY);
    desc.closure = text_view("\xff");
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc = digest_desc(KHAOZ_MAP_DIGEST_IDENTITY);
    desc.builder_id = text_view("\xff");
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc.builder_id = text_view("test");
    desc.options_hash = text_view("\xff");
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    desc = digest_desc(KHAOZ_MAP_DIGEST_IDENTITY);
    desc.reserved = 1;
    CHECK(khaoz_map_read_digest(lease, &desc, &digest, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_map_release_lease(lease) == KHAOZ_OK);
    CHECK(khaoz_map_close(document) == KHAOZ_OK);
}

TEST_CASE("a refusal is read record by record") {
    const std::string folder = "fixtures/map/maps/not-there";
    const auto answer = open(open_desc(KHAOZ_MAP_SOURCE_FOLDER, folder));
    REQUIRE(answer.status == KHAOZ_OK);
    CHECK(answer.document == 0);
    REQUIRE(answer.refusal.present == 1);
    CHECK(answer.refusal.records == 1);
    CHECK(answer.refusal.reason == static_cast<std::uint32_t>(refusal_reason::document_manifest_missing));
    const auto record = record_of(answer.refusal, 0);
    CHECK(record.find("source_name" + folder) != std::string::npos);
    std::uint32_t required = 0;
    constexpr std::uint32_t small_size = 8;
    std::array<std::uint8_t, small_size> small{1, 1, 1, 1, 1, 1, 1, 1};
    CHECK(khaoz_map_read_refusal(answer.refusal.detail, 0, small.data(), small_size, &required) ==
          KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(required == record.size());
    CHECK(std::ranges::count(small, 1) == 8);
    CHECK(khaoz_map_read_refusal(answer.refusal.detail, 1, small.data(), small_size, &required) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_map_release_refusal(answer.refusal.detail) == KHAOZ_OK);
}

TEST_CASE("the record of a refusal with every field is the one that the managed side reads") {
    const auto error = full_refusal();
    const auto expected = bytes_of("fixtures/map/refusal-record.tsv");
    CHECK(hex(refusal_record(error)) + "\n" + map_root_trace::refusal_row(error) + "\n" == expected);
}

TEST_SUITE_END();
