#pragma once

#include "block_facts.hpp"

#include <exception>

namespace khaoz::worlddata::nav {

/// Where in a square or a map something was refused.
struct piece_position {
    uint32_t section{};
    uint32_t body{};
    int32_t x{}, z{}; ///< The column of the path world.
};

/// Carries the first refusal out of the reader or the writer of a square, never out of this folder.
struct piece_refused final : std::exception {
    piece_refused(uint32_t reason, piece_position at) noexcept : detail{reason, 1, at.section, at.body, at.x, at.z} {}
    [[nodiscard]] const char* what() const noexcept override { return "A piece of a path map was refused"; }
    khaoz_nav_refusal detail;
};

[[noreturn]] inline void refuse_piece(uint32_t reason, piece_position at) { throw piece_refused(reason, at); }

[[nodiscard]] inline bool low_piece_body(const khaoz_nav_body& body) noexcept { return body.height < body.step; }

} // namespace khaoz::worlddata::nav
