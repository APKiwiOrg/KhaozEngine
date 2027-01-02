#pragma once

#include "map_both_formats.hpp"
#include "map_ground_searches.hpp"
#include "map_whole_boxes.hpp"
#include "map_window_plants.hpp"
#include "map_window_product.hpp"
#include "map_window_walls.hpp"

#include "worlddata/map/answer_errors.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <functional>
#include <iterator>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <set>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

inline std::string name_of(scene_dependency_key key) { return std::string(key.kind).append(" ").append(key.id); }

/// What a window takes of its map, before anything is worked out.
inline std::string choice_of(const scene_demand_result& demand) {
    std::ostringstream out;
    out << "status " << static_cast<int>(demand.status);
    if (const auto& detail = demand.detail)
        out << ' ' << whole_text(*detail);
    out << '\n';
    for (const auto owner : demand.owners)
        out << "owner " << owner << '\n';
    for (const auto key : demand.required)
        out << "needs " << name_of(key) << '\n';
    for (const auto key : demand.native_patches)
        out << "patch " << key.surface_id << ' ' << key.slot_x << ' ' << key.slot_z << '\n';
    for (const auto floor : demand.native_surfaces)
        out << "floor " << floor << '\n';
    out << demand.memberships << " edges, " << demand.metadata_rows << " rows, " << demand.payload_reads << " reads\n";
    return out.str();
}

inline std::string difference(const std::string& left, const std::string& right) {
    const auto lines = [](const std::string& text) {
        std::vector<std::string> all;
        std::istringstream in(text);
        for (std::string line; std::getline(in, line);)
            all.push_back(line);
        return all;
    };
    return difference(lines(left), lines(right));
}

/// The whole box and small windows at each side and each corner, just inside, just outside and exactly on it.
inline void add_windows(std::vector<ground_box>& windows, const scene_box& box) {
    if (!std::isfinite(box.min_x) || box.max_x - box.min_x > 1000)
        return;
    const auto add = [&](double x, double z) { windows.push_back({x - 0.5, z - 0.5, x + 0.5, z + 0.5}); };
    windows.push_back({box.min_x, box.min_z, box.max_x, box.max_z});
    const auto middle_x = (box.min_x + box.max_x) / 2, middle_z = (box.min_z + box.max_z) / 2;
    // These touch it in one point, where the widened box of the thing ends.
    windows.push_back({box.max_x, middle_z, box.max_x + 1, middle_z + 1});
    windows.push_back({middle_x, box.max_z, middle_x + 1, box.max_z + 1});
    windows.push_back({box.min_x - 1, middle_z, box.min_x, middle_z + 1});
    windows.push_back({middle_x, box.min_z - 1, middle_x + 1, box.min_z});
    for (const double beyond : {0.25, 0.75}) {
        add(box.min_x - beyond, middle_z);
        add(box.max_x + beyond, middle_z);
        add(middle_x, box.min_z - beyond);
        add(middle_x, box.max_z + beyond);
        add(box.max_x + beyond, box.max_z + beyond);
        add(box.min_x - beyond, box.min_z - beyond);
    }
}

inline std::vector<ground_box> windows_of(const scene_with_whole_boxes& nine) {
    std::vector<ground_box> windows{{-8, -8, 16, 12}, {0, 0, 64, 64}, {-64, -64, 0, 0}, {63, 63, 65, 65}};
    for (const auto& [key, row] : nine.rows())
        if (row.bounds)
            add_windows(windows, *row.bounds);
    for (const auto& [name, box] : nine.boxes())
        add_windows(windows, box);
    const auto corners = [](const ground_box& box) { return std::array{box.min_x, box.min_z, box.max_x, box.max_z}; };
    std::ranges::sort(windows, std::less{}, corners);
    const auto twice = std::ranges::unique(windows, {}, corners);
    windows.erase(twice.begin(), twice.end());
    return windows;
}

