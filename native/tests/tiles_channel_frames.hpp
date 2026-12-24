#pragma once

#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <cstdio>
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

    template <class Value> void operator()(std::uint32_t id, field_type type, std::string_view, Value value) const {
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
        row([&](std::uint32_t, field_type, std::string_view name, auto value) {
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
    template <class Value> static std::string spelled(Value value) {
        if constexpr (std::is_same_v<Value, float>) {
            std::array<char, 11> text{};
            std::snprintf(text.data(), text.size(), "0x%08x",
                          static_cast<unsigned>(std::bit_cast<std::uint32_t>(value)));
            return text.data();
        } else {
            return std::to_string(value);
        }
    }

    std::string path_;
    std::ofstream file_;
};

} // namespace khaoz::worlddata::tiles::trace
