#pragma once

#include "khaoz/khaoz_tiles.h"
#include "worlddata_file_fixture.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

struct file_token_owner {
    khaoz_worldstore_token token = 0;

    file_token_owner() = default;
    file_token_owner(const file_token_owner&) = delete;
    file_token_owner& operator=(const file_token_owner&) = delete;
    ~file_token_owner() {
        if (token != 0)
            khaoz_tiles_release_file(token);
    }
};

struct file_fixture {
    worlddata::files::test::temporary_folder folder;
    std::vector<uint16_t> units;
    khaoz_tiles_file_path path{};
    khaoz_tiles_refusal refusal{};

    file_fixture() {
        const auto text = folder.path.u16string();
        units.assign(text.begin(), text.end());
        path = {static_cast<uint32_t>(sizeof(path)),
                khaoz_native_abi_version(),
                {units.data(), static_cast<uint32_t>(units.size()), 1, {}}};
    }
    file_fixture(const file_fixture&) = delete;
    file_fixture& operator=(const file_fixture&) = delete;
    ~file_fixture() {
        if (refusal.detail)
            khaoz_tiles_release_refusal(refusal.detail);
    }

    void write_manifest(std::string_view text) { worlddata::files::test::put_file(folder.path / "world.json", text); }
    void capture(file_token_owner& capture) {
        REQUIRE(khaoz_tiles_capture_world(&path, &capture.token, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
        REQUIRE(capture.token != 0);
    }
};

inline std::string file_data(khaoz_worldstore_token token, uint32_t kind) {
    uint32_t required = 0;
    REQUIRE(khaoz_tiles_file_data(token, kind, nullptr, 0, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<uint8_t> storage(required);
    REQUIRE(khaoz_tiles_file_data(token, kind, storage.data(), required, &required) == KHAOZ_OK);
    return std::string(storage.begin(), storage.end());
}

inline std::vector<uint8_t> file_refusal_detail(const khaoz_tiles_refusal& refusal) {
    uint32_t required = 0;
    REQUIRE(khaoz_tiles_read_refusal(refusal.detail, nullptr, 0, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<uint8_t> storage(required);
    REQUIRE(khaoz_tiles_read_refusal(refusal.detail, storage.data(), required, &required) == KHAOZ_OK);
    return storage;
}

inline std::optional<std::span<const uint8_t>> find_file_refusal_field(std::span<const uint8_t> detail, uint16_t tag) {
    std::size_t offset = 4;
    while (offset + 8 <= detail.size()) {
        const auto actual_tag =
            static_cast<unsigned>(detail[offset]) | (static_cast<unsigned>(detail[offset + 1]) << 8U);
        std::size_t length = 0;
        for (unsigned index = 0; index < 4; ++index)
            length |= std::size_t{detail[offset + 4 + index]} << (index * 8U);
        offset += 8;
        REQUIRE(length <= detail.size() - offset);
        if (actual_tag == tag) {
            return detail.subspan(offset, length);
        }
        offset += length;
    }
    return std::nullopt;
}

inline std::vector<uint8_t> file_refusal_field(const khaoz_tiles_refusal& refusal, uint16_t tag) {
    const auto detail = file_refusal_detail(refusal);
    const auto field = find_file_refusal_field(detail, tag);
    return field ? std::vector<uint8_t>(field->begin(), field->end()) : std::vector<uint8_t>{};
}

inline std::string file_refusal_text(const khaoz_tiles_refusal& refusal, uint16_t tag) {
    const auto content = file_refusal_field(refusal, tag);
    return {content.begin(), content.end()};
}

template <typename Number> Number file_refusal_number(const khaoz_tiles_refusal& refusal, uint16_t tag) {
    const auto field = file_refusal_field(refusal, tag);
    std::array<uint8_t, sizeof(Number)> bytes{};
    REQUIRE(field.size() == bytes.size());
    std::copy_n(field.begin(), bytes.size(), bytes.begin());
    return std::bit_cast<Number>(bytes);
}

inline uint8_t file_refusal_cause(const khaoz_tiles_refusal& refusal) {
    const auto inner = file_refusal_field(refusal, KHAOZ_TILES_FIELD_INNER_CAUSE);
    REQUIRE(inner.size() == 13);
    return inner[8];
}

inline void check_file_bound(const khaoz_tiles_refusal& refusal, std::string_view field, int64_t limit) {
    REQUIRE(refusal.present == 1);
    CHECK(refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED));
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_FIELD) == field);
    CHECK(file_refusal_number<int64_t>(refusal, KHAOZ_TILES_FIELD_LIMIT) == limit);
    CHECK(file_refusal_number<int64_t>(refusal, KHAOZ_TILES_FIELD_ACTUAL) == limit + 1);
}

inline std::string json_number_array(std::string_view prefix, std::size_t count) {
    std::string fixture(prefix);
    fixture.resize(prefix.size() + (2 * count) - 1, '0');
    for (std::size_t index = prefix.size() + 1; index < fixture.size(); index += 2)
        fixture[index] = ',';
    fixture += "]}";
    return fixture;
}

} // namespace khaoz::test