struct tally {
    std::size_t windows = 0;
    std::size_t with_buildings = 0;
    std::size_t products = 0;
    /// What the products held in format 9, and so what was really compared.
    compared_counts held{};
    /// The windows that format 9 fills otherwise, by the reason.
    std::map<box_cause, std::size_t> otherwise;
    /// The windows for which a folder searches around more patches, because format 9 finds a moved floor elsewhere.
    std::size_t by_place = 0;
    /// The walls that format 9 misses in a window because the window does not read their patch. Either no search reads
    /// it, or one reads it for something else.
    std::size_t unseen_walls = 0;
    std::size_t passed_walls = 0;
    /// The other records that lie over a window and that format 9 misses there, because the window does not read their
    /// patch: they touch no ground of it or only that of another patch, or they are the lines of such a wall.
    std::size_t over_no_ground = 0;
    /// The patches beside a window that only format 9 searches around, for the line of a wall.
    std::size_t for_lines = 0;
    /// The patches of moved floors that only format 9 searches around, because a search of the folder reads them for a
    /// wall that it finds where the wall really stands.
    std::size_t read_along = 0;
    /// The patches of still floors that only format 9 searches around, because the search of the folder around a moved
    /// floor meets them where that floor really stands.
    std::size_t met_there = 0;
    /// The pieces of moved paint that only format 9 opens, where their own lattice lies, and then drops.
    std::size_t dropped_paint = 0;
    /// The pieces of paint that only crossed angles bring into a window of format 9, by who brings them.
    std::map<std::string_view, std::size_t> crossed;

    void add(const tally& other) {
        windows += other.windows;
        with_buildings += other.with_buildings;
        products += other.products;
        for (std::size_t kind = 0; kind < held.size(); ++kind)
            held.at(kind) += other.held.at(kind);
        by_place += other.by_place;
        unseen_walls += other.unseen_walls;
        passed_walls += other.passed_walls;
        over_no_ground += other.over_no_ground;
        for_lines += other.for_lines;
        read_along += other.read_along;
        met_there += other.met_there;
        dropped_paint += other.dropped_paint;
        for (const auto& [name, many] : other.crossed)
            crossed[name] += many;
        for (const auto& [cause, many] : other.otherwise)
            otherwise[cause] += many;
    }
    [[nodiscard]] std::string held_text() const {
        std::string text;
        for (std::size_t kind = 0; kind < held.size(); ++kind)
            text.append(text.empty() ? "" : ", ")
                .append(std::to_string(held.at(kind)))
                .append(" ")
                .append(compared_names.at(kind));
        return text;
    }
    /// A run that met nothing of a kind has compared nothing of it.
    void require_every_kind() const {
        for (std::size_t kind = 0; kind < held.size(); ++kind) {
            CAPTURE(compared_names.at(kind));
            CHECK(held.at(kind) > 0);
        }
    }
};

inline bool meet_from_above(const scene_box& a, const scene_box& b) noexcept {
    return a.min_x <= b.max_x && b.min_x <= a.max_x && a.min_z <= b.max_z && b.min_z <= a.max_z;
}

/// Compares windows of one map folder with format 9, which has the boxes of a folder here.
class window_comparison {
  public:
    explicit window_comparison(const both_formats& map, tally& counts)
        : map_(map), crossed_(std::make_shared<const crossed_paint>(map)),
          corrected_(std::make_shared<const scene_with_whole_boxes>(map, crossed_)),
          plain_(std::make_shared<const scene_without_crossed>(map, crossed_)), counts_(counts) {}

    [[nodiscard]] const scene_with_whole_boxes& nine() const noexcept { return *corrected_; }
    /// Counts each piece of crossed paint once for all windows so far.
    void count_crossed() {
        for (const auto& [name, pieces] : crossed_->left_out())
            counts_.crossed[name] += pieces.size();
    }
    [[nodiscard]] std::shared_ptr<const scene_source> source() const noexcept { return corrected_; }

