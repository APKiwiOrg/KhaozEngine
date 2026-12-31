#pragma once

#include "nav_route_fixture.hpp"
#include "nav_world_judge.hpp"

#include <map>

namespace nav_test {

[[nodiscard]] khaoz_nav_square_body described(const nav::body_identity& body);
/// Every block of one square, read from its file through the C interface.
[[nodiscard]] khaoz_worldstore_token read_blocks(const cut_pieces& pieces, nav::block_place square);

/// A path world with every block of some pieces, made and asked through the C interface alone.
class world_token {
  public:
    explicit world_token(const cut_pieces& pieces);
    world_token(const world_token&) = delete;
    world_token& operator=(const world_token&) = delete;
    ~world_token();

    [[nodiscard]] khaoz_worldstore_token value() const noexcept { return world_; }
    /// The view without some areas, made when it is asked for the first time.
    [[nodiscard]] khaoz_worldstore_token view(uint32_t areas);

  private:
    khaoz_worldstore_token world_{};
    std::map<uint32_t, khaoz_worldstore_token> views_;
};

/// A question for the batch call. The cells of a goal lie beside it.
struct asked_route {
    nav::search_request request;
    uint32_t areas{};
    bool straighten{true};
    uint32_t quota{};
};

struct answered_route {
    khaoz_nav_answer answer{};
    std::vector<khaoz_nav_waypoint> route;
    std::vector<khaoz_nav_waypoint_stand> stands;
};

/// How a whole answer over the blocks differs from that over the map.
struct whole_difference {
    bool answer{}, expanded{}, certified{};
    bool tied{};
};

/// Asks a whole map and its blocks the same questions in the same calls, on one search for both.
class answer_judge {
  public:
    /// The token is that of the map, which has to outlive the judge.
    answer_judge(khaoz_worldstore_token token, const whole_map& map, const cut_pieces& pieces);

    [[nodiscard]] whole_difference compare(const asked_route& asked);
    /// How many of the segments get another answer.
    [[nodiscard]] std::size_t compare(std::span<const khaoz_nav_segment> segments, uint32_t areas, uint32_t rule);
    /// How many of the points get another start or admission. Points between two stands are not judged but counted.
    [[nodiscard]] std::size_t compare_starts(std::span<const khaoz_nav_vector> feet, uint32_t areas, std::size_t& tied);
    [[nodiscard]] const answered_route& whole() const noexcept { return whole_; }
    [[nodiscard]] const answered_route& blocks() const noexcept { return blocks_; }
    [[nodiscard]] const nav::map& map() const noexcept { return cells_.map(); }
    [[nodiscard]] std::size_t allowed_segments() const noexcept { return allowed_; }

  private:
    [[nodiscard]] khaoz_worldstore_token map_view(uint32_t areas);
    void ask(const asked_route& asked);
    [[nodiscard]] bool same_answer() const;

    khaoz_worldstore_token token_;
    std::map<uint32_t, token> map_views_;
    world_judge cells_;
    world_token world_;
    search_token search_;
    answered_route whole_, blocks_;
    std::size_t allowed_{};
};

} // namespace nav_test
