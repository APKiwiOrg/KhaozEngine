#pragma once

#include "accessor_layout.hpp"
#include "work.hpp"

#include <cstdint>
#include <map>
#include <optional>
#include <span>
#include <utility>
#include <vector>

// Each accessor is read once and what its users need is kept, so that any number of users of one large accessor
// costs one pass over it.
namespace khaoz::render::gltf {

// The first element that fails each rule, and the extremes. Which of them apply depends on who uses the accessor.
struct accessor_facts {
    std::optional<std::uint32_t> not_finite;
    std::optional<std::uint32_t> not_unit;         // the first three components of a VEC3 or VEC4
    std::optional<std::uint32_t> bad_sign;         // a fourth component that is neither 1 nor -1
    std::optional<std::uint32_t> negative;         // a component below zero
    std::optional<std::uint32_t> bad_weights;      // a VEC4 of the base data, which is what the loader of today sums
    std::optional<std::uint32_t> bad_matrix;       // a MAT4 of the base data that is not affine and invertible
    std::optional<std::uint32_t> restart;          // an integer scalar equal to the largest value of its type
    std::optional<std::uint32_t> outside_declared; // of the base data, against min and max
    float largest = 0;                             // over every component
    std::uint32_t largest_integer = 0;             // over every component of an integer type
};

class accessor_scans {
  public:
    // The accessors, their rows and the count must outlive the scans.
    accessor_scans(std::span<const checked_accessor> accessors, std::span<const accessor_row> rows, work_count& work);

    [[nodiscard]] const accessor_facts& facts(accessor_index accessor);
    // For the accessors of values that a build hands out. The format forbids NaN and infinity in them.
    void require_finite(accessor_index accessor);
    // The first element whose eight weights of both accessors do not sum to one. Checked once for each pair.
    [[nodiscard]] std::optional<std::uint32_t> bad_weight_pair(accessor_index first, accessor_index second);
    // The first index at or past the bound in the triangles that the mode draws, in drawing order.
    [[nodiscard]] std::optional<std::uint32_t> drawn_index_past(std::uint32_t mode, accessor_index accessor,
                                                                std::uint32_t bound);

  private:
    std::span<const checked_accessor> accessors_;
    std::span<const accessor_row> rows_;
    work_count& work_;
    std::vector<std::optional<accessor_facts>> facts_;
    std::map<std::pair<std::uint32_t, std::uint32_t>, std::optional<std::uint32_t>> pairs_;
    std::map<std::pair<std::uint32_t, std::uint32_t>, std::uint32_t> largest_drawn_;
};

} // namespace khaoz::render::gltf
