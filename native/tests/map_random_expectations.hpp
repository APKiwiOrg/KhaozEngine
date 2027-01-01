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
    "f8849f615c2ee2158c3a1b2ad021c95292556268bd6a70f63af040375c98a5a9",
    "b314461130e060271342bcc9cf1d8bc4d2a09ed7de3feba4bb5d8b9c70c4c6e9",
};

} // namespace map_random
