#pragma once

#include "exact_affine.hpp"
#include "membership_byte_request.hpp"
#include "membership_coordinates.hpp"

#include <cstddef>
#include <cstdint>
#include <memory_resource>
#include <span>

namespace khaoz::worlddata::map {

enum class ring_fault : std::uint8_t { none, zero_area, self_intersects, pair_capacity, byte_capacity };

/// The pair checks of one domain. Every ring charges them in the order of the released sweep.
struct ring_pair_budget {
    static constexpr std::size_t maximum = 16'777'216;

    std::size_t limit = maximum;
    std::size_t charged = 0;

    [[nodiscard]] bool charge() noexcept { return ++charged <= limit; }
};

struct ring_charge_callback {
    void* state;
    bool (*invoke)(void*);

    [[nodiscard]] bool charge() const { return invoke(state); }
};

/// An edge of no length or a turn straight back over the edge before it.
[[nodiscard]] bool ring_corner_folds(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c) noexcept;
[[nodiscard]] bool ring_edges_meet(const fp::FpScope& scope, exact_xz a, exact_xz b, exact_xz c, exact_xz d) noexcept;
[[nodiscard]] membership_rect ring_edge_box(exact_xz a, exact_xz b) noexcept;

/// The first fault of a ring of at least three vertices. A ring of four stays within the call's own storage.
[[nodiscard]] ring_fault check_ring(const fp::FpScope& scope, std::span<const exact_xz> ring, ring_pair_budget& pairs,
                                    std::pmr::memory_resource& scratch, std::size_t bytes = 0,
                                    membership_byte_refusal* refusal = nullptr);
/// The same answer without memory and without the pair budget, for a ring whose preflight kept within that budget.
[[nodiscard]] ring_fault check_admitted_ring(const fp::FpScope& scope, std::span<const exact_xz> ring);

[[nodiscard]] ring_fault check_ring(const fp::FpScope& scope, std::span<const exact_xz> ring,
                                    ring_charge_callback pairs, std::pmr::memory_resource& scratch,
                                    std::size_t bytes = 0, membership_byte_refusal* refusal = nullptr);

} // namespace khaoz::worlddata::map
