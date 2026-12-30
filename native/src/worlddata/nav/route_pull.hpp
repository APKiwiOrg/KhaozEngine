#pragma once

#include "search_workspace.hpp"
#include "sight_line.hpp"

namespace khaoz::worlddata::nav {

enum class pull_operation : uint8_t { run, line, cell, done };

/// Pulls the route of a point question tight on a plain map, one operation at a time. Within a run of walked cells
/// each waypoint is the farthest cell in sight of the one before it. A link ends a run and its landing always stays.
class route_pull {
  public:
    /// The chain holds every cell from the start on. The goal takes the last waypoint when the search reached it.
    void begin(const map& owner, float radius, std::span<const raw_waypoint> chain, std::optional<ground_point> goal,
               std::vector<raw_waypoint>& out);
    [[nodiscard]] pull_operation next() const noexcept { return next_; }
    /// Whether a cell of the chain has lost its waypoint.
    [[nodiscard]] bool shortened() const noexcept { return shortened_; }
    /// Takes one operation, or up to that many cells of a run or a line. Returns how many it took.
    uint64_t step(uint64_t cells);

  private:
    [[nodiscard]] ground_point at(std::size_t index) const noexcept { return {chain_[index].x, chain_[index].z}; }
    [[nodiscard]] uint64_t extend_run(uint64_t cells);
    void open_run();
    void select_line();
    void start_line();
    void judge_line();
    void keep(std::size_t index);
    void end_at_goal();

    const map* map_{};
    float radius_{};
    std::span<const raw_waypoint> chain_;
    std::optional<ground_point> goal_;
    std::vector<raw_waypoint>* out_{};
    std::optional<sight_line> line_;
    std::size_t run_start_{}, run_end_{}, anchor_{}, candidate_{};
    pull_operation next_{pull_operation::done};
    bool shortened_{};
};

} // namespace khaoz::worlddata::nav
