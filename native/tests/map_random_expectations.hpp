#pragma once

#include "map_random_world.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace map_random {

inline constexpr std::string_view page_read_refusal = "AcquisitionIncomplete/MaxPageReads";

struct refused_edit_window {
    square place;
    std::string_view reason;

    bool operator==(const refused_edit_window&) const = default;
};

inline constexpr std::array annex_refusals{refused_edit_window{{0, -1}, page_read_refusal}};
inline constexpr std::array unpack_refusals{refused_edit_window{{0, -1}, page_read_refusal},
                                            refused_edit_window{{0, 0}, page_read_refusal}};

struct edit_refusal {
    std::uint64_t seed;
    std::size_t edit;
    std::span<const refused_edit_window> windows;
};

inline constexpr std::array accepted_edit_refusals{
    edit_refusal{47, 4, unpack_refusals}, edit_refusal{47, 6, annex_refusals}, edit_refusal{47, 7, annex_refusals},
    edit_refusal{47, 8, annex_refusals},  edit_refusal{47, 9, annex_refusals}, edit_refusal{47, 10, annex_refusals},
};

inline constexpr std::array<std::string_view, 4> document_hashes{
    "79276b7bf4dd6dd525d946fa5a01f0d4eb8f53d73638b8c55b7c3b80607bfb04",
    "570c4f13031def9f6877d9c122cbd767e7cbeb7ac84848e3c4a322429613730e",
    "d6af477e7873166cf8488925e1ec87afd458b45594feecc214425bd9d1e07618",
    "b79040e6741a89142382b0b0f403f8f98327a535ab8d4b88436943e6e6695347",
};

} // namespace map_random
