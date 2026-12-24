#pragma once

#include "abi/utf8.hpp"
#include "worlddata/common/base64.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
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
    boolean = 1,
    u8 = 2,
    u16 = 3,
    u32 = 4,
    u64 = 5,
    i16 = 6,
    i32 = 7,
    i64 = 8,
    f32 = 9,
    f64 = 10,
    utf8 = 11,
    bytes = 12,
    sha256 = 13,
    i8 = 14,
    raw_utf16le = 0x10,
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

enum class field_fault : std::uint8_t {
    unknown_type,
    invalid_presence,
    absent_payload,
    invalid_width,
    invalid_boolean,
    odd_utf16,
    invalid_utf8,
    truncated_payload
};

struct field_location {
    std::uint32_t step;
    std::uint32_t ordinal;
    std::uint32_t id;
};

inline std::string field_bits(byte_span bytes) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result;
    for (const auto byte : bytes) {
        const auto value = std::to_integer<unsigned>(byte);
        result.push_back(digits[value >> 4U]);
        result.push_back(digits[value & 0x0fU]);
    }
    return result;
}

struct field_error final : std::runtime_error {
    field_error(field_fault cause, field_location where, std::string payload_bits)
        : std::runtime_error("Malformed TileWorld field " + std::to_string(where.id) + " at step " +
                             std::to_string(where.step) + ", ordinal " + std::to_string(where.ordinal) + ", bits " +
                             payload_bits),
          fault(cause), location(where), bits(std::move(payload_bits)) {}

    field_fault fault;
    field_location location;
    std::string bits;
};

enum class difference_kind : std::uint8_t { step, changed_field, missing_field, extra_field };

struct row_difference {
    difference_kind kind;
    std::uint32_t step;
    std::size_t ordinal;
    std::optional<field> expected;
    std::optional<field> actual;
};

inline bool same_field(const field& expected, const field& actual) {
    return expected.id == actual.id && expected.type == actual.type && expected.present == actual.present &&
           std::ranges::equal(expected.bytes, actual.bytes);
}

inline bool appears_after(std::span<const field> fields, std::size_t ordinal, const field& key) {
    return std::ranges::any_of(fields.subspan(ordinal + 1), [&](const field& next) { return same_field(next, key); });
}

class row_reader {
  public:
    explicit row_reader(byte_span bytes) : pending_(bytes) {}
    byte_span remaining() const { return pending_; }

    byte_span take(std::size_t length) {
        if (length > pending_.size())
            throw std::runtime_error("Truncated TileWorld frame");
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
        if (size > pending_.size() / entry_width)
            throw std::runtime_error("Invalid TileWorld entry count");
        return size;
    }

    std::uint32_t header(std::size_t entry_width) {
        const auto magic = take(4);
        if (!std::ranges::equal(magic, std::as_bytes(std::span("KETT", 4))) || word() != schema ||
            !std::ranges::equal(take(control.size()), std::as_bytes(std::span(control))))
            throw std::runtime_error("Invalid TileWorld row magic, schema or control pin");
        return count(entry_width);
    }

    void end() const {
        if (!pending_.empty())
            throw std::runtime_error("Trailing TileWorld stream data");
    }

  private:
    byte_span pending_;
};

inline std::int32_t integer(row_reader& input) { return std::bit_cast<std::int32_t>(input.word()); }
inline float single(row_reader& input) { return std::bit_cast<float>(input.word()); }

inline std::optional<int> field_width(field_type type) {
    switch (type) {
    case field_type::boolean:
    case field_type::u8:
    case field_type::i8:
        return 1;
    case field_type::u16:
    case field_type::i16:
        return 2;
    case field_type::u32:
    case field_type::i32:
    case field_type::f32:
        return 4;
    case field_type::u64:
    case field_type::i64:
    case field_type::f64:
        return 8;
    case field_type::sha256:
        return 32;
    case field_type::utf8:
    case field_type::bytes:
    case field_type::raw_utf16le:
        return -1;
    }
    return std::nullopt;
}

