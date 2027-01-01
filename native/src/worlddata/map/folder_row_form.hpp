#pragma once

#include "canonical_text.hpp"
#include "folder_budget.hpp"
#include "folder_rows.hpp"
#include "root_block.hpp"
#include "surface_patch.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// Compares rows with the only text that a save writes for them. Each row goes through the reader and the writer that
/// format 9 has for its type, so both formats accept the same values. Every comparison charges the memory that it needs
/// and gives it back. It throws budget_exceeded when there is not enough.
class row_form {
  public:
    /// The members of map.json, which give the versions and the layers that the rows belong to.
    explicit row_form(const canonical_object& settings);

    /// Whether map.json itself holds only values that a save writes.
    [[nodiscard]] static bool settings(const canonical_object& settings, folder_budget& budget);
    /// The first row of a list that a save would not write, or nothing.
    [[nodiscard]] std::optional<std::size_t> first_wrong(thing_list list, std::span<const std::string_view> rows,
                                                         folder_budget& budget) const;
    /// Whether a patch has the bytes of its codec. A patch over its size limit has not.
    [[nodiscard]] static bool patch(std::string_view row, folder_budget& budget);

    /// The most memory that rows with a text of this length take in the types of format 9.
    [[nodiscard]] static std::uint64_t typed_bytes(std::size_t text) noexcept;
    /// Rows that are checked already, in the block of format 9 that holds their list. They are no plants and stand in
    /// no block of their own. The caller has charged typed_bytes.
    [[nodiscard]] std::unique_ptr<const root_block> read(thing_list list, std::span<const std::string_view> rows) const;
    [[nodiscard]] static surface_patch read_patch(std::string_view row);
    /// Rows of plants that are checked already, for each layer that they name. The layers come without their rules.
    struct plant_rows {
        std::int64_t layer;
        std::unique_ptr<const root_block> block;
    };
    [[nodiscard]] std::vector<plant_rows> read_plants(thing_list list, std::span<const std::string_view> rows) const;
    /// What these rows take in the types of format 9.
    [[nodiscard]] std::uint64_t plant_bytes(std::span<const std::string_view> rows) const;

    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;

  private:
    struct layer_text {
        std::int64_t number;
        std::string text;
        /// Where the list of its rules stands in the text.
        std::size_t rules;
        std::size_t rules_size;
        std::string_view owner_supports;
    };
    /// What stands around the rows of one list in the block of format 9 that holds them.
    struct envelope {
        std::string before;
        std::string after;
    };

    [[nodiscard]] envelope envelope_of(thing_list list, std::string_view first) const;
    [[nodiscard]] envelope around_plants(thing_list list, const layer_text& layer, bool with_rules) const;
    /// What building the text of a block takes.
    [[nodiscard]] std::uint64_t block_room(thing_list list, std::span<const std::string_view> rows) const;
    /// The text of the block, or nothing when the map has no version for it.
    [[nodiscard]] std::string block_text(thing_list list, std::span<const std::string_view> rows) const;
    [[nodiscard]] bool same(thing_list list, std::span<const std::string_view> rows, folder_budget& budget) const;

    std::string prefabs_;
    std::string intent_;
    std::string foliage_;
    std::vector<layer_text> layers_;
};

} // namespace khaoz::worlddata::map
