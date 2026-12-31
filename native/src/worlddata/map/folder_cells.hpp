#pragma once

#include "canonical_text.hpp"
#include "folder_answers.hpp"
#include "folder_lines.hpp"
#include "map_json.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

/// Reads the values of one row and refuses the row at the first one of another form.
class folder_cells {
  public:
    folder_cells(const folder_lines& lines, std::uint64_t line) noexcept : lines_(lines), line_(line) {}

    void require(bool good, folder_fault fault = folder_fault::malformed) const {
        if (!good)
            lines_.refuse(fault, line_);
    }
    [[nodiscard]] std::int64_t whole(std::string_view text, std::int64_t least, std::int64_t most) const {
        const auto value = canonical_int64(text);
        require(value.has_value());
        require(value.value_or(0) >= least && value.value_or(0) <= most, folder_fault::out_of_range);
        return value.value_or(0);
    }
    [[nodiscard]] std::int32_t coordinate(std::string_view text) const {
        return static_cast<std::int32_t>(whole(text, -32768, 32767));
    }
    [[nodiscard]] std::string_view text(std::string_view value) const {
        require(value.starts_with('"'));
        return value;
    }
    /// The bytes of a quoted lower case hex text of exactly this length.
    template <std::size_t Size> [[nodiscard]] std::array<std::byte, Size> hash(std::string_view value) const {
        std::array<std::byte, Size> bytes{};
        require(value.size() == 2 * Size + 2 && value.front() == '"');
        const auto digit = [&](char unit) {
            const bool number = unit >= '0' && unit <= '9';
            require(number || (unit >= 'a' && unit <= 'f'));
            return static_cast<unsigned>(unit - (number ? '0' : 'a' - 10));
        };
        for (std::size_t at = 0; at < Size; ++at)
            bytes[at] = static_cast<std::byte>(digit(value[2 * at + 1]) << 4U | digit(value[2 * at + 2]));
        return bytes;
    }
    /// The elements of a list that must have exactly this many.
    template <std::size_t Size> [[nodiscard]] std::array<std::string_view, Size> list(std::string_view value) const {
        std::array<std::string_view, Size> cells{};
        require(value.starts_with('[') && canonical_cells(value, cells) == Size);
        return cells;
    }
    /// How a page names this file. A length over the limit is an answer about the named file and not about the page.
    [[nodiscard]] file_ref file(std::string_view value, const folder_file& name) const {
        const auto cells = list<2>(value);
        const auto bytes = static_cast<std::uint64_t>(whole(cells[1], 1, std::numeric_limits<std::int64_t>::max()));
        const file_ref named{hash<32>(cells[0]), bytes};
        if (bytes > folder_limit(name.kind))
            throw folder_refused({folder_fault::over_limit, name, named});
        return named;
    }

  private:
    const folder_lines& lines_;
    std::uint64_t line_;
};

/// Takes the members of an object in the only order that a save writes. An unknown or a doubled one stays behind.
class folder_members {
  public:
    folder_members(const folder_cells& cells, std::string_view value)
        : cells_(cells), members_(checked(cells, value)) {}

    [[nodiscard]] std::optional<std::string_view> maybe(std::string_view name) { return members_.maybe(name); }
    [[nodiscard]] std::string_view need(std::string_view name) {
        const auto value = maybe(name);
        cells_.require(value.has_value());
        return value.value_or(std::string_view());
    }
    void done() const { cells_.require(members_.done()); }

  private:
    static std::string_view checked(const folder_cells& cells, std::string_view value) {
        cells.require(value.starts_with('{'));
        return value;
    }

    const folder_cells& cells_;
    canonical_walk members_;
};

} // namespace khaoz::worlddata::map
