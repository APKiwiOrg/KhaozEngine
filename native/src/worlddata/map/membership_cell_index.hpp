#pragma once

#include "membership_byte_request.hpp"
#include "membership_coordinates.hpp"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct membership_cell_product;

class membership_cell_index {
  public:
    [[nodiscard]] bool build(std::span<const membership_cell_product> cells, std::size_t& bytes,
                             membership_byte_refusal* refusal = nullptr);
    [[nodiscard]] std::size_t find(const fp::FpScope& scope, const effective_surface& surface,
                                   std::span<const membership_cell_product> cells, exact_xz point) const noexcept;

  private:
    struct node {
        membership_rect bounds;
        std::size_t rank;
        std::size_t left;
        std::size_t right;
    };

    struct root {
        std::string_view surface;
        std::size_t index;
    };

    [[nodiscard]] std::size_t add(std::span<const membership_cell_product> cells, std::span<std::size_t> ranks);
    void visit(const fp::FpScope& scope, std::span<const membership_cell_product> cells, std::size_t index,
               exact_xz point, std::size_t& selected) const noexcept;

    std::vector<node> nodes_;
    std::vector<root> roots_;
};

} // namespace khaoz::worlddata::map
