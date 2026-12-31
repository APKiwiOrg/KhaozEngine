#include "font_tables.hpp"

#include "font_refusal.hpp"

#include <cstddef>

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

    // Empty when the font has no such table.
    [[nodiscard]] table find(uint32_t name) const {
        for (size_t index = 0; index < count_; ++index) {
            if (name_of(index) == name)
                return open(index);
        }
        return {name, {}};
    }

    [[nodiscard]] table required(uint32_t name) const {
        const table found = find(name);
        if (found.size() == 0)
            found.refuse();
        return found;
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

void check_characters(const table& characters) {
    const size_t count = characters.u16(2);
    for (size_t index = 0; index < count; ++index) {
        const uint32_t start = characters.u32(4 + index * 8 + 4);
        const uint32_t format = characters.u16(start);
        const uint64_t length = format < 8     ? characters.u16(start + size_t{2})
                                : format == 14 ? characters.u32(start + size_t{2})
                                               : characters.u32(start + size_t{4});
        characters.need(start + length);
    }
}

void check_outlines(const directory& tables, uint32_t glyphs) {
    const table offsets = tables.required(table_tag("loca"));
    const table outlines = tables.required(table_tag("glyf"));
    const table head = tables.required(table_tag("head"));
    head.need(54);
    const uint32_t em = head.u16(18);
    const uint32_t format = head.u16(50);
    if (em == 0 || format > 1)
        head.refuse();
    uint64_t start = 0;
    for (size_t glyph = 0; glyph <= glyphs; ++glyph) {
        const uint64_t next = format == 0 ? uint64_t{offsets.u16(glyph * 2)} * 2 : offsets.u32(glyph * 4);
        if (next < start)
            offsets.refuse();
        start = next;
    }
    outlines.need(start);
}

void check_kerning(const directory& tables) {
    if (const table positions = tables.find(table_tag("GPOS")); positions.size() != 0)
        positions.need(10);
    const table pairs = tables.find(table_tag("kern"));
    if (pairs.size() == 0)
        return;
    pairs.need(12);
    if (pairs.u16(2) != 0 && pairs.u16(8) == 1)
        pairs.need(18 + uint64_t{pairs.u16(10)} * 6);
}

} // namespace

void check_tables(std::span<const uint8_t> file) {
    const directory tables{file};
    const uint32_t glyphs = tables.required(table_tag("maxp")).u16(4);
    const table lines = tables.required(table_tag("hhea"));
    const uint32_t advances = lines.u16(34);
    if (lines.i16(4) <= lines.i16(6) || advances == 0 || advances > glyphs)
        lines.refuse();
    tables.required(table_tag("hmtx")).need(uint64_t{advances} * 4);
    check_characters(tables.required(table_tag("cmap")));
    check_outlines(tables, glyphs);
    check_kerning(tables);
}

} // namespace khaoz::render::text
