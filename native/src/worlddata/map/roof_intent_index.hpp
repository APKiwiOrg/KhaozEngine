#pragma once

#include "roof_intent.hpp"

namespace khaoz::worlddata::map {

enum class membership_prepare_status : std::uint8_t;

/// Authored IDs, with the total room multiplicity of every spelling of a group ID.
class roof_intent_index {
  public:
    explicit roof_intent_index(roof_intent_view source);

    static constexpr auto missing = static_cast<std::size_t>(-1);
    [[nodiscard]] bool unique() const noexcept { return unique_; }
    [[nodiscard]] std::size_t roof(std::string_view id) const noexcept;
    [[nodiscard]] std::size_t group(std::string_view id) const noexcept;
    [[nodiscard]] std::uint64_t expanded_rooms(std::string_view id) const noexcept;
    [[nodiscard]] bool references_exist(const prefab_roof_link& link) const noexcept;
    [[nodiscard]] membership_prepare_status preflight() const noexcept;
    [[nodiscard]] static bool reserve_bytes(roof_intent_view source, std::size_t& bytes,
                                            membership_byte_refusal& refusal) noexcept;

  private:
    struct group_row {
        std::string_view id;
        std::size_t authored;
        std::uint64_t rooms;
    };

    [[nodiscard]] const group_row* find_group(std::string_view id) const noexcept;

    roof_intent_view source_;
    std::vector<std::size_t> roofs_;
    std::vector<group_row> groups_;
    bool unique_ = true;
};

} // namespace khaoz::worlddata::map
