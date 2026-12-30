#pragma once

#include "canonical_text.hpp"
#include "folder_answers.hpp"
#include "folder_names.hpp"
#include "folder_refusal.hpp"

#include "../json/token_reader.hpp"

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// The rows of one file of a map, whose head has named this format, this map and this file.
class folder_lines {
  public:
    /// The map id is the exact bytes of a quoted text. The text outlives the object.
    folder_lines(std::string_view text, const folder_file& file, std::string_view map_id);

    /// The highest count that a square has given, from the head of its things.
    [[nodiscard]] std::int32_t mark() const noexcept { return mark_; }
    /// The exact bytes of the layer id, from the head of a plant file.
    [[nodiscard]] std::string_view layer_id() const noexcept { return layer_id_; }

    /// Gives every row as one canonical value. Throws folder_refused at the first line of another form, also when the
    /// visitor misses a member.
    template <typename Visit> void for_each(Visit&& visit) const {
        std::uint64_t line = first_line_;
        for (auto rest = rows_; !rest.empty(); line += gap_.size()) {
            const auto row = next(rest, line);
            try {
                visit(row, line);
            } catch (const json::read_error&) {
                refuse(folder_fault::malformed, line);
            }
        }
    }
    /// The number of rows, found without reading them.
    [[nodiscard]] std::uint64_t count() const noexcept;
    [[noreturn]] void refuse(folder_fault fault, std::uint64_t line) const;

  private:
    [[nodiscard]] std::string_view next(std::string_view& rest, std::uint64_t line) const;
    void check_head(std::string_view map_id);

    folder_file file_;
    std::string_view rows_;
    std::string_view gap_;
    std::uint64_t first_line_ = 1;
    std::int32_t mark_ = 0;
    std::string_view layer_id_;
};

/// What stands between two lines. In a piece it is an empty line too, so that Git can merge two rows that stand
/// together.
[[nodiscard]] std::string_view folder_gap(folder_kind kind) noexcept;
/// The last line of every file. Without it the file is cut.
inline constexpr std::string_view folder_end_line = "{\"end\":true}\n";
/// Whether a line is one JSON value without spaces, with the escapes and the number text that a save writes.
[[nodiscard]] bool canonical_json(std::string_view line);
/// The head of a file, without a mark and without the id of a plant layer.
[[nodiscard]] std::string folder_head(const folder_file& file, std::string_view map_id);

} // namespace khaoz::worlddata::map
