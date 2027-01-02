#include "map_overgrown_yard.hpp"
#include "map_window_comparison.hpp"

#include "worlddata/map/folder_refusal.hpp"
#include "worlddata/map/folder_scene_loads.hpp"
#include "worlddata/map/placement_cell_scene.hpp"
#include "worlddata/map/refusal_error.hpp"
#include "worlddata/map/scene_foliage_window.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <limits>
#include <memory>
#include <new>
#include <optional>
#include <set>
#include <span>
#include <sstream>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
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
    patches_in,
    surface,
    record,
    pose,
    storey,
    is_global,
    touching,
    roofs_of,
    map_roofs,
    chunk,
    layer,
    density_named,
    density_read,
    plant_floors,
    plant_owners,
    plant_seat,
    plant_rules
};
constexpr std::size_t question_kinds = 21;
constexpr std::string_view lost_file = "pieces/s_7_7.things.jsonl";

/// The two ends of a source that a question does not see coming: a damaged file and no memory.
scene_refused lost() { return {scene_status::corrupt, refusal(refusal_reason::storage_read_changed).path(lost_file)}; }
scene_refused starved() { return {scene_status::out_of_memory, refusal(refusal_reason::out_of_memory)}; }

/// The densities of another source, with a word before each question.
class watched_density final : public foliage::density_source {
  public:
    watched_density(const foliage::density_source* inner, std::function<void(question)> ask)
        : inner_(inner), ask_(std::move(ask)) {}

    [[nodiscard]] bool is_there() const noexcept { return inner_ != nullptr; }
    [[nodiscard]] const foliage::layer* find_layer(std::string_view id) const override {
        ask_(question::layer);
        return inner_->find_layer(id);
    }
    [[nodiscard]] std::optional<foliage::density_location> lookup(std::string_view id,
                                                                  foliage::coord key) const override {
        ask_(question::density_named);
        return inner_->lookup(id, key);
    }
    [[nodiscard]] foliage::density_read read(std::string_view id, foliage::coord key,
                                             std::uint64_t& file_reads) const override {
        ask_(question::density_read);
        return inner_->read(id, key, file_reads);
    }

  private:
    const foliage::density_source* inner_;
    std::function<void(question)> ask_;
};

/// What plants make room for in another source, with a word before each question.
class watched_plants final : public scene_plants {
  public:
    watched_plants(const scene_plants& inner, std::function<void(question)> ask)
        : inner_(inner), ask_(std::move(ask)) {}

    [[nodiscard]] foliage_floor_window floors_for(const khaoz::fp::FpScope& scope, const foliage::layer& layer,
                                                  foliage::coord chunk) const override {
        ask_(question::plant_floors);
        return inner_.floors_for(scope, layer, chunk);
    }
    [[nodiscard]] std::vector<scene_dependency_key> owners_for(const khaoz::fp::FpScope& scope,
                                                               const foliage::layer& layer, membership_rect rectangle,
                                                               const foliage_owner_queries* queries) const override {
        ask_(question::plant_owners);
        return inner_.owners_for(scope, layer, rectangle, queries);
    }
    [[nodiscard]] std::optional<space_scope> seat_for(const khaoz::fp::FpScope& scope, const foliage::layer& layer,
                                                      scene_dependency_key owner,
                                                      space_query_limits limits) const override {
        ask_(question::plant_seat);
        return inner_.seat_for(scope, layer, owner, limits);
    }
    [[nodiscard]] const foliage::layer* described(const foliage::layer& layer,
                                                  const foliage_owner_queries& queries) const override {
        ask_(question::plant_rules);
        return inner_.described(layer, queries);
    }
    [[nodiscard]] std::size_t placement_rows() const noexcept override { return inner_.placement_rows(); }
    [[nodiscard]] std::size_t max_layer_owner_rows() const noexcept override { return inner_.max_layer_owner_rows(); }
    [[nodiscard]] std::optional<std::size_t> mask_candidates(std::string_view layer,
                                                             foliage_bounds rectangle) const override {
        return inner_.mask_candidates(layer, rectangle);
    }
    [[nodiscard]] std::optional<std::size_t> placement_candidates(foliage_bounds rectangle) const override {
        return inner_.placement_candidates(rectangle);
    }

