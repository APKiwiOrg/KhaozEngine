#include "nav_answer_judge.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <utility>

namespace nav_test {

khaoz_nav_square_body described(const nav::body_identity& body) {
    khaoz_nav_square_body result{body.numbers, {}};
    std::ranges::copy(body.source, result.source);
    return result;
}

namespace {

khaoz_nav_goal described(const nav::search_goal& goal, uint32_t first) {
    return {goal.anchor,
            goal.extent,
            goal.target,
            goal.target_radius,
            goal.half_extents,
            goal.target_half_height,
            goal.yaw_cosine,
            goal.yaw_sine,
            goal.range,
            goal.body_radius,
            goal.body_half_height,
            first,
            static_cast<uint32_t>(goal.cells.size()),
            static_cast<uint8_t>(goal.kind),
            {}};
}

} // namespace

khaoz_worldstore_token read_blocks(const cut_pieces& pieces, nav::block_place square) {
    const auto identity = identity_of(pieces);
    std::vector<khaoz_nav_square_body> bodies(identity.bodies.size());
    std::ranges::transform(identity.bodies, bodies.begin(), [](const auto& body) { return described(body); });
    const auto& [cell_size, origin_x, origin_z, edge] = identity.frame;
    khaoz_nav_square_expected expected{};
    expected.byte_size = sizeof(expected);
    expected.abi_version = khaoz_native_abi_version();
    expected.bodies = bodies.data();
    expected.body_count = static_cast<uint32_t>(bodies.size());
    expected.square_x = square.x;
    expected.square_z = square.z;
    expected.rules = identity.rules;
    expected.cell_size = cell_size;
    expected.origin_x = origin_x;
    expected.origin_z = origin_z;
    expected.edge = {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
    const auto& file = pieces.files.at(square);
    std::vector<uint8_t> bytes(file.size());
    std::ranges::transform(file, bytes.begin(), [](std::byte byte) { return std::to_integer<uint8_t>(byte); });
    khaoz_worldstore_token blocks = 0;
    khaoz_nav_refusal refusal{};
    REQUIRE(khaoz_nav_square_read(bytes.data(), bytes.size(), &expected, 0xffff, &blocks, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    return blocks;
}

world_token::world_token(const cut_pieces& pieces) {
    const auto identity = identity_of(pieces);
    std::vector<khaoz_nav_square_body> bodies(identity.bodies.size());
    std::ranges::transform(identity.bodies, bodies.begin(), [](const auto& body) { return described(body); });
    const auto& [cell_size, origin_x, origin_z, edge] = identity.frame;
    std::vector<khaoz_nav_world_square> squares;
    std::vector<khaoz_worldstore_token> blocks;
    for (const auto& [place, file] : pieces.files) {
        squares.push_back({place.x, place.z});
        blocks.push_back(read_blocks(pieces, place));
    }
    khaoz_nav_world_desc desc{};
    khaoz_nav_refusal refusal{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.bodies = bodies.data();
    desc.squares = squares.data();
    desc.blocks = blocks.data();
    desc.body_count = static_cast<uint32_t>(bodies.size());
    desc.square_count = static_cast<uint32_t>(squares.size());
    desc.block_count = static_cast<uint32_t>(blocks.size());
    desc.rules = identity.rules;
    desc.cell_size = cell_size;
    desc.origin_x = origin_x;
    desc.origin_z = origin_z;
    desc.edge = {edge.min_x, edge.min_z, edge.max_x, edge.max_z};
    REQUIRE(khaoz_nav_world_create(&desc, &world_, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    for (const auto held : blocks)
        REQUIRE(khaoz_nav_blocks_release(held) == KHAOZ_OK);
}

world_token::~world_token() {
    for (const auto& [areas, view] : views_)
        static_cast<void>(khaoz_nav_world_release(view));
    static_cast<void>(khaoz_nav_world_release(world_));
}

khaoz_worldstore_token world_token::view(uint32_t areas) {
    if (areas == 0)
        return world_;
    auto& view = views_[areas];
    if (view == 0)
        REQUIRE(khaoz_nav_world_view(world_, 0, areas, &view) == KHAOZ_OK);
    return view;
}

answer_judge::answer_judge(khaoz_worldstore_token token, const whole_map& map, const cut_pieces& pieces)
    : token_(token), cells_(map, load(pieces)), world_(pieces) {}

khaoz_worldstore_token answer_judge::map_view(uint32_t areas) {
    if (areas == 0)
        return token_;
    auto& view = map_views_[areas];
    if (view.value == 0)
        REQUIRE(khaoz_nav_map_exclude(token_, areas, &view.value) == KHAOZ_OK);
    return view.value;
}

void answer_judge::ask(const asked_route& asked) {
    const auto& request = asked.request;
    const auto chosen = request.goal.cells;
    std::vector<khaoz_nav_cell> cells;
    for (const auto cell : chosen)
        cells.push_back({cell.layer, cell.x, cell.z, {}});
    for (const auto cell : chosen) {
        const auto [rank, x, z] = cells_.in_world(cell);
        cells.push_back({rank, x, z, {}});
    }
    khaoz_nav_question question{};
    question.search = search_.value;
    question.start = request.start;
    question.radius = static_cast<float>(map().body.radius);
    question.cell_limit = request.cell_limit;
    question.work_limit = asked.quota;
    question.walk_only = static_cast<uint8_t>(request.walk_only);
    question.straighten = static_cast<uint8_t>(asked.straighten);
    std::array questions{question, question};
    questions[0].view = map_view(asked.areas);
    questions[0].goal = described(request.goal, 0);
    questions[1].view = world_.view(asked.areas);
    questions[1].goal = described(request.goal, static_cast<uint32_t>(chosen.size()));

    std::array answered{&whole_, &blocks_};
    constexpr uint32_t room = 8192;
    std::vector<khaoz_nav_waypoint> waypoints(room);
    std::vector<khaoz_nav_waypoint_stand> stands(room);
    std::array<khaoz_nav_answer, 2> answers{};
    const auto run = [&](uint32_t first, uint32_t count) {
        auto batch = batch_of(questions.data() + first, answers.data() + first, count, waypoints.data(), room);
        batch.cells = cells.data();
        batch.cell_count = static_cast<uint32_t>(cells.size());
        REQUIRE(khaoz_nav_find_paths_on_stands(&batch, stands.data()) == KHAOZ_OK);
        for (uint32_t i = first; i < first + count; ++i) {
            const auto& answer = answers[i];
            const auto begin = static_cast<std::ptrdiff_t>(answer.first_waypoint);
            const auto end = begin + (answer.state == KHAOZ_NAV_STATE_READY ? answer.waypoint_count : 0);
            *answered[i] = {answer,
                            {waypoints.begin() + begin, waypoints.begin() + end},
                            {stands.begin() + begin, stands.begin() + end}};
        }
    };
    if (asked.quota == 0) {
        run(0, 2);
        return;
    }
    for (uint32_t i = 0; i < 2; ++i) {
        run(i, 1);
        questions[i].resume = 1;
        while (answers[i].state == KHAOZ_NAV_STATE_WORK_LIMIT)
            run(i, 1);
    }
}

bool answer_judge::same_answer() const {
    const auto& a = whole_.answer;
    const auto& b = blocks_.answer;
    if (a.state != b.state || a.reason != b.reason || a.status != b.status ||
        std::bit_cast<uint64_t>(a.price) != std::bit_cast<uint64_t>(b.price) ||
        a.raw_waypoint_count != b.raw_waypoint_count || a.straightened != b.straightened ||
        a.waypoint_count != b.waypoint_count)
        return false;
    for (std::size_t i = 0; i < whole_.route.size(); ++i) {
        const auto& one = whole_.route[i];
        const auto& other = blocks_.route[i];
        const auto& at = whole_.stands[i];
        const auto& stand = blocks_.stands[i];
        const auto expected = cells_.in_world({one.layer, at.stand.x, at.stand.z});
        if (!same_bits(one.x, other.x) || !same_bits(one.z, other.z) || one.kind != other.kind ||
            other.layer != expected.layer || stand.stand.rank != static_cast<uint32_t>(expected.layer) ||
            stand.stand.x != expected.x || stand.stand.z != expected.z || stand.new_level != at.new_level ||
            at.stand.rank != KHAOZ_NAV_NO_RANK)
            return false;
    }
    return true;
}

whole_difference answer_judge::compare(const asked_route& asked) {
    ask(asked);
    whole_difference result;
    if (!same_answer()) {
        auto lower = asked;
        const bool start = cells_.settle(lower.request.start);
        const bool goal = asked.request.goal.kind == nav::goal_kind::point && cells_.settle(lower.request.goal.anchor);
        result.tied = start || goal;
        if (result.tied)
            ask(lower);
        result.answer = !same_answer();
    }
    result.expanded = whole_.answer.expanded_cells != blocks_.answer.expanded_cells;
    result.certified = whole_.answer.certified != blocks_.answer.certified;
    return result;
}

std::size_t answer_judge::compare(std::span<const khaoz_nav_segment> segments, uint32_t areas, uint32_t rule) {
    const auto count = static_cast<uint32_t>(segments.size());
    std::vector<uint8_t> whole(count, 7), blocks(count, 8);
    REQUIRE(khaoz_nav_check_segments(map_view(areas), rule, segments.data(), count, whole.data()) == KHAOZ_OK);
    REQUIRE(khaoz_nav_check_segments(world_.view(areas), rule, segments.data(), count, blocks.data()) == KHAOZ_OK);
    std::size_t differing = 0;
    for (uint32_t i = 0; i < count; ++i) {
        allowed_ += whole[i];
        if (whole[i] == blocks[i])
            continue;
        // An end between two stands belongs to the lower one here and to the layer with the smaller number there.
        auto lower = segments[i];
        const bool from = cells_.settle(lower.from);
        const bool to = cells_.settle(lower.to);
        if (from || to) {
            REQUIRE(khaoz_nav_check_segments(map_view(areas), rule, &lower, 1, &whole[i]) == KHAOZ_OK);
            REQUIRE(khaoz_nav_check_segments(world_.view(areas), rule, &lower, 1, &blocks[i]) == KHAOZ_OK);
        }
        differing += static_cast<std::size_t>(whole[i] != blocks[i]);
    }
    return differing;
}

std::size_t answer_judge::compare_starts(std::span<const khaoz_nav_vector> feet, uint32_t areas, std::size_t& tied) {
    const auto count = static_cast<uint32_t>(feet.size());
    std::vector<khaoz_nav_cell> whole(count), blocks(count);
    std::vector<uint8_t> stands(count, 7), stands_there(count, 8);
    REQUIRE(khaoz_nav_find_starts(map_view(areas), feet.data(), count, 0.0F, 0.0F, whole.data(), stands.data()) ==
            KHAOZ_OK);
    REQUIRE(khaoz_nav_find_starts(world_.view(areas), feet.data(), count, 0.0F, 0.0F, blocks.data(),
                                  stands_there.data()) == KHAOZ_OK);
    std::size_t differing = 0;
    for (uint32_t i = 0; i < count; ++i) {
        const auto& at = whole[i];
        const auto expected = at.layer < 0 ? nav::node{-1, -1, -1} : cells_.in_world({at.layer, at.x, at.z});
        const auto& found = blocks[i];
        if (expected == nav::node{found.layer, found.x, found.z} && same_bits(at.feet.x, found.feet.x) &&
            same_bits(at.feet.y, found.feet.y) && same_bits(at.feet.z, found.feet.z) && stands[i] == stands_there[i])
            continue;
        auto lower = feet[i];
        if (cells_.settle(lower))
            ++tied;
        else
            ++differing;
    }
    return differing;
}

} // namespace nav_test
