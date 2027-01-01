#pragma once

#include "folder_check.hpp"
#include "folder_convert_memory.hpp"
#include "folder_name_pages.hpp"
#include "folder_pages.hpp"
#include "surface_pages.hpp"

#include <algorithm>
#include <bit>
#include <concepts>
#include <cstdint>
#include <initializer_list>
#include <map>
#include <memory_resource>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

struct complete_map_expansion;
struct map_expansion_input;
struct map_links;
class map_root;

namespace check {

class folder_places;

/// The values of one fact in bytes that no other list of values has.
class fact_values {
  public:
    fact_values& add(std::string_view text) {
        add(static_cast<std::int64_t>(text.size()));
        bytes_.append(text);
        return *this;
    }
    template <std::integral Number> fact_values& add(Number value) { return raw(static_cast<std::uint64_t>(value)); }
    fact_values& add(double value) { return raw(std::bit_cast<std::uint64_t>(value)); }
    fact_values& add(float value) { return raw(std::bit_cast<std::uint32_t>(value)); }
    template <typename Value> fact_values& add(const std::optional<Value>& value) {
        add(value.has_value());
        if (value)
            add(*value);
        return *this;
    }
    fact_values& add(patch_key_view key) { return add(key.surface_id).add(key.slot_x).add(key.slot_z); }
    fact_values& add(const short_digest& digest) {
        const void* bytes = digest.data();
        return add(std::string_view(static_cast<const char*>(bytes), digest.size()));
    }
    [[nodiscard]] short_digest digest() const;

  private:
    fact_values& raw(std::uint64_t value);

    std::string bytes_;
};

/// C# writes 0 for minus zero in the height and in the wade speed of water, and in no other number.
[[nodiscard]] constexpr float water_number(float value) noexcept { return value == 0.0F ? 0.0F : value; }

struct fact {
    check_kind kind;
    bool approved;
    /// The old map gives more than one answer under this name, and each of them is right.
    bool choice;
    short_digest digest;
    /// The id of the thing, then what else names the fact, with a line break before each part.
    std::string_view name;

    [[nodiscard]] std::string_view id() const { return name.substr(0, name.find('\n')); }
};

/// What one map holds and resolves to.
class fact_list {
  public:
    explicit fact_list(conversion::conversion_memory& memory) : names_(&memory), rows_(&memory) {}

    void add(check_kind kind, std::initializer_list<std::string_view> name, const fact_values& values,
             bool approved = false) {
        add({kind, approved, false, values.digest(), joined(name)});
    }
    void add_choice(check_kind kind, std::initializer_list<std::string_view> name, const fact_values& values) {
        add({kind, false, true, values.digest(), joined(name)});
    }
    void sort();
    [[nodiscard]] std::span<const fact> rows() const noexcept { return rows_; }

  private:
    void add(const fact& row) { rows_.push_back(row); }
    [[nodiscard]] std::string_view joined(std::initializer_list<std::string_view> name);

    std::pmr::monotonic_buffer_resource names_;
    std::pmr::vector<fact> rows_;
};

/// The outlines that format 9 may hold in another patch than format 10, by id. Only their anchor may differ.
struct outline_move {
    surface_page_key from;
    surface_page_key to;
};
using outline_moves = std::map<std::string, outline_move, std::less<>>;
[[nodiscard]] outline_moves moves_of(const map_expansion_input& input);

/// Which map the facts are read from. In the old one a moved outline is taken where the new one has to have it.
struct fact_side {
    const outline_moves& moves;
    bool converted;
};

/// Adds values whose order says nothing. Format 9 keeps the order of the file for them, and a save sorts them.
template <typename Rows, typename Describe>
void add_unordered(fact_values& values, const Rows& rows, const Describe& describe) {
    std::vector<short_digest> digests;
    digests.reserve(rows.size());
    for (const auto& row : rows)
        digests.push_back(describe(row).digest());
    std::ranges::sort(digests);
    values.add(digests.size());
    for (const auto& digest : digests)
        values.add(digest);
}

struct place_fact {
    place_kind kind;
    std::string_view id;
    std::string_view name;
    std::string_view role;
    std::optional<std::string_view> archetype;
    bool enabled;
    std::optional<place_entry::point> at;
    square_place square;
};
void add_place(fact_list& facts, const place_fact& place);
struct layer_fact {
    std::int64_t number;
    std::int64_t first_x;
    std::int64_t first_z;
};
void add_layer(fact_list& facts, std::string_view layer, const layer_fact& values);
void add_buckets(fact_list& facts, std::int32_t buckets);

/// The rows of a map as the types of format 9 write them.
void add_rows(fact_list& facts, const map_expansion_input& input, const fact_side& side, const fp::FpScope& scope);
/// The plant chunks of a map of format 9.
void add_old_rows(fact_list& facts, const map_expansion_input& input);
/// The square of every row of a map of format 9 by the table of the format, and the rows of the pages that list names,
/// numbers and places. It takes them from the types of format 9 and from the capture. The places get the squares of
/// the plant chunks.
void add_old_squares(fact_list& facts, const map_expansion_input& input, const map_links& links,
                     const outline_moves& moves, const fp::FpScope& scope, conversion::conversion_memory& memory,
                     folder_places& places);
/// Compares the digests in the transforms of a map of format 9 with what stands under their names.
[[nodiscard]] pin_count count_transform_pins(const map_expansion_input& input, folder_budget& budget);
/// Compares the digests of the model files that its attachments in use name.
[[nodiscard]] pin_count count_attachment_pins(const map_root& root, const verified_assets& models);
/// What the whole map resolves to: every effective object, where it stands, on what, and under which roof.
void add_products(fact_list& facts, const complete_map_expansion& expanded, const fact_side& side,
                  const fp::FpScope& scope);

} // namespace check

} // namespace khaoz::worlddata::map