    /// Gives what both take. The folder has read nothing before, unless the source of an earlier window comes along.
    std::string choice(const ground_box& box, scene_channels channels,
                       std::shared_ptr<const scene_source> folder = {}) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        CAPTURE(box.max_x);
        CAPTURE(box.max_z);
        CAPTURE(static_cast<int>(channels));
        const auto scope = scope_of(box, channels);
        const auto expected = discover_scene(*map_.map, corrected_, scope);
        const auto given = discover_scene(scene_manifest{}, folder ? std::move(folder) : map_.ten(), scope);
        auto taken = choice_of(expected);
        REQUIRE(difference(taken, choice_of(given)) == "");
        CHECK(given.prepared_bytes <= expected.prepared_bytes);
        ++counts_.windows;
        counts_.with_buildings += taken.find("owner Prefab:") != std::string::npos ? 1 : 0;
        // Format 9 as it is may differ only by a thing whose box stands elsewhere there.
        if (const auto plain = discover_scene(*map_.map, map_.nine, scope); choice_of(plain) != taken) {
            const auto causes = causes_of(plain, expected);
            CHECK_FALSE(causes.empty());
            for (const auto cause : causes)
                ++counts_.otherwise[cause];
        }
        return taken;
    }

    /// In what a window of format 9 as it is differs from the corrected one.
    struct explained_difference {
        std::set<box_cause> causes;
        std::vector<scene_dependency_key> unexplained;
    };
    /// Everything in which the two differ has to follow from a thing whose box stands elsewhere there, or from a floor
    /// without a box that paints. The ground under such a thing comes with it.
    [[nodiscard]] explained_difference difference_of(const scene_demand_result& plain,
                                                     const scene_demand_result& expected) const {
        std::vector<scene_dependency_key> differing;
        std::ranges::set_symmetric_difference(plain.required, expected.required, std::back_inserter(differing),
                                              scene_key_less{});
        explained_difference found;
        std::set<std::string_view, ordinal_less> owners;
        std::set<scene_dependency_key, scene_key_less> reached;
        std::vector<std::string_view> next;
        for (const auto& [key, cause] : corrected_->changed()) {
            if (std::ranges::binary_search(differing, key, scene_key_less{})) {
                // A window of format 9 holds moved paint that lies on a cell which it searches, so that may not differ.
                if (cause == box_cause::moved_paint && lies_in(plain, key)) {
                    found.unexplained.push_back(key);
                    continue;
                }
                found.causes.insert(cause);
                reached.insert(key);
                if (const auto& owner = corrected_->row(key)->owner)
                    next.push_back(*owner);
            }
        }
        while (!next.empty()) {
            const auto id = next.back();
            next.pop_back();
            if (!owners.insert(id).second)
                continue;
            const auto& owner = *corrected_->owner(id);
            next.insert(next.end(), owner.owner_edges.begin(), owner.owner_edges.end());
            for (const auto key : owner.resources) {
                reached.insert(key);
                for (const auto named : corrected_->row(key)->dependencies) {
                    reached.insert(named);
                    if (const auto* row = corrected_->row(named); row != nullptr && row->owner)
                        next.push_back(*row->owner);
                }
            }
        }
        const auto stands_under = [&](const scene_resource* ground) {
            return ground != nullptr && ground->bounds && std::ranges::any_of(reached, [&](scene_dependency_key key) {
                       const auto* row = corrected_->row(key);
                       return row != nullptr && row->owner && row->bounds &&
                              meet_from_above(*row->bounds, *ground->bounds);
                   });
        };
        // A building names the room around it, and the patch with that room comes with the name.
        const auto stores_reached = [&](patch_key_view patch) {
            return std::ranges::any_of(reached, [&](scene_dependency_key key) {
                return key.kind == "Record" && corrected_->record(key.id) == patch;
            });
        };
        for (const auto key : differing) {
            const auto patch = key.kind == "Patch" ? corrected_->patch(key.id) : std::nullopt;
            const auto explained =
                reached.contains(key) || (patch && (stands_under(corrected_->row(key)) || stores_reached(patch->key)));
            if (!explained)
                found.unexplained.push_back(key);
        }
        return found;
    }

    /// Whether moved paint lies on a cell that a window searches.
    [[nodiscard]] bool lies_in(const scene_demand_result& demand, scene_dependency_key patch) const {
        const auto& paint = corrected_->paints().find(patch)->second;
        const auto found = [&](const membership_rect& window) { return paint.found_in(window); };
        return std::ranges::any_of(demand.windows, found) || std::ranges::any_of(demand.paint_only_windows, found);
    }

    /// What lies at a box, in its order, and how both refuse one thing less than that.
    void hits(const scene_box& box, const scene_source& folder) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        CAPTURE(box.max_x);
        CAPTURE(box.max_z);
        const auto all = hits_of(*corrected_, box, std::numeric_limits<std::int32_t>::max());
        REQUIRE(difference(all, hits_of(folder, box, std::numeric_limits<std::int32_t>::max())) == "");
        CHECK(difference(all, hits_of(folder, box, all.size())) == "");
        if (!all.empty())
            CHECK(difference(hits_of(*corrected_, box, all.size() - 1), hits_of(folder, box, all.size() - 1)) == "");
    }

    /// Works out the whole window in both formats. A folder gets a source of its own, as every window has one, unless
    /// the source of an earlier window comes along.
    void product(const ground_box& box, scene_channels channels = scene_channels::all,
                 const std::shared_ptr<const scene_source>& used = {}) {
        CAPTURE(box.min_x);
        CAPTURE(box.min_z);
        CAPTURE(box.max_x);
        CAPTURE(box.max_z);
        CAPTURE((used != nullptr));
        const auto scope = scope_of(box, channels);
        const scene_manifest old_map(*map_.map), no_map;
        const std::shared_ptr<const scene_source> expected = corrected_, folder = used ? used : map_.ten();
        const auto nine = acquire_scene(old_map, expected, scope, {});
        const auto ten = acquire_scene(no_map, folder, scope, {});
        // No window of a folder says that it holds the whole world.
        const auto whole = nine.status == scoped_scene_status::whole_world_complete;
        CHECK(static_cast<int>(ten.status) ==
              static_cast<int>(whole ? scoped_scene_status::complete_for_scope : nine.status));
        CHECK_FALSE(ten.witness.whole_world_complete);
        CHECK(refusals_of(ten) == refusals_of(nine));
        REQUIRE((ten.scene != nullptr) == (nine.scene != nullptr));
        if (!ten.scene)
            return;
        const auto wanted = product_of(old_map, expected, scope, nine);
        CHECK(difference(wanted.lines, product_of(no_map, folder, scope, ten).lines) == "");
        CHECK(ten.work.metadata_rows <= nine.work.metadata_rows);
        CHECK(ten.work.memberships <= nine.work.memberships);
        CHECK(ten.work.prepared_faces <= nine.work.prepared_faces);
        CHECK(ten.work.payload_reads <= nine.work.payload_reads);
        CHECK(ten.work.patch_scopes <= nine.work.patch_scopes);
        CHECK(ten.work.native_queries <= nine.work.native_queries);
        CHECK(ten.work.resolutions <= nine.work.resolutions);
        if (used)
            return;
        under_the_limits_of(scope);
        ++counts_.products;
        for (std::size_t kind = 0; kind < wanted.counts.size(); ++kind)
            counts_.held.at(kind) += wanted.counts.at(kind);
        plants(scope);
    }

  private:
    /// Grows the plants of a window in both formats, with everything that the two take for them.
    void plants(const scene_scope& scope) {
        if (map_.nine->root()->foliage() == nullptr)
            return;
        const auto nine = plants_of(*map_.map, corrected_, scope), ten = plants_of(scene_manifest{}, map_.ten(), scope);
        CHECK(difference(nine.plants, ten.plants) == "");
        CHECK(difference(nine.needs, ten.needs) == "");
        CHECK(ten.owner_candidates <= nine.owner_candidates);
        CHECK(ten.clearance_candidates <= nine.clearance_candidates);
        counts_.held.at(static_cast<std::size_t>(compared::plant)) += nine.grown;
    }

    static std::string refusals_of(const scene_acquisition_result& answer) {
        std::string text;
        for (const auto* error : {&answer.detail, &answer.capacity})
            text.append(*error ? whole_text(**error) : "nothing").append("\n");
        return text;
    }

    static std::vector<std::string> hits_of(const scene_source& source, const scene_box& box, std::size_t maximum) {
        const scene_row_filter any{nullptr, [](const void*, const scene_resource&) noexcept { return true; }};
        std::uint64_t visits = 0;
        std::vector<std::string> names;
        try {
            for (const auto key : source.touching(box, scene_channels::all, any, maximum, visits))
                names.push_back(name_of(key));
        } catch (const limit_reached& reached) {
            names.push_back(whole_text(reached.detail));
        }
        return names;
    }

    /// The paint that a window of format 9 opens and a folder does not. Nothing when they also differ in another way.
    [[nodiscard]] std::optional<std::set<patch_place>> dropped_paint(const scene_demand_result& plain,
                                                                     const scene_demand_result& expected) const {
        std::vector<scene_dependency_key> differing;
        std::ranges::set_symmetric_difference(plain.required, expected.required, std::back_inserter(differing),
                                              scene_key_less{});
        std::set<patch_place> dropped;
        for (const auto key : differing) {
            if (!corrected_->paints().contains(key))
                return std::nullopt;
            dropped.insert(place_of_patch(filled(corrected_->patch(key.id)).key));
        }
        if (dropped.empty() && choice_of(plain) != choice_of(expected))
            return std::nullopt;
        return dropped;
    }

    /// Whether a line stands in a window of format 9 only because it has opened such paint: it says what the window
    /// asked for, or that it looked at the floor of the paint and at the floors under it.
    [[nodiscard]] bool names_dropped(const std::string& line, const std::set<patch_place>& dropped) const {
        const auto asks = std::ranges::any_of(std::array{"surface ", "empty ", "required ", "present "},
                                              [&](const char* word) { return line.starts_with(word); });
        const auto has = [&](std::string_view name) {
            return line.find(std::string(" ").append(name).append(" ")) != line.npos;
        };
        return asks && std::ranges::any_of(dropped, [&](const patch_place& place) {
                   if (has(text_of(place)))
                       return true;
                   std::set<std::string_view> asked;
                   std::optional<std::string_view> floor = place.floor;
                   while (floor && asked.insert(*floor).second) {
                       if (has(*floor))
                           return true;
                       const auto* row = map_.nine->surface(*floor);
                       floor = row != nullptr ? painted_floor(row->row) : std::nullopt;
                   }
                   return false;
               });
    }

    /// Whether a folder takes more than format 9. It may search around more only for a patch that a search of format 9
    /// reads for a floor at another place, and for a wall that format 9 misses. Only such a wall may come on top of
    /// what the window holds in format 9. Paint that format 9 opens and then drops is in no window.
    bool takes_more(const scene_scope& scope, const std::set<patch_place>& dropped) {
        const scene_manifest old_map(*map_.map), no_map;
        const std::shared_ptr<const scene_source> plain = plain_, folder = map_.ten();
        const auto old = searches_of(old_map, plain, scope), made = searches_of(no_map, folder, scope);
        const auto& nine = old.around;
        const auto& ten = made.around;
        CHECK(made.views == old.views);
        std::set<patch_place> read;
        for (const auto& [place, found] : nine)
            read.insert(found.begin(), found.end());
        std::vector<patch_place> fewer, more;
        for (const auto& [place, found] : nine)
            if (!ten.contains(place))
                fewer.push_back(place);
        for (const auto& [place, found] : ten)
            if (!nine.contains(place))
                more.push_back(place);
        if (fewer.empty() && more.empty() && std::ranges::includes(old.required, made.required))
            return false;
        const map_walls walls(corrected_->world(), map_.nine);
        const auto missed = walls.missed(scope, {made.whole, old.seen, read, old.records});
        const auto beside = walls.lines_beside(scope, read);
        // The search around a floor at another place reads the patch whole, and format 9 looks for that floor
        // elsewhere.
        const auto met_by_a_moved_floor = [&](const patch_place& place) {
            return made.whole.contains(place) && std::ranges::any_of(ten, [&](const auto& search) {
                       const auto elsewhere = nine.find(search.first);
                       return search.second.contains(place) && pose_of(search.first.floor) != pose_of(place.floor) &&
                              walls.touch(search.first, place) && elsewhere != nine.end() &&
                              !elsewhere->second.contains(place);
                   });
        };
        std::size_t read_along = 0, met_there = 0, opened = 0;
        for (const auto& place : fewer) {
            CAPTURE(text_of(place));
            if (dropped.contains(place)) {
                ++opened;
                continue;
            }
            if (beside.contains(place))
                continue;
            if (!pose_of(place.floor)) {
                CHECK(met_by_a_moved_floor(place));
                ++met_there;
                continue;
            }
            CHECK(std::ranges::any_of(ten, [&](const auto& search) { return search.second.contains(place); }));
            ++read_along;
        }
        counts_.for_lines += fewer.size() - read_along - met_there - opened;
        counts_.met_there += met_there;
        counts_.read_along += read_along;
        if (read_along + met_there + opened == fewer.size() && more.empty() && missed.patches.empty()) {
            CHECK(made.seen == old.seen);
            CHECK(made.whole == old.whole);
        }
        bool by_place = false;
        for (const auto& place : more) {
            CAPTURE(text_of(place));
            const auto moved = std::ranges::any_of(nine, [&](const auto& search) {
                return search.second.contains(place) && pose_of(search.first.floor) != pose_of(place.floor);
            });
            CHECK((moved || missed.patches.contains(place)));
            by_place |= moved;
        }
        counts_.by_place += by_place ? 1 : 0;
        counts_.unseen_walls += missed.unseen;
        counts_.passed_walls += missed.passed;
        counts_.over_no_ground += missed.over_no_ground;
        auto wanted = product_of(old_map, plain, scope, acquire_scene(old_map, plain, scope, {})).lines;
        auto found = product_of(no_map, folder, scope, acquire_scene(no_map, folder, scope, {})).lines;
        if (!dropped.empty()) {
            const std::set<std::string_view> here(found.begin(), found.end());
            std::erase_if(
                wanted, [&](const std::string& line) { return !here.contains(line) && names_dropped(line, dropped); });
            // A window that has asked for nothing says so.
            const std::set<std::string_view> there(wanted.begin(), wanted.end());
            std::erase_if(found, [&](const std::string& line) {
                return line.starts_with("known empty Scene ") && !there.contains(line);
            });
        }
        if (!missed.patches.empty()) {
            const std::set<std::string_view> here(wanted.begin(), wanted.end());
            std::set<std::string> in_missed_rooms, points;
            bool has_missed = false;
            std::erase_if(found, [&](const std::string& line) {
                if (here.contains(line) || !names_wall(line, wanted, missed, walls))
                    return false;
                has_missed |= line.starts_with("required ");
                if (line.starts_with("point ")) {
                    in_missed_rooms.insert(place_of_point(line));
                    points.insert(line);
                }
                return true;
            });
            // Without the room the point lies in the room around it.
            std::erase_if(wanted, [&](const std::string& line) {
                return line.starts_with("point ") && in_missed_rooms.contains(place_of_point(line));
            });
            // The window is not the witness of its own rooms. Format 9 finds them all in the whole map.
            std::set<std::string> in_whole_map;
            if (!points.empty())
                for (const auto& line : points_of(*corrected_->world(), scope.surfaces).lines)
                    if (line.starts_with("point ") && in_missed_rooms.contains(place_of_point(line)))
                        in_whole_map.insert(line);
            const std::vector<std::string> there(in_whole_map.begin(), in_whole_map.end());
            CHECK(difference(there, {points.begin(), points.end()}) == "");
            // A window says that it is empty only when it holds nothing at all.
            if (has_missed)
                std::erase_if(wanted, [](const std::string& line) { return line.starts_with("known empty Scene "); });
        }
        // A window lists its floors in the order in which its searches met them.
        if (read_along > 0) {
            const auto here = moved_floors_of(wanted), there = moved_floors_of(found);
            CHECK(difference(here, there) == "");
        }
        CHECK(difference(wanted, found) == "");
        return !more.empty() || !missed.patches.empty();
    }

    /// The word for a point and its three numbers.
    static std::string place_of_point(const std::string& line) {
        std::size_t end = 0;
        for (int word = 0; word < 4; ++word)
            end = line.find(' ', end) + 1;
        return line.substr(0, end);
    }

    /// Whether a line stands in a window for a missed wall alone: it names a patch of such a wall, a record in one or a
    /// floor that the window does not have without it.
    static bool names_wall(const std::string& line, const std::vector<std::string>& wanted,
                           const map_walls::brought& missed, const map_walls& walls) {
        const auto has = [&](const std::string& part) {
            return (" " + line).find(" " + part + " ") != line.npos || line.find(" " + part + "/") != line.npos;
        };
        if (std::ranges::any_of(missed.records, [&](std::string_view record) { return has(std::string(record)); }))
            return true;
        const auto of_patch = std::ranges::any_of(std::array{"patch ", "required ", "present "},
                                                  [&](const char* word) { return line.starts_with(word); });
        if (!of_patch && std::ranges::any_of(missed.floors, [&](std::string_view floor) {
                return std::ranges::find(wanted, "surface " + std::string(floor) + " ") == wanted.end() &&
                       has(std::string(floor));
            }))
            return true;
        return std::ranges::any_of(missed.patches, [&](const patch_place& place) {
            const auto slot = std::to_string(place.x) + " " + std::to_string(place.z);
            const auto records = walls.records_of(place);
            return has(text_of(place)) || has(place.floor + " " + slot) ||
                   (std::ranges::find(wanted, "surface " + place.floor + " ") == wanted.end() && has(place.floor)) ||
                   (line.starts_with("ground ") && std::ranges::any_of(records, [&](std::string_view record) {
                        return has("ground " + std::string(record));
                    }));
        });
    }

    /// The transform that the map gives a floor.
    std::optional<std::array<double, 5>> pose_of(std::string_view floor) const {
        const auto* given = map_.nine->pose({"Surface", floor});
        if (given == nullptr)
            return std::nullopt;
        const auto& pose = given->pose;
        return std::array<double, 5>{pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale};
    }

    /// Takes the lines about moved floors out and puts them in the order of their names.
    std::vector<std::string> moved_floors_of(std::vector<std::string>& lines) const {
        std::vector<std::string> taken, rest;
        for (auto& line : lines)
            (pose_of(line.substr(0, line.find(' '))) ? taken : rest).push_back(std::move(line));
        lines = std::move(rest);
        std::ranges::sort(taken);
        return taken;
    }

    /// What just opens in format 9 opens in a folder. A window that takes other things there, or that gets a moved
    /// floor for nothing, has the limits of the corrected format 9.
    void under_the_limits_of(const scene_scope& scope) {
        std::shared_ptr<const scene_source> reference = corrected_;
        auto free = acquire_scene(*map_.map, corrected_, scope, {});
        const auto dropped =
            dropped_paint(discover_scene(*map_.map, plain_, scope), discover_scene(*map_.map, corrected_, scope));
        if (dropped) {
            counts_.dropped_paint += dropped->size();
            if (!takes_more(scope, *dropped) && dropped->empty()) {
                reference = plain_;
                free = acquire_scene(*map_.map, plain_, scope, {});
            }
        }
        REQUIRE(free.scene);
        const scene_acquisition_limits exact{
            {.selected_resources = static_cast<std::int32_t>(free.witness.required.size())},
            free.work.patch_scopes,
            static_cast<std::int32_t>(free.work.prepared_faces)};
        REQUIRE(acquire_scene(*map_.map, reference, scope, exact).scene);
        const auto given = acquire_scene(scene_manifest{}, map_.ten(), scope, exact);
        CHECK(refusals_of(given) == "nothing\nnothing\n");
        CHECK(given.scene);
    }

    [[nodiscard]] std::set<box_cause> causes_of(const scene_demand_result& plain,
                                                const scene_demand_result& expected) const {
        const auto found = difference_of(plain, expected);
        for (const auto key : found.unexplained) {
            CAPTURE(name_of(key));
            FAIL_CHECK("nothing that was reached explains this difference");
        }
        return found.causes;
    }

    const both_formats& map_;
    std::shared_ptr<const crossed_paint> crossed_;
    std::shared_ptr<const scene_with_whole_boxes> corrected_;
    /// Format 9 as it is, but for crossed paint.
    std::shared_ptr<const scene_source> plain_;
    tally& counts_;
};

