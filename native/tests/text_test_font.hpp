#pragma once

#include "environment.hpp"
#include "khaoz/khaoz_text.h"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::test::text {

using bytes = std::vector<uint8_t>;

inline uint32_t u16(const bytes& data, size_t at) {
    REQUIRE(at + 2 <= data.size());
    return uint32_t{data[at]} << 8U | data[at + 1];
}

inline int i16(const bytes& data, size_t at) { return static_cast<int16_t>(u16(data, at)); }

inline uint32_t u32(const bytes& data, size_t at) { return u16(data, at) << 16U | u16(data, at + 2); }

inline void put16(bytes& data, size_t at, uint32_t value) {
    REQUIRE(at + 2 <= data.size());
    data[at] = static_cast<uint8_t>(value >> 8U);
    data[at + 1] = static_cast<uint8_t>(value);
}

inline void put32(bytes& data, size_t at, uint32_t value) {
    put16(data, at, value >> 16U);
    put16(data, at + 2, value & 0xffffU);
}

inline uint32_t tag(std::string_view name) {
    uint32_t result = 0;
    for (const char letter : name)
        result = result << 8U | static_cast<uint8_t>(letter);
    return result;
}

// A TrueType file taken apart, so that a test can change one table and put it together again.
struct font_file {
    struct table {
        std::string name;
        bytes data;
    };

    std::vector<table> tables;

    static font_file read(const bytes& file) {
        font_file result;
        for (size_t index = 0; index < u16(file, 4); ++index) {
            const size_t entry = 12 + index * 16;
            const auto start = file.begin() + u32(file, entry + 8);
            const auto name = file.begin() + static_cast<std::ptrdiff_t>(entry);
            result.tables.push_back({std::string(name, name + 4), bytes(start, start + u32(file, entry + 12))});
        }
        return result;
    }

    [[nodiscard]] bytes& operator[](std::string_view name) {
        const auto found = std::ranges::find(tables, name, &table::name);
        REQUIRE(found != tables.end());
        return found->data;
    }

    void remove(std::string_view name) {
        std::erase_if(tables, [&](const table& entry) { return entry.name == name; });
    }

    [[nodiscard]] bytes write() const {
        bytes file(12 + tables.size() * 16);
        put32(file, 0, 0x00010000);
        put16(file, 4, static_cast<uint32_t>(tables.size()));
        for (size_t index = 0; index < tables.size(); ++index) {
            const size_t entry = 12 + index * 16;
            put32(file, entry, tag(tables[index].name));
            put32(file, entry + 8, static_cast<uint32_t>(file.size()));
            put32(file, entry + 12, static_cast<uint32_t>(tables[index].data.size()));
            file.insert(file.end(), tables[index].data.begin(), tables[index].data.end());
        }
        return file;
    }

    // The segment mapping of the last Unicode table, read from front to back.
    [[nodiscard]] uint32_t letter(char32_t code) {
        const bytes& map = (*this)["cmap"];
        const size_t start = u32(map, 4 + (u16(map, 2) - size_t{1}) * 8 + 4);
        REQUIRE(u16(map, start) == 4);
        const size_t doubled = u16(map, start + 6);
        for (size_t at = start + 14; at < start + 14 + doubled; at += 2) {
            const uint32_t first = u16(map, at + doubled + 2);
            if (code > u16(map, at))
                continue;
            if (code < first)
                return 0;
            const uint32_t delta = u16(map, at + 2 * doubled + 2);
            const size_t offset_at = at + 3 * doubled + 2;
            const uint32_t offset = u16(map, offset_at);
            if (offset == 0)
                return (code + delta) & 0xffffU;
            const uint32_t found = u16(map, offset_at + offset + size_t{2} * (code - first));
            return found == 0 ? 0 : (found + delta) & 0xffffU;
        }
        return 0;
    }

    [[nodiscard]] size_t advance_offset(char32_t code) {
        const uint32_t last = u16((*this)["hhea"], 34) - 1;
        return size_t{4} * std::min(letter(code), last);
    }

    [[nodiscard]] int advance(char32_t code) { return i16((*this)["hmtx"], advance_offset(code)); }

    // Pixels in one font unit.
    [[nodiscard]] double scale(float size) { return double{size} / u16((*this)["head"], 18); }
};

inline bytes shipped_file() {
    const std::string given = env_value("KHAOZ_REPOSITORY_ROOT");
    const std::filesystem::path root = given.empty() ? KHAOZ_REPOSITORY_ROOT : given;
    const auto path = root / "KhaozEngine.Render2D/Assets/Roboto-Regular.ttf";
    INFO(path.string());
    std::ifstream stream(path, std::ios::binary);
    REQUIRE(stream.good());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

inline khaoz_status open(const bytes& file, khaoz_text_font_token& token, khaoz_text_refusal& refusal) {
    const khaoz_text_font_desc desc{sizeof(desc), KHAOZ_TEXT_DESCRIPTOR_VERSION, file.data(), file.size()};
    return khaoz_text_font_create(&desc, &token, &refusal);
}

class open_font {
  public:
    explicit open_font(const bytes& file) {
        khaoz_text_refusal refusal{};
        REQUIRE(open(file, token_, refusal) == KHAOZ_OK);
        REQUIRE(token_ != 0);
    }
    ~open_font() { khaoz_text_font_destroy(token_, nullptr); }
    open_font(const open_font&) = delete;
    open_font& operator=(const open_font&) = delete;

    [[nodiscard]] khaoz_text_font_token token() const { return token_; }

    [[nodiscard]] float measure(std::u16string_view text, const khaoz_text_style& style) const {
        const std::vector<uint16_t> units(text.begin(), text.end());
        float width = -1;
        khaoz_text_refusal refusal{};
        REQUIRE(khaoz_text_measure(token_, &style, units.data(), static_cast<uint32_t>(units.size()), &width,
                                   &refusal) == KHAOZ_OK);
        return width;
    }

  private:
    khaoz_text_font_token token_{};
};

// The shipped font without an "x", and without figures and capitals too unless they are asked for. It has a "w".
inline bytes icon_file(bool capitals = false) {
    auto file = font_file::read(shipped_file());
    bytes& characters = file["cmap"];
    const size_t start = u32(characters, 8);
    const size_t doubled = u16(characters, start + 6);
    size_t segment = start + 14;
    while (u16(characters, segment) < U'x')
        segment += 2;
    REQUIRE(u16(characters, segment + doubled + 2) < U'x');
    put16(characters, segment, U'w');
    if (!capitals)
        put16(characters, segment + doubled + 2, U'w');
    return file.write();
}

} // namespace khaoz::test::text