inline field read_field(row_reader& reader, std::uint32_t step, std::uint32_t ordinal) {
    const auto id = reader.word();
    const auto type = static_cast<field_type>(reader.take(1).front());
    const auto presence = std::to_integer<unsigned>(reader.take(1).front());
    const auto count = reader.word();
    const field_location where{step, ordinal, id};
    if (count > reader.remaining().size())
        throw field_error(field_fault::truncated_payload, where, field_bits(reader.remaining()));
    const auto bytes = reader.take(count);
    const auto fail = [&](field_fault cause) { throw field_error(cause, where, field_bits(bytes)); };
    const auto width = field_width(type);
    if (!width)
        throw field_error(field_fault::unknown_type, where, field_bits(bytes));
    if (presence > 1)
        fail(field_fault::invalid_presence);
    if (presence == 0) {
        if (!bytes.empty())
            fail(field_fault::absent_payload);
        return {id, type, false, bytes};
    }
    if (*width >= 0 && bytes.size() != static_cast<std::size_t>(*width))
        fail(field_fault::invalid_width);
    if (type == field_type::boolean && std::to_integer<unsigned>(bytes.front()) > 1)
        fail(field_fault::invalid_boolean);
    if (type == field_type::raw_utf16le && bytes.size() % 2 != 0)
        fail(field_fault::odd_utf16);
    if (type == field_type::utf8) {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast) Character views can alias byte storage.
        const std::string_view text(reinterpret_cast<const char*>(bytes.data()), bytes.size());
        if (!abi::valid_utf8(text))
            fail(field_fault::invalid_utf8);
    }
    return {id, type, true, bytes};
}

inline void check_step(std::unordered_set<std::uint32_t>& seen, std::uint32_t step) {
    if (step == 0 || !seen.insert(step).second)
        throw std::runtime_error("Invalid or duplicate TileWorld step");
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

inline frame read_frame(row_reader& reader) {
    const auto start = reader.remaining();
    const auto step = reader.word();
    const auto fields = reader.count(10);
    frame row{step, {}, {}};
    row.fields.reserve(fields);
    for (std::uint32_t ordinal = 0; ordinal < fields; ++ordinal)
        row.fields.push_back(read_field(reader, step, ordinal));
    row.bytes = start.first(start.size() - reader.remaining().size());
    return row;
}

inline bool matches_later_field(row_reader& reader, std::uint32_t step, std::uint32_t first, std::uint32_t count,
                                const field& key) {
    try {
        for (auto ordinal = first; ordinal < count; ++ordinal)
            if (same_field(key, read_field(reader, step, ordinal)))
                return true;
    } catch (const std::runtime_error&) {
        // Lookahead only classifies a mismatch that has already been decoded.
        return false;
    }
    return false;
}

inline std::optional<row_difference> first_difference(const frame& expected, byte_span bytes) {
    row_reader reader(bytes);
    const auto step = reader.word();
    if (step != expected.step)
        return row_difference{difference_kind::step, step, 0, {}, {}};

    const auto count = reader.count(10);
    const auto prefix = std::min<std::size_t>(expected.fields.size(), count);
    for (std::uint32_t ordinal = 0; ordinal < prefix; ++ordinal) {
        const auto& want = expected.fields[ordinal];
        const auto got = read_field(reader, step, ordinal);
        if (same_field(want, got))
            continue;

        auto kind = difference_kind::changed_field;
        if (count < expected.fields.size() && appears_after(expected.fields, ordinal, got))
            kind = difference_kind::missing_field;
        else if (count > expected.fields.size() && matches_later_field(reader, step, ordinal + 1, count, want))
            kind = difference_kind::extra_field;
        return row_difference{kind, step, ordinal, want, got};
    }
    if (prefix < expected.fields.size())
        return row_difference{difference_kind::missing_field, step, prefix, expected.fields[prefix], {}};
    if (prefix < count)
        return row_difference{difference_kind::extra_field,
                              step,
                              prefix,
                              {},
                              read_field(reader, step, static_cast<std::uint32_t>(prefix))};
    reader.end();
    return std::nullopt;
}

inline row_stream read_rows(byte_span bytes) {
    row_reader reader(bytes);
    const auto count = reader.header(8);
    row_stream frames;
    std::unordered_set<std::uint32_t> seen;
    frames.reserve(count);
    for (std::uint32_t i = 0; i < count; ++i) {
        auto row = read_frame(reader);
        check_step(seen, row.step);
        frames.push_back(std::move(row));
    }
    reader.end();
    return frames;
}

} // namespace khaoz::worlddata::tiles::trace
