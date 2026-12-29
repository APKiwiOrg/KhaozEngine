#pragma once

#include "map.hpp"

#include <bitset>
#include <mutex>

namespace khaoz::worlddata::nav {

struct refusal_page {
    uint64_t mask{};
    refusal_page* next{};
    std::bitset<page_cells> cells;
    std::array<uint8_t, page_cells> exits{};
    std::vector<uint64_t> links;

    [[nodiscard]] bool refuses_link(std::size_t link_index) const noexcept;
};

class exclusion_cache {
  public:
    void prepare(const map& owner, uint32_t areas);

  private:
    struct plane {
        std::once_flag ready;
        std::vector<std::unique_ptr<refusal_page>> pages;
    };

    void prepare_plane(const map& owner, unsigned bit);
    std::array<plane, 33> planes_;
};

} // namespace khaoz::worlddata::nav
