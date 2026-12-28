#pragma once

#include "map_tile_content.hpp"
#include "typed_value.hpp"

namespace khaoz::worlddata::map {

class map_tile_reader {
  public:
    explicit map_tile_reader(value_reading& reading, bool root_checked = false) noexcept
        : reading_(reading), root_checked_(root_checked) {}

    void placements(const json_value& value);
    void spawns(const json_value& value);
    void player_spawns(const json_value& value);
    void sculpt(const json_value& value, bool exact_names);
    void finish_sculpt() const;

    map_tile_lists lists;

  private:
    template <typename Read> void fields(const json_value& object, Read read);
    template <typename Row, typename Read> void rows(const json_value& value, map_tile_rows<Row>& result, Read read);
    [[nodiscard]] map_tile_text text(const json_value& value);
    [[nodiscard]] map_tile_tags tags(const json_value& value);
    [[nodiscard]] float number(const json_value& value) const;
    [[nodiscard]] std::optional<float> optional_number(const json_value& value) const;
    [[nodiscard]] std::int32_t coordinate(const json_value& value) const;
    [[nodiscard]] bool boolean(const json_value& value) const;
    [[nodiscard]] std::optional<map_tile_binding> binding(const json_value& value);
    [[nodiscard]] bool entity_field(std::string_view name, const json_value& value, map_tile_entity& row);

    value_reading& reading_;
    bool root_checked_;
    std::optional<std::size_t> invalid_sculpt_;
    bool unreadable_sculpt_ = false;
};

} // namespace khaoz::worlddata::map
