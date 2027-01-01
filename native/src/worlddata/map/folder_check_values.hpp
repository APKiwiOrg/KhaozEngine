#pragma once

#include "folder_check_facts.hpp"
#include "json_value.hpp"

#include <cstddef>
#include <functional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::check {

/// Reads the values of a map that have no typed record out of its JSON, by the type table. No writer has a part in it.
class json_values {
  public:
    json_values(const fp::FpScope& scope, const map_root& root, bool converted) noexcept
        : scope_(scope), root_(root), converted_(converted) {}

    /// A member of the map. One that the file leaves out or sets to null has the value that C# gives it.
    [[nodiscard]] fact_values member(std::string_view name) const;

    struct list_row {
        std::string name;
        fact_values values;
        /// Whether the member that is left out has a text.
        bool had_left_out = false;
    };
    struct row_list {
        std::string_view member;
        /// The member that names a row, and one that is not compared.
        std::string_view name;
        std::string_view left_out{};
    };
    /// The rows of a list in the order of the file.
    [[nodiscard]] std::vector<list_row> rows(const row_list& list) const;

  private:
    void add_value(fact_values& to, std::size_t value, const json_value& from) const;
    void add_members(fact_values& to, std::size_t type, const json_value& from, std::string_view left_out) const;
    void add_choice(fact_values& to, bool shape, const json_value& from) const;
    template <typename Number> void add_number(fact_values& to, const json_value& from) const;

    const fp::FpScope& scope_;
    const map_root& root_;
    /// A member that no type has is a fault in the new map, and format 9 leaves it out.
    bool converted_;
};

struct area_corner {
    double x;
    double z;
};
/// Gives the name of each area in the order of the file, with the corners of the box around it. A box of a disc has
/// its lower one alone.
void visit_areas(const fp::FpScope& scope, const map_root& root,
                 const std::function<void(std::string_view name, std::span<const area_corner> corners)>& visit);

} // namespace khaoz::worlddata::map::check