  private:
    const scene_plants& inner_;
    std::function<void(question)> ask_;
};

/// Format 9 as a source that comes to its end when somebody asks one of these questions for the nth time.
class scene_that_ends final : public scene_on_ground {
  public:
    scene_that_ends(const both_formats& map, scene_refused reason)
        : scene_on_ground(map.nine, map.nine->ground()), reason_(std::move(reason)),
          density_(map.nine->foliage_source(), [this](question kind) { ask(kind); }),
          plants_(map.nine->foliage_metadata(), [this](question kind) { ask(kind); }) {}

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
    std::vector<patch_key_view> patches_in(std::string_view surface,
                                           std::span<const surface_slot_rect> slots) const override {
        ask(question::patches_in);
        return scene_on_ground::patches_in(surface, slots);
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
    std::optional<scene_chunk> chunk(std::string_view id) const override {
        ask(question::chunk);
        return scene_on_ground::chunk(id);
    }
    const foliage::density_source* foliage_source() const noexcept override {
        return density_.is_there() ? &density_ : nullptr;
    }
    const scene_plants& foliage_metadata() const override { return plants_; }

  private:
    void ask(question kind) const {
        auto& count = asked_.at(static_cast<std::size_t>(kind));
        if (kind == kind_ && count == nth_)
            end_ = reason_;
        ++count;
        if (end_)
            throw scene_refused(*end_);
    }

    scene_refused reason_;
    watched_density density_;
    watched_plants plants_;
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

void check_lost(const scene_acquisition_result& answer) {
    CHECK_FALSE(answer.scene);
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::corrupt));
    REQUIRE(answer.detail);
    CHECK(filled(answer.detail).path().view() == lost_file);
}

void check_starved(const scene_acquisition_result& answer) {
    CHECK_FALSE(answer.scene);
    CHECK(static_cast<int>(answer.status) == static_cast<int>(scoped_scene_status::out_of_memory));
    REQUIRE(answer.detail);
    CHECK(static_cast<int>(filled(answer.detail).reason) == static_cast<int>(refusal_reason::out_of_memory));
}

std::string deck_at(std::string_view id, std::string_view x) {
    return std::string(R"({"id":")")
        .append(id)
        .append(R"(","kind":"deck","x":)")
        .append(x)
        .append(R"(,"z":100,"y":0,"yaw":0,"scale":1,"tags":[],"assetId":"deck"})");
}

} // namespace

TEST_SUITE_BEGIN("map_folder_ends");

TEST_CASE("every question of a scene can end its window with the reason of the source") {
    // A call that may not throw would stop the program, so this comes before anything is asked.
    REQUIRE_FALSE(noexcept(merge_scene_owners(std::shared_ptr<const scene_source>(), {})));
    const both_formats map("yard");
    const auto scope = scope_of({-8, -8, 48, 48}, scene_channels::all);
    struct end_of_source {
        scene_refused reason;
        void (*check)(const scene_acquisition_result&);
    };
    for (const auto& [reason, check] : {end_of_source{lost(), check_lost}, end_of_source{starved(), check_starved}}) {
        CAPTURE(static_cast<int>(reason.status));
        const auto scene = std::make_shared<const scene_that_ends>(map, reason);
        CHECK(end_everywhere(*scene, [&] { return acquire_scene(*map.map, scene, scope, {}); }, check) >= 12);

        scene->never_end();
        const auto window = acquire_scene(*map.map, scene, scope, {});
        REQUIRE(window.scene);
        for (const int cohort : {0, 1}) {
            CAPTURE(cohort);
            const placement_cell_key key{"props", 0, 0, 0, cohort};
            const auto cell = [&] { return acquire_placement_cell(*map.map, *window.scene, key).acquired; };
            CHECK(end_everywhere(*scene, cell, check) > 0);
        }
    }
}

