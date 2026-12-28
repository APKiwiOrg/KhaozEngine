#pragma once

#include "limits.hpp"
#include "refusal.hpp"
#include "work.hpp"

#include <cstddef>
#include <cstdint>
#include <limits>
#include <vector>

namespace khaoz::render::gltf {

// The vertices that all meshes of one geometry call keep.
class weld_budget {
  public:
    void add_vertex() {
        require_within(limits::welded_vertices, vertices_ + 1, {});
        ++vertices_;
    }

  private:
    std::uint64_t vertices_ = 0;
};

class weld_slots {
  public:
    weld_slots(work_count& work, weld_budget& budget) : work_(work), budget_(budget) {}

    template <class Equal>
    [[nodiscard]] std::uint32_t resolve(std::uint32_t hash, std::uint32_t next, const Equal& equal) {
        if (slots_.empty())
            grow();
        auto* cell = &locate(slots_, hash, equal);
        if (cell->index != empty)
            return cell->index;

        budget_.add_vertex();
        if (next >= slots_.size() / 2) {
            grow();
            cell = &locate(slots_, hash, no_match);
        }
        *cell = {hash, next};
        return next;
    }

  private:
    static constexpr auto empty = std::numeric_limits<std::uint32_t>::max();
    static constexpr auto no_match = [](std::uint32_t) noexcept { return false; };

    struct slot {
        std::uint32_t hash = 0;
        std::uint32_t index = empty;
    };

    template <class Equal> slot& locate(std::vector<slot>& table, std::uint32_t hash, const Equal& equal) {
        const std::size_t mask = table.size() - 1;
        std::size_t bucket = hash & mask;
        for (std::uint64_t probes = 1;; ++probes) {
            require_within(limits::weld_probes, probes, {});
            work_.probe_weld();
            auto& cell = table[bucket];
            if (cell.index == empty || (cell.hash == hash && equal(cell.index)))
                return cell;
            bucket = (bucket + 1) & mask;
        }
    }

    void grow() {
        std::vector<slot> larger(slots_.empty() ? 8 : slots_.size() * 2);
        for (const auto& cell : slots_)
            if (cell.index != empty)
                locate(larger, cell.hash, no_match) = cell;
        slots_.swap(larger);
    }

    std::vector<slot> slots_;
    work_count& work_;
    weld_budget& budget_;
};

} // namespace khaoz::render::gltf
