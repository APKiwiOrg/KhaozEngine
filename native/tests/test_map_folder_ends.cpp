#include "map_window_comparison.hpp"

#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/placement_cell_scene.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <limits>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// The questions for which a source can have to read.
enum class question : std::uint8_t {
    row,
    owner,
    patch,
    patches_of,
    surface,
    record,
    pose,
    storey,
    is_global,
    touching,
    roofs_of,
    map_roofs
};
constexpr std::size_t question_kinds = 12;
constexpr std::string_view lost_file = "pieces/s_7_7.things.jsonl";

/// Format 9 as a source that finds a file damaged when somebody asks one of these questions for the nth time.
class scene_that_ends final : public scene_on_ground {
  public:
    explicit scene_that_ends(const both_formats& map) : scene_on_ground(map.nine, map.nine->ground()) {}

    void end_at(question kind, std::size_t nth) const {
        asked_ = {};
        end_.reset();
        kind_ = kind;
        nth_ = nth;
    }
    void never_end() const { end_at(question::row, std::numeric_limits<std::size_t>::max()); }
    [[nodiscard]] std::size_t asked(question kind) const { return asked_.at(static_cast<std::size_t>(kind)); }
    [[nodiscard]] const scene_refused* ended() const noexcept override { return end_ ? &*end_ : nullptr; }

    const scene_resource* row(scene_dependency_key key) const override {
        ask(question::row);
        return scene_on_ground::row(key);
    }
    const scene_owner* owner(std::string_view id) const override {
        ask(question::owner);
        return scene_on_ground::owner(id);
    }
    std::optional<scene_patch> patch(std::string_view id) const override {
        ask(question::patch);
        return scene_on_ground::patch(id);
    }
    std::vector<patch_key_view> patches_of(std::string_view surface) const override {
        ask(question::patches_of);
        return scene_on_ground::patches_of(surface);
    }
    const map_surface* surface(std::string_view id) const override {
        ask(question::surface);
        return scene_on_ground::surface(id);
    }
    std::optional<patch_key_view> record(std::string_view id) const override {
        ask(question::record);
        return scene_on_ground::record(id);
    }
    const standalone_transform* pose(scene_dependency_key key) const override {
        ask(question::pose);
        return scene_on_ground::pose(key);
    }
    const prefab_storey* storey(std::string_view id) const override {
        ask(question::storey);
        return scene_on_ground::storey(id);
    }
    bool is_global(scene_dependency_key key) const override {
        ask(question::is_global);
        return scene_on_ground::is_global(key);
    }
    std::vector<scene_dependency_key> touching(scene_box box, scene_channels channels, scene_row_filter filter,
                                               std::size_t maximum, std::uint64_t& visits) const override {
        ask(question::touching);
        return scene_on_ground::touching(box, channels, filter, maximum, visits);
    }
    std::span<const prefab_reference* const> roofs_of(scene_dependency_key key) const override {
        ask(question::roofs_of);
        return scene_on_ground::roofs_of(key);
    }
    const scene_roofs& map_roofs() const override {
        ask(question::map_roofs);
        return scene_on_ground::map_roofs();
    }

  private:
    void ask(question kind) const {
        auto& count = asked_.at(static_cast<std::size_t>(kind));
        if (kind == kind_ && count == nth_)
            end_ = scene_refused{scene_status::corrupt, refusal(refusal_reason::storage_read_changed).path(lost_file)};
        ++count;
        if (end_)
            throw scene_refused(*end_);
    }

    mutable std::array<std::size_t, question_kinds> asked_{};
    mutable std::optional<scene_refused> end_;
    mutable question kind_ = question::row;
    mutable std::size_t nth_ = std::numeric_limits<std::size_t>::max();
};

/// Lets each kind of question end the work at its first time, in the middle and at its last time. Gives how many
/// kinds the work asks.
template <typename Work, typename Check>
std::size_t end_everywhere(const scene_that_ends& scene, const Work& work, const Check& ended) {
    scene.never_end();
    work();
    std::array<std::size_t, question_kinds> asked{};
    for (std::size_t kind = 0; kind < question_kinds; ++kind)
        asked.at(kind) = scene.asked(static_cast<question>(kind));
    for (std::size_t kind = 0; kind < question_kinds; ++kind) {
        const auto times = asked.at(kind);
        for (const auto nth : {std::size_t{0}, times / 2, times - 1}) {
            if (times == 0)
                break;
            CAPTURE(kind);
            CAPTURE(nth);
            scene.end_at(static_cast<question>(kind), nth);
            ended(work());
        }
    }
    return static_cast<std::size_t>(std::ranges::count_if(asked, [](std::size_t times) { return times != 0; }));
}