/// Compares what lies just at each end of each thing of a map, and just behind it.
inline void compare_ends(const both_formats& map, window_comparison& windows) {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    const auto folder = map.ten();
    for (const auto& [key, row] : windows.nine().rows()) {
        if (!row.bounds || !std::isfinite(row.bounds->min_x))
            continue;
        CAPTURE(name_of(key));
        const auto& box = *row.bounds;
        const auto x = (box.min_x + box.max_x) / 2, z = (box.min_z + box.max_z) / 2;
        for (const bool behind : {false, true}) {
            const auto east = behind ? std::nextafter(box.max_x, infinity) : box.max_x;
            const auto south = behind ? std::nextafter(box.max_z, infinity) : box.max_z;
            const auto west = behind ? std::nextafter(box.min_x, -infinity) : box.min_x;
            const auto north = behind ? std::nextafter(box.min_z, -infinity) : box.min_z;
            windows.hits({east, -infinity, z, east + 1, infinity, z}, *folder);
            windows.hits({x, -infinity, south, x, infinity, south + 1}, *folder);
            windows.hits({west - 1, -infinity, z, west, infinity, z}, *folder);
            windows.hits({x, -infinity, north - 1, x, infinity, north}, *folder);
        }
    }
}

/// Compares a window of every kind at every thing of a map, or only one of so many.
inline void compare_map(const both_formats& map, tally& counts, std::size_t step = 1) {
    constexpr std::array channels{scene_channels::terrain, scene_channels::placements, scene_channels::water,
                                  scene_channels::annotations, scene_channels::rooms};
    window_comparison windows(map, counts);
    std::set<std::string> products;
    const std::shared_ptr<const scene_source> used = map.ten();
    const auto boxes = windows_of(windows.nine());
    for (std::size_t at = 0; at < boxes.size(); at += step) {
        // The windows at one thing differ less than the channels, so each channel has every fifth of them.
        static_cast<void>(windows.choice(boxes[at], channels.at(at / step % channels.size())));
        // Many windows take the same things, and each of these choices is worked out once.
        const std::shared_ptr<const scene_source> folder = map.ten();
        if (products.insert(windows.choice(boxes[at], scene_channels::all, folder)).second) {
            windows.product(boxes[at]);
            windows.product(boxes[at], scene_channels::all, used);
        }
        // What a folder has read by then changes no answer.
        static_cast<void>(windows.choice(boxes[(at + step) % boxes.size()], scene_channels::annotations, folder));
    }
    windows.count_crossed();
}

} // namespace khaoz::worlddata::map::test_folder
