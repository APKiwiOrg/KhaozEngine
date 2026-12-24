#pragma once

#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <ios>
#include <optional>
#include <string>
#include <string_view>
#include <type_traits>

#include <doctest/doctest.h>

/// A channel row hands its fields to a visitor in declared order, each with its id, type, name and value.
namespace khaoz::worlddata::tiles::trace {

/// The UTF-16LE bytes of a text range, or nothing for an absent one.
using row_text = std::optional<std::string>;

/// Appends the bytes that the digest of a channel covers.
struct field_digest {
    std::string& bytes;

    template <class Value> void operator()(std::uint32_t, field_type, std::string_view, Value value) const {
        if constexpr (std::is_same_v<Value, float>)
            write_little(bytes, std::bit_cast<std::uint32_t>(value));
        else
            write_little(bytes, value);
    }
};

/// Adds the fields of a row that the frame shows in full.
struct field_frame {
    manifest_frame& rows;

    template <class Value>
    void operator()(std::uint32_t id, field_type type, std::string_view, const Value& value) const {
        if constexpr (std::is_same_v<Value, row_text>)
            rows.units(id, value);
        else
            rows.number(id, type, std::optional(value));
    }
};

/// The folder that KETT_ROWS names, or an empty text.
inline std::string rows_folder() {
#if defined(_WIN32)
    // MSVC deprecates getenv (C4996), and _dupenv_s is its supported replacement.
    char* raw = nullptr;
    std::size_t size = 0;
    std::string folder;
    if (_dupenv_s(&raw, &size, "KETT_ROWS") == 0 && raw != nullptr)
        folder = raw;
    std::free(raw);
    return folder;
#else
    const char* raw = std::getenv("KETT_ROWS");
    return raw != nullptr ? raw : "";
#endif
}

/// Every row of one table in one step as tab-separated text, for compare-tile-rows.py. It writes nothing without
/// KETT_ROWS.
class text_table {
  public:
    text_table(std::uint32_t step, std::string_view name) {
        if (const auto folder = rows_folder(); !folder.empty())
            path_ = folder + '/' + std::to_string(step) + '-' + std::string(name) + ".native.tsv";
    }

    /// `row` takes the visitor of its fields.
    template <class Row> void add(Row row) {
        if (path_.empty())
            return;
        std::string names, values;
        row([&](std::uint32_t, field_type, std::string_view name, const auto& value) {
            const std::string_view gap = values.empty() ? "" : "\t";
            names.append(gap).append(name);
            values.append(gap).append(spelled(value));
        });
        if (!file_.is_open()) {
            file_.open(path_, std::ios::binary | std::ios::trunc);
            REQUIRE(file_.is_open());
            file_ << names << '\n';
        }
        file_ << values << '\n';
    }

  private:
    template <unsigned digits> static std::string hex(std::uint32_t bits) {
        std::string text;
        for (unsigned left = digits; left > 0; --left)
            text.push_back("0123456789abcdef"[(bits >> (4 * (left - 1))) & 0xfU]);
        return text;
    }

    template <class Value> static std::string spelled(const Value& value) {
        if constexpr (std::is_same_v<Value, float>) {
            return "0x" + hex<8>(std::bit_cast<std::uint32_t>(value));
        } else if constexpr (std::is_same_v<Value, row_text>) {
            if (!value)
                return "absent";
            std::string units = "u";
            for (std::size_t at = 0; at + 1 < value->size(); at += 2)
                units += "-" + hex<2>(static_cast<unsigned char>((*value)[at + 1])) +
                         hex<2>(static_cast<unsigned char>((*value)[at]));
            return units;
        } else {
            return std::to_string(value);
        }
    }

    std::string path_;
    std::ofstream file_;
};

} // namespace khaoz::worlddata::tiles::trace