TEST_CASE("every question about plants can end their plan with the reason of the source") {
    const map_trace::scratch_folder place;
    const both_formats map(overgrown_yard(), place.path, models_of("yard"));
    const auto scope = scope_of({-8, -8, 48, 48}, scene_channels::all);
    for (const auto& reason : {lost(), starved()}) {
        CAPTURE(static_cast<int>(reason.status));
        const auto scene = std::make_shared<const scene_that_ends>(map, reason);
        const auto kinds = end_everywhere(
            *scene, [&] { return plan_scene_foliage(*map.map, scene, scope); },
            [&](const scene_foliage_window_result& answer) {
                const auto* failed = std::get_if<scene_foliage_window_failure>(&answer);
                REQUIRE(failed != nullptr);
                CHECK(static_cast<int>(failed->status) == static_cast<int>(reason.status));
                REQUIRE(failed->detail);
                CHECK(whole_text(filled(failed->detail)) == whole_text(filled(reason.detail)));
            });
        CHECK(kinds >= 4);
        for (const auto kind :
             {question::plant_floors, question::plant_owners, question::plant_seat, question::plant_rules})
            CHECK(scene->asked(kind) > 0);
    }
}

TEST_CASE("a window gives the same, whatever its source has read before") {
    for (const std::string_view name : {"yard", "wing", "fence", "cave", "shore"}) {
        CAPTURE(name);
        const both_formats map(name);
        for (const auto& box :
             {ground_box{-8, -8, 16, 12}, ground_box{18, -26, 30, -18}, ground_box{40, -50, 44, -46}}) {
            CAPTURE(box.min_x);
            const auto scope = scope_of(box, scene_channels::all);
            const auto given = [&](const std::shared_ptr<const folder_scene_source>& source) {
                const auto answer = acquire_scene(scene_manifest{}, source, scope, {});
                return answer.scene
                           ? product_of(scene_manifest{}, source, scope, answer).lines
                           : std::vector<std::string>{"status " + std::to_string(static_cast<int>(answer.status))};
            };
            const auto warm = map.ten();
            static_cast<void>(
                discover_scene(scene_manifest{}, warm, scope_of({-200, -200, 200, 200}, scene_channels::all)));
            CHECK(difference(given(map.ten()), given(warm)) == "");
        }
    }
}

