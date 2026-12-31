#include "font_tables.hpp"

#include "font_refusal.hpp"

#include <algorithm>
#include <bit>
#include <cstddef>
#include <optional>
#include <utility>
#include <vector>

namespace khaoz::render::text {
namespace {

constexpr size_t directory_bytes = 12;
constexpr size_t entry_bytes = 16;

class table {
  public:
    table(uint32_t name, std::span<const uint8_t> bytes) : name_(name), bytes_(bytes) {}

    void need(uint64_t bytes) const {
        if (bytes_.size() < bytes)
            refuse();
    }

    [[noreturn]] void refuse() const { throw refused{KHAOZ_TEXT_REASON_FONT_TABLE, name_}; }

    [[nodiscard]] uint32_t u8(size_t at) const {
        need(uint64_t{at} + 1);
        return bytes_[at];
    }

    [[nodiscard]] table slice(size_t at, uint64_t length) const {
        need(at + length);
        return {name_, bytes_.subspan(at, static_cast<size_t>(length))};
    }

    [[nodiscard]] uint32_t u16(size_t at) const {
        need(uint64_t{at} + 2);
        return uint32_t{bytes_[at]} << 8U | bytes_[at + 1];
    }

    [[nodiscard]] int32_t i16(size_t at) const { return static_cast<int16_t>(u16(at)); }
    [[nodiscard]] uint32_t u32(size_t at) const { return u16(at) << 16U | u16(at + 2); }
    [[nodiscard]] size_t size() const { return bytes_.size(); }

  private:
    uint32_t name_;
    std::span<const uint8_t> bytes_;
};

class directory {
  public:
    explicit directory(std::span<const uint8_t> file) : file_(file), entries_(0, file) {
        constexpr uint32_t version_1 = 0x00010000;
        if (file.size() < directory_bytes)
            throw refused{KHAOZ_TEXT_REASON_FONT_FORMAT};
        if (const uint32_t kind = entries_.u32(0); kind != version_1 && kind != table_tag("true"))
            throw refused{KHAOZ_TEXT_REASON_FONT_FORMAT};
        count_ = entries_.u16(4);
        entries_.need(directory_bytes + count_ * entry_bytes);
        for (size_t index = 0; index < count_; ++index)
            static_cast<void>(open(index));
    }

    [[nodiscard]] std::optional<table> find(uint32_t name) const {
        for (size_t index = 0; index < count_; ++index) {
            if (name_of(index) == name)
                return open(index);
        }
        return std::nullopt;
    }

    [[nodiscard]] table required(uint32_t name) const {
        const auto found = find(name);
        if (!found || found->size() == 0)
            throw refused{KHAOZ_TEXT_REASON_FONT_TABLE, name};
        return *found;
    }

  private:
    [[nodiscard]] uint32_t name_of(size_t index) const { return entries_.u32(directory_bytes + index * entry_bytes); }

    [[nodiscard]] table open(size_t index) const {
        const size_t entry = directory_bytes + index * entry_bytes;
        const uint32_t offset = entries_.u32(entry + 8);
        const uint32_t length = entries_.u32(entry + 12);
        if (offset > file_.size() || length > file_.size() - offset)
            throw refused{KHAOZ_TEXT_REASON_FONT_TABLE, name_of(index)};
        return {name_of(index), file_.subspan(offset, length)};
    }

    std::span<const uint8_t> file_;
    table entries_;
    size_t count_{};
};

void check_segments(const table& map) {
    const uint32_t twice_count = map.u16(6);
    if (twice_count == 0 || twice_count % 2 != 0)
        map.refuse();
    map.need(16 + uint64_t{twice_count} * 4);
    const uint32_t search_range = std::bit_floor(twice_count);
    const auto selector = static_cast<uint32_t>(std::bit_width(search_range) - 2);
    if (map.u16(8) != search_range || map.u16(10) != selector || map.u16(12) != twice_count - search_range)
        map.refuse();

    for (size_t segment = 0; segment < twice_count; segment += 2) {
        const uint32_t last = map.u16(14 + segment);
        const uint32_t first = map.u16(16 + twice_count + segment);
        const size_t offset_at = 16 + size_t{3} * twice_count + segment;
        const uint32_t offset = map.u16(offset_at);
        if (first > last)
            map.refuse();
        if (offset != 0)
            map.need(offset_at + offset + uint64_t{2} * (last - first + 1));
    }
}

void check_characters(const table& characters) {
    const size_t count = characters.u16(2);
    characters.need(4 + count * 8);
    for (size_t index = 0; index < count; ++index) {
        const size_t start = characters.u32(4 + index * 8 + 4);
        const uint32_t format = characters.u16(start);
        const uint64_t length = format < 8     ? characters.u16(start + 2)
                                : format == 14 ? characters.u32(start + 2)
                                               : characters.u32(start + 4);
        const auto map = characters.slice(start, length);
        if (format == 4)
            check_segments(map);
        else if (format == 6)
            map.need(10 + uint64_t{map.u16(8)} * 2);
        else if (format == 12 || format == 13)
            map.need(16 + uint64_t{map.u32(12)} * 12);
    }
}

void check_points(const table& glyph, size_t contours) {
    size_t at = 10;
    uint32_t points = 0;
    for (size_t contour = 0; contour < contours; ++contour, at += 2) {
        const uint32_t next = glyph.u16(at) + 1;
        if (next <= points)
            glyph.refuse();
        points = next;
    }
    at += 2 + glyph.u16(at);
    glyph.need(at);
    size_t coordinates = 0;
    const auto width = [](uint32_t flags, uint32_t short_value, uint32_t same_value) {
        return (flags & short_value) ? 1U : (flags & same_value) ? 0U : 2U;
    };
    while (points > 0) {
        const uint32_t flags = glyph.u8(at++);
        const uint32_t run = (flags & 8U) ? glyph.u8(at++) + 1 : 1;
        if (run > points)
            glyph.refuse();
        points -= run;
        coordinates += size_t{run} * (width(flags, 2, 16) + width(flags, 4, 32));
    }
    glyph.need(at + coordinates);
}

class glyph_records {
  public:
    glyph_records(table outlines, std::vector<uint32_t> locations)
        : outlines_(outlines), locations_(std::move(locations)), depths_(locations_.size() - 1, unknown) {}

