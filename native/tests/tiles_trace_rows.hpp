#pragma once

#include "abi/utf8.hpp"
#include "worlddata/common/base64.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <stdexcept>
#include <string_view>
#include <unordered_set>
#include <utility>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

inline constexpr std::uint32_t schema = 1;
inline constexpr std::array<std::uint8_t, 20> control{
    0x40, 0xea, 0x63, 0xa2, 0x62, 0x53, 0xe5, 0xa4, 0x03, 0xe0,
    0x7a, 0x9e, 0x9f, 0x2b, 0xac, 0x17, 0x15, 0x84, 0xe7, 0x6d,
};

enum class field_type : std::uint8_t {
    boolean = 1, u8 = 2, u16 = 3, u32 = 4, u64 = 5, i16 = 6, i32 = 7, i64 = 8,
    f32 = 9, f64 = 10, utf8 = 11, bytes = 12, sha256 = 13, i8 = 14, raw_utf16le = 0x10,
};

struct command {
    std::uint32_t step;
    std::uint32_t opcode;
    byte_span payload;
};

struct field {
    std::uint32_t id;
    field_type type;
    bool present;
    byte_span bytes;
};

struct frame {
    std::uint32_t step;
    std::vector<field> fields;
    byte_span bytes;
};

using row_stream = std::vector<frame>;

class row_reader {
public:
    explicit row_reader(byte_span bytes) : pending_(bytes) {}
    byte_span remaining() const { return pending_; }

    byte_span take(std::size_t length) {
        if (length > pending_.size()) throw std::runtime_error("Truncated TileWorld frame");
        auto bytes = pending_.first(length);
        pending_ = pending_.subspan(length);
        return bytes;
    }

    std::uint32_t word() {
        const auto bytes = take(4);
        std::uint32_t value = 0;
        for (unsigned i = 0; i < 4; ++i)
            value |= std::to_integer<std::uint32_t>(bytes[i]) << (i * 8);
        return value;
    }

    byte_span block() { return take(word()); }

    std::uint32_t count(std::size_t entry_width) {
        const auto size = word();
        if (size > pending_.size() / entry_width) throw std::runtime_error("Invalid TileWorld entry count");
        return size;
    }

    std::uint32_t header(std::size_t entry_width) {
        const auto magic = take(4);
        if (std::string_view(reinterpret_cast<const char*>(magic.data()), magic.size()) != "KETT" ||
            word() != schema || !std::ranges::equal(take(control.size()), std::as_bytes(std::span(control))))
            throw std::runtime_error("Invalid TileWorld row magic, schema or control pin");
        return count(entry_width);
    }

    void end() const {
        if (!pending_.empty()) throw std::runtime_error("Trailing TileWorld stream data");
    }

private:
    byte_span pending_;
};

inline int field_width(field_type type) {
    switch (type) {
        case field_type::boolean: case field_type::u8: case field_type::i8: return 1;
        case field_type::u16: case field_type::i16: return 2;
        case field_type::u32: case field_type::i32: case field_type::f32: return 4;
        case field_type::u64: case field_type::i64: case field_type::f64: return 8;
        case field_type::sha256: return 32;
        case field_type::utf8: case field_type::bytes: case field_type::raw_utf16le: return -1;
    }
    throw std::runtime_error("Unknown TileWorld field type");
}

inline field read_field(row_reader& reader) {
    const auto id = reader.word();
    const auto type = static_cast<field_type>(reader.take(1).front());
    const auto presence = std::to_integer<unsigned>(reader.take(1).front());
    const auto bytes = reader.block();
    const int width = field_width(type);
    if (presence > 1 || (presence == 0 && !bytes.empty()))
        throw std::runtime_error("Invalid TileWorld field presence");
    if (presence == 1 &&
        ((width >= 0 && bytes.size() != static_cast<std::size_t>(width)) ||
         (type == field_type::boolean && std::to_integer<unsigned>(bytes.front()) > 1) ||
         (type == field_type::raw_utf16le && bytes.size() % 2 != 0) ||
         (type == field_type::utf8 && !abi::valid_utf8(
             {reinterpret_cast<const char*>(bytes.data()), bytes.size()}))))
        throw std::runtime_error("Invalid TileWorld field bytes");
    return {id, type, presence == 1, bytes};
}

inline void check_step(std::unordered_set<std::uint32_t>& seen, std::uint32_t step) {
    if (step == 0 || !seen.insert(step).second) throw std::runtime_error("Invalid or duplicate TileWorld step");
}

inline std::vector<command> read_commands(byte_span bytes) {
    row_reader reader(bytes);
    const auto count = reader.header(12);
    std::vector<command> commands;
    std::unordered_set<std::uint32_t> seen;
    commands.reserve(count);
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto step = reader.word();
        const auto opcode = reader.word();
        check_step(seen, step);
        if (opcode == 0 || opcode > 24 || step / 1000 != opcode - 1)
            throw std::runtime_error("Unknown TileWorld opcode or step outside its range");
        commands.push_back({step, opcode, reader.block()});
    }
    reader.end();
    return commands;
}

inline row_stream read_rows(byte_span bytes) {
    row_reader reader(bytes);
    const auto count = reader.header(8);
    row_stream frames;
    std::unordered_set<std::uint32_t> seen;
    frames.reserve(count);
    for (std::uint32_t i = 0; i < count; ++i) {
        const auto start = reader.remaining();
        const auto step = reader.word();
        check_step(seen, step);
        const auto fields = reader.count(10);
        frame row{step, {}, {}};
        row.fields.reserve(fields);
        for (std::uint32_t ordinal = 0; ordinal < fields; ++ordinal)
            row.fields.push_back(read_field(reader));
        row.bytes = start.first(start.size() - reader.remaining().size());
        frames.push_back(std::move(row));
    }
    reader.end();
    return frames;
}

}