TEST_CASE("the first question to a map folder has the answer of the whole map") {
    const auto text_of = [](const scene_resource* row) {
        std::ostringstream text;
        if (row == nullptr)
            return std::string("nothing");
        text << std::hexfloat << name_of(row->key) << " of " << row->owner.value_or("nobody") << " in "
             << row->storage.x << ' ' << row->storage.z;
        if (const auto& box = row->bounds)
            text << " at " << box->min_x << ' ' << box->min_y << ' ' << box->min_z << ' ' << box->max_x << ' '
                 << box->max_y << ' ' << box->max_z;
        for (const auto named : row->dependencies)
            text << " needs " << name_of(named);
        return text.str();
    };
    const auto names_of_owner = [](const scene_owner* owner) {
        std::string text(owner != nullptr ? "an owner" : "nothing");
        if (owner == nullptr)
            return text;
        for (const auto key : owner->resources)
            text.append(" has ").append(name_of(key));
        // Format 9 has the edges in the order in which it met the whole map, and nobody asks for that.
        auto edges = owner->owner_edges;
        std::ranges::sort(edges);
        for (const auto edge : edges)
            text.append(" goes to ").append(edge);
        return text;
    };
    const auto roofs_of = [](const scene_source& source, scene_dependency_key key) {
        std::vector<std::string> names;
        for (const auto* name : source.roofs_of(key))
            names.push_back(std::string(name->kind).append(" ").append(name->id));
        return names;
    };
    std::set<std::string> kinds;
    std::size_t roofs = 0;
    const auto compare = [&](const both_formats& map) {
        const scene_with_whole_boxes nine(map);
        for (const auto& [key, row] : nine.rows()) {
            CAPTURE(name_of(key));
            kinds.emplace(key.kind);
            CHECK(text_of(map.ten()->row(key)) == text_of(&row));
            // No object, building or floor has such a name.
            const auto gone = std::string(key.id) + "/gone";
            CHECK(text_of(map.ten()->row({key.kind, gone})) == "nothing");
            const auto named = roofs_of(*map.nine, key);
            roofs += named.size();
            CHECK(roofs_of(*map.ten(), key) == named);
            CHECK(roofs_of(*map.ten(), {key.kind, gone}).empty());
        }
        for (const auto& [id, owner] : map.nine->contents().owners) {
            CAPTURE(id);
            CHECK(names_of_owner(map.ten()->owner(id)) == names_of_owner(&owner));
            CHECK(names_of_owner(map.ten()->owner(id + "/gone")) == "nothing");
        }
    };
    for (const std::string_view name : {"yard", "wing", "lamp"}) {
        CAPTURE(name);
        compare(both_formats(name));
    }
    CHECK(kinds.size() >= 8);
    CHECK(roofs > 0);
    // No page has the names of the floor and the light that the model of this object brings. Two other objects, one far
    // away and one beside it, have a longer part of these names as their own.
    const auto yard = canonical_line(read_bytes("fixtures/map/maps/yard/whole.json"));
    const auto text =
        with_rows(yard, {"placements", deck_at("far/deck", "100") + "," + deck_at("far/deck/deck-support", "30") + "," +
                                           deck_at("far/deck/glow-light", "104")});
    const map_trace::scratch_folder place;
    const both_formats map(text, place.path, models_of("yard"));
    REQUIRE(map.nine->row({"Surface", "far/deck/deck-support/floor"}) != nullptr);
    compare(map);
}

TEST_CASE("a source of a folder that has come to its end gives nothing any more") {
    const auto models = models_of("river");
    struct way_out {
        void (*leave)();
        scene_status status;
    };
    for (const auto& [leave, status] :
         {way_out{[] { throw std::bad_alloc(); }, scene_status::out_of_memory},
          way_out{[] { throw std::length_error("rows"); }, scene_status::out_of_memory},
          way_out{[] { reject(refusal(refusal_reason::out_of_memory)); }, scene_status::out_of_memory},
          way_out{[] { throw budget_exceeded{}; }, scene_status::capacity_exceeded},
          way_out{[] { throw folder_refused({folder_fault::malformed, {folder_kind::world}}); },
                  scene_status::corrupt}}) {
        CAPTURE(static_cast<int>(status));
        folder_scene_loads loads("fixtures/map/format-10/river", models, plenty);
        const auto one = [](folder_scene_rows&) { return row_answer<int>(1); };
        CHECK(loads.settled(one) == 1);
        const auto ends = [&](const auto& question) {
            try {
                static_cast<void>(loads.settled(question));
                return scene_status::ready;
            } catch (const scene_refused& end) {
                return end.status;
            }
        };
        const auto first = ends([&, out = leave](folder_scene_rows&) {
            out();
            return row_answer<int>(2);
        });
        CHECK(static_cast<int>(first) == static_cast<int>(status));
        CHECK(static_cast<int>(ends(one)) == static_cast<int>(status));
        REQUIRE(loads.ended() != nullptr);
        CHECK(static_cast<int>(loads.ended()->status) == static_cast<int>(status));
    }
    // What is wrong with one thing of the map is no end. The next question has its answer.
    folder_scene_loads loads("fixtures/map/format-10/river", models, plenty);
    CHECK_THROWS_AS(static_cast<void>(loads.settled([](folder_scene_rows&) -> row_answer<int> {
                        reject(refusal(refusal_reason::reference_missing));
                    })),
                    refusal_error);
    CHECK(loads.ended() == nullptr);
    CHECK(loads.settled([](folder_scene_rows&) { return row_answer<int>(1); }) == 1);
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