    void check(uint32_t limit) {
        for (size_t index = 0; index < depths_.size(); ++index)
            static_cast<void>(depth_of({.index = index, .remaining = limit}));
    }

  private:
    static constexpr uint32_t unknown = UINT32_MAX;
    static constexpr uint32_t visiting = unknown - 1;

    struct glyph_request {
        size_t index;
        uint32_t remaining;
    };

    uint32_t depth_of(glyph_request request) {
        const auto [index, remaining] = request;
        if (index >= depths_.size() || depths_[index] == visiting)
            outlines_.refuse();
        auto& depth = depths_[index];
        if (depth == unknown) {
            depth = visiting;
            const size_t at = locations_[index];
            const table glyph = outlines_.slice(at, locations_[index + 1] - at);
            depth = glyph.size() != 0 ? check_record(glyph, remaining) : 0;
        }
        if (depth > remaining)
            outlines_.refuse();
        return depth;
    }

    uint32_t check_record(const table& glyph, uint32_t remaining) {
        glyph.need(10);
        const int32_t contours = glyph.i16(0);
        if (contours >= 0) {
            if (contours != 0)
                check_points(glyph, static_cast<size_t>(contours));
            return 0;
        }
        if (contours != -1 || remaining == 0)
            glyph.refuse();

        size_t at = 10;
        uint32_t deepest = 0;
        uint32_t flags = 0;
        do {
            flags = glyph.u16(at);
            const uint32_t component = glyph.u16(at + 2);
            at += (flags & 1U) ? 8 : 6;
            if (flags & 8U)
                at += 2;
            else if (flags & 64U)
                at += 4;
            else if (flags & 128U)
                at += 8;
            glyph.need(at);
            deepest = std::max(deepest, 1 + depth_of({.index = component, .remaining = remaining - 1}));
        } while (flags & 32U);
        if (flags & 256U)
            glyph.need(at + 2 + glyph.u16(at));
        return deepest;
    }

    table outlines_;
    std::vector<uint32_t> locations_;
    std::vector<uint32_t> depths_;
};

void check_outlines(const directory& tables, const table& limit, uint32_t glyphs) {
    const table offsets = tables.required(table_tag("loca"));
    const table outlines = tables.required(table_tag("glyf"));
    const table head = tables.required(table_tag("head"));
    head.need(54);
    const uint32_t em = head.u16(18);
    const uint32_t format = head.u16(50);
    if (em == 0 || format > 1)
        head.refuse();
    std::vector<uint32_t> locations(size_t{glyphs} + 1);
    uint32_t start = 0;
    for (size_t glyph = 0; glyph <= glyphs; ++glyph) {
        const uint32_t next = format == 0 ? offsets.u16(glyph * 2) * 2 : offsets.u32(glyph * 4);
        if (next < start)
            offsets.refuse();
        locations[glyph] = next;
        start = next;
    }
    outlines.need(start);
    const uint32_t depth = limit.size() >= 32 ? std::min(8U, limit.u16(30)) : 0;
    glyph_records{outlines, std::move(locations)}.check(depth);
}

void check_kerning(const directory& tables) {
    if (const auto positions = tables.find(table_tag("GPOS"))) {
        positions->need(10);
        const size_t list = positions->u16(8);
        if (list < 10)
            positions->refuse();
        positions->need(list + 2 + uint64_t{positions->u16(list)} * 2);
    }
    if (const auto pairs = tables.find(table_tag("kern"))) {
        pairs->need(12);
        if (pairs->u16(2) != 0 && pairs->u16(8) == 1)
            pairs->need(18 + uint64_t{pairs->u16(10)} * 6);
    }
}

} // namespace

void check_tables(std::span<const uint8_t> file) {
    const directory tables{file};
    const table limit = tables.required(table_tag("maxp"));
    const uint32_t glyphs = limit.u16(4);
    const table lines = tables.required(table_tag("hhea"));
    const uint32_t advances = lines.u16(34);
    if (lines.i16(4) <= lines.i16(6) || advances == 0 || advances > glyphs)
        lines.refuse();
    tables.required(table_tag("hmtx")).need(uint64_t{advances} * 4);
    check_characters(tables.required(table_tag("cmap")));
    check_outlines(tables, limit, glyphs);
    check_kerning(tables);
}

} // namespace khaoz::render::text