void check_end(const scene_acquisition_result& answer) {
    CHECK_FALSE(answer.scene);
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::corrupt));
    REQUIRE(answer.detail);
    CHECK(filled(answer.detail).path().view() == lost_file);
}

} // namespace

TEST_SUITE_BEGIN("map_folder_ends");

TEST_CASE("every question of a scene can end its window with the reason of the source") {
    // A call that may not throw would stop the program, so this comes before anything is asked.
    REQUIRE_FALSE(noexcept(merge_scene_owners(std::shared_ptr<const scene_source>(), {})));
    const both_formats map("yard");
    const auto scene = std::make_shared<const scene_that_ends>(map);
    const auto scope = scope_of({-8, -8, 48, 48}, all_but_plants);
    const auto kinds = end_everywhere(*scene, [&] { return acquire_scene(*map.map, scene, scope, {}); }, check_end);
    CHECK(kinds >= 9);

    scene->never_end();
    const auto window = acquire_scene(*map.map, scene, scope, {});
    REQUIRE(window.scene);
    for (const int cohort : {0, 1}) {
        CAPTURE(cohort);
        const placement_cell_key key{"props", 0, 0, 0, cohort};
        CHECK(end_everywhere(
                  *scene, [&] { return acquire_placement_cell(*map.map, *window.scene, key).acquired; }, check_end) >
              0);
    }
}

TEST_CASE("a window gives the same, whatever its source has read before") {
    for (const std::string_view name : {"yard", "wing", "fence", "cave", "shore"}) {
        CAPTURE(name);
        const both_formats map(name);
        for (const auto& box :
             {ground_box{-8, -8, 16, 12}, ground_box{18, -26, 30, -18}, ground_box{40, -50, 44, -46}}) {
            CAPTURE(box.min_x);
            const auto scope = scope_of(box, all_but_plants);
            const auto given = [&](const std::shared_ptr<const folder_scene_source>& source) {
                const auto answer = acquire_scene(scene_manifest{}, source, scope, {});
                return answer.scene ? product_of(scene_manifest{}, source, scope, *answer.scene)
                                    : "status " + std::to_string(static_cast<int>(answer.status));
            };
            const auto warm = map.ten();
            static_cast<void>(discover_scene(scene_manifest{}, warm, scope_of({-200, -200, 200, 200}, all_but_plants)));
            CHECK(difference(given(map.ten()), given(warm)) == "");
        }
    }
}

TEST_CASE("a window without a source is refused and nothing else") {
    const auto answer = acquire_scene(scene_manifest{}, nullptr, scope_of({0, 0, 1, 1}), {});
    CHECK_FALSE(answer.scene);
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::invalid));
    REQUIRE(answer.detail);
    CHECK(static_cast<int>(filled(answer.detail).reason) == static_cast<int>(refusal_reason::value_outside_range));
}

TEST_CASE("the roofs of a window can be the first to need a file or the last room of its limit") {
    REQUIRE_FALSE(noexcept(merge_scene_owners(std::shared_ptr<const scene_source>(), {})));
    // The name of an object that is gone is looked up only when somebody asks which objects are roofs.
    const auto yard = with_outlines_at_home(canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")));
    const auto text = with_rows(yard, {"roofs", R"({"scope":"World","kind":"Placement","id":"canopy/roof"})"});
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("yard"));
    const auto scope = scope_of({41, -49, 42, -48});
    REQUIRE(acquire_scene(scene_manifest{}, map.ten(), scope, {}).scene);
    const auto found_first = [&](const std::shared_ptr<const scene_source>& source) {
        const auto demand = discover_scene(scene_manifest{}, source, scope, {}, {}, scene_merge_mode::defer);
        REQUIRE(static_cast<int>(demand.status) == static_cast<int>(scene_status::ready));
    };

    SUBCASE("a file that is missing") {
        const auto ten = map.ten();
        found_first(ten);
        REQUIRE(std::filesystem::remove(place.path / "pages" / "ids_0.jsonl"));
        const auto answer = acquire_scene(scene_manifest{}, ten, scope, {});
        CHECK_FALSE(answer.scene);
        CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::missing));
        REQUIRE(answer.detail);
        CHECK(filled(answer.detail).path().view() == "pages/ids_0.jsonl");
    }
    SUBCASE("the limit") {
        const auto loads = std::make_shared<folder_scene_loads>(map.folder, map.assets, plenty);
        const auto ten = std::make_shared<const folder_scene_source>(loads);
        found_first(ten);
        const budget_room taken(loads->budget(), loads->budget().left());
        const auto answer = acquire_scene(scene_manifest{}, ten, scope, {});
        CHECK_FALSE(answer.scene);
        CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::capacity_exceeded));
        REQUIRE(answer.capacity);
        CHECK(filled(answer.capacity).budget().view() == "MaxFolderBytes");
    }
}

TEST_SUITE_END();
