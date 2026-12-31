#include "map_prefab_inventory_trace.hpp"
#include "map_random_contracts.hpp"
#include "map_random_counts.hpp"
#include "map_random_coverage.hpp"
#include "map_random_damage.hpp"
#include "map_random_expectations.hpp"
#include "map_random_ground.hpp"
#include "map_random_pages.hpp"
#include "map_random_shapes.hpp"
#include "map_random_window.hpp"
#include "map_random_world.hpp"
#include "map_trace_environment.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_links.hpp"
#include "worlddata/map/open_map.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/support_selection.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <charconv>
#include <chrono>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>
#include <variant>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

constexpr std::uint64_t first_seed = 0;
constexpr std::uint64_t seeds_per_shard = 20;
constexpr std::uint64_t shard_count = 4;

struct replay_case {
    std::uint64_t seed;
    std::size_t edit;
    map_random::square square;
};

template <typename Number> Number read_number(std::string_view& text, char delimiter) {
    const auto end = text.find(delimiter);
    const auto value = text.substr(0, end);
    Number number{};
    const auto result = std::from_chars(value.data(), value.data() + value.size(), number);
    REQUIRE(result.ec == std::errc{});
    REQUIRE(result.ptr == value.data() + value.size());
    text.remove_prefix(end == std::string_view::npos ? value.size() : end + 1);
    return number;
}

std::optional<replay_case> replay() {
    const auto text = map_trace::environment("KE_RANDOM_MAP_REPLAY");
    if (!text)
        return {};
    REQUIRE_FALSE(map_trace::environment("CI").has_value());
    REQUIRE_FALSE(map_trace::environment("GITHUB_ACTIONS").has_value());
    std::cout << "KE_RANDOM_MAP_REPLAY=" << *text << '\n';
    REQUIRE(std::ranges::count(*text, ',') == 3);
    std::string_view fields = *text;
    return replay_case{read_number<std::uint64_t>(fields, ','),
                       read_number<std::size_t>(fields, ','),
                       {read_number<int>(fields, ','), read_number<int>(fields, ',')}};
}

struct test_position {
    std::uint64_t seed;
    std::size_t edit = 0;
    std::string_view operation = "initial map";
    map_random::square square{};
};

struct seed_failure : std::runtime_error {
    seed_failure(test_position at, const std::string& detail) : std::runtime_error(detail), position(at) {}

    test_position position;
};

struct window_counts {
    std::size_t both_complete = 0;
    std::size_t changed = 0;
};

struct edit_coverage {
    std::vector<map_random::refused_edit_window> refused;
    std::optional<map_random::square> complete;
};

struct required_edit_counts {
    std::size_t seen = 0;
    std::size_t changed = 0;
    std::size_t refused = 0;
    std::size_t refused_windows = 0;
};

struct shard_report {
    std::size_t states = 0;
    std::size_t old_changes = 0;
    std::size_t stale_things = 0;
    std::size_t extra_things = 0;
    std::map<std::string, std::size_t, std::less<>> extra_thing_kinds;
    std::size_t stale_reach = 0;
    std::size_t observed_plant_changes = 0;
    std::size_t far_home_only = 0;
    std::size_t extra_reach = 0;
    std::size_t extra_changes = 0;
    std::size_t stale_changes = 0;
    std::size_t ground_chain = 0;
    std::size_t ground_chain_stale = 0;
    std::size_t roof_expansion = 0;
    std::size_t roof_expansion_stale = 0;
    std::uint64_t followed_names = 0;
    std::size_t checked_windows = 0;
    std::size_t refused_windows = 0;
    std::size_t unpaired_windows = 0;
    std::size_t excused_edits = 0;
    khaoz::worlddata::sha256_stream documents;
    std::array<std::uint64_t, check_kind_names.size()> links{};
    std::array<check_count, check_kind_names.size()> facts{};
    std::map<std::string, std::size_t> refusals;
    std::map<std::string, std::size_t> damaged;
    std::map<std::string_view, std::size_t> window_refusals;
    std::map<std::string_view, std::size_t> edits;
    map_random::counters authored;
    std::map<std::string_view, window_counts> completed;
    std::map<std::string_view, required_edit_counts> required_edits;
    std::set<std::uint64_t> failed_seeds;
    std::vector<seed_failure> errors;

    void remember(seed_failure failure) {
        if (failed_seeds.insert(failure.position.seed).second && errors.size() < 10)
            errors.push_back(std::move(failure));
    }

    void add(const check_report& checked) {
        followed_names += checked.ways.sum();
        for (std::size_t index = 0; index < check_kind_names.size(); ++index) {
            links[index] += checked.links[index];
            facts[index].equal += checked.kinds[index].equal;
            facts[index].approved += checked.kinds[index].approved;
        }
    }
};

std::string format(const test_position& position) {
    return std::to_string(position.seed) + "," + std::to_string(position.edit) + "," +
           std::to_string(position.square.x) + "," + std::to_string(position.square.z);
}

std::string_view reason_name(refusal_reason reason) {
    switch (reason) {
#define KHAOZ_MAP_REFUSAL(managed, name, number)                                                                       \
    case refusal_reason::name:                                                                                         \
        return #managed;
#include "worlddata/map/refusal_reasons.inc"
#undef KHAOZ_MAP_REFUSAL
    case refusal_reason::out_of_memory:
        return "OutOfMemory";
    }
    return "Unknown";
}

std::string format_old_refusal(const map_random::window_refusal& failure) {
    std::string text("format 9 ");
    text.append(failure.stage).append(" status ").append(std::to_string(failure.status));
    if (failure.reason) {
        text.append(" reason ").append(reason_name(failure.reason->reason));
        text.append(" ").append(failure.reason->entity_id().view());
        text.append(" ").append(failure.reason->placement_id().view());
        text.append(" ").append(failure.reason->field_path().view());
    }
    if (failure.capacity) {
        text.append(" capacity ").append(reason_name(failure.capacity->reason));
        text.append(" ").append(failure.capacity->budget().view());
        if (failure.capacity->has(refusal_field::limit))
            text.append(" limit=").append(std::to_string(failure.capacity->limit()));
        if (failure.capacity->has(refusal_field::actual_count))
            text.append(" actual=").append(std::to_string(failure.capacity->actual_count()));
    }
    return text;
}

std::string describe_failure(const convert_failure& failure) {
    std::string text = "format 10 refusal " + std::to_string(static_cast<unsigned>(failure.fault));
    text.append(" ").append(failure.kind.view()).append(" ").append(failure.subject.view());
    if (failure.reason)
        text.append(" reason ").append(reason_name(*failure.reason));
    if (failure.target)
        text.append(" target ").append(failure.target->kind.view()).append(" ").append(failure.target->name.view());
    if (failure.writer)
        text.append(" ").append(fault_name(failure.writer->fault));
    if (failure.gap) {
        text.append(" ").append(name_of(failure.gap->row));
        text.append(" ").append(failure.gap->holder_name).append(" -> ").append(failure.gap->target_name);
    }
    return text;
}

converted_folder convert(const open_map& source, const std::shared_ptr<const verified_assets>& models,
                         test_position position, shard_report& report, convert_work work = convert_work::write_only) {
    folder_budget budget;
    auto converted = convert_folder(source, models, budget, work);
    if (const auto* failure = std::get_if<convert_failure>(&converted)) {
        const auto reason = describe_failure(*failure);
        ++report.refusals[reason];
        if (failure->square)
            position.square = {failure->square->x, failure->square->z};
        throw seed_failure{position, reason};
    }
    return std::get<converted_folder>(std::move(converted));
}

void compare_link_counts(const map_random::old_map& old, const check_report& checked, test_position position) {
    folder_budget budget;
    conversion::conversion_memory memory(budget);
    link_reader reader(budget, memory, old.map());
    for (const auto& patch : old.map().lease().picture().root->patches())
        reader.add_patch(patch);
    const auto captured = reader.finish(old.models());
    decltype(check_report::links) expected{};
    for (const auto& link : captured->links)
        ++expected[static_cast<std::size_t>(link.target.kind)];
    if (expected != checked.links || captured->followed != checked.names ||
        checked.ways.sum() != captured->links.size())
        throw seed_failure{position, "link check counts do not match the captured names"};
    if (!captured->links.empty() && checked.of(check_kind::link).equal + checked.of(check_kind::back_link).equal == 0)
        throw seed_failure{position, "link check compared no page links"};
    if (!captured->boxes.empty() && checked.of(check_kind::box).equal == 0)
        throw seed_failure{position, "link check compared no page boxes"};
}

std::string_view name_of_fault(row_fault fault) {
    switch (fault) {
    case row_fault::lost_thing:
        return "lost thing";
    case row_fault::new_thing:
        return "new thing";
    case row_fault::missing:
        return "missing";
    case row_fault::spare:
        return "spare";
    case row_fault::other_box:
        return "other box";
    }
    return "unknown fault";
}

void compare_links(const map_random::old_map& old, const converted_folder& converted, test_position position,
                   shard_report& report) {
    if (const auto& checked = converted.checked) {
        compare_link_counts(old, *checked, position);
        report.add(*checked);
        return;
    }
    folder_budget budget;
    const auto answer = check_folder_links(old.map(), converted.files, old.models(), budget);
    if (const auto* failure = std::get_if<check_failure>(&answer)) {
        std::string detail = "link check ";
        detail.append(failure->kind.view()).append(" ").append(failure->name.view());
        if (failure->square)
            position.square = {failure->square->x, failure->square->z};
        if (failure->gap) {
            const auto& gap = *failure->gap;
            position.square = {gap.square.x, gap.square.z};
            detail.append(" ").append(name_of_fault(gap.fault)).append(" ").append(name_of(gap.row));
            detail.append(" ").append(gap.holder_name).append(" -> ").append(gap.target_name);
            detail.append(" at ").append(std::to_string(gap.other_square.x));
            detail.append(",").append(std::to_string(gap.other_square.z));
        }
        if (failure->cause) {
            detail.append(" ").append(reason_name(failure->cause->reason));
            detail.append(" ").append(failure->cause->entity_id().view());
            detail.append(" ").append(failure->cause->field_path().view());
        }
        throw seed_failure{position, detail};
    }
    const auto& checked = std::get<check_report>(answer);
    compare_link_counts(old, checked, position);
    report.add(checked);
}

std::optional<std::string> different_file(std::span<const written_file> expected,
                                          std::span<const written_file> reordered) {
    for (const auto& file : expected) {
        const auto actual = std::ranges::find(reordered, file.name, &written_file::name);
        if (actual == reordered.end() || actual->text != file.text)
            return folder_path(file.name).value_or("an invalid page path");
    }
    for (const auto& file : reordered)
        if (std::ranges::find(expected, file.name, &written_file::name) == expected.end())
            return folder_path(file.name).value_or("an invalid page path");
    return std::nullopt;
}

void record_document(const std::optional<std::string>& destination, const test_position& position,
                     std::string_view document, shard_report& report) {
    ++report.states;
    report.documents.append(std::as_bytes(std::span(document)));
    report.documents.append(std::as_bytes(std::span("\n", 1)));
    if (!destination)
        return;
    const auto name = std::to_string(position.seed) + "-" + std::to_string(position.edit) + ".json";
    std::ofstream output(std::filesystem::path(*destination) / name, std::ios::binary);
    output.write(document.data(), static_cast<std::streamsize>(document.size()));
    REQUIRE(output.good());
}

struct window_result {
    std::string witness;
    std::string ground_chain;
    std::string roof_expansion;
    bool complete = false;
    std::string_view refusal{};
};

struct window_state {
    window_result old;
    std::string new_digest;
    map_random::incoming_index incoming;
    std::optional<short_digest> reach;
    std::string old_plants;
    map_random::plant_window_digests new_plants;
};

std::string_view known_window_refusal(const map_random::window_refusal& refusal) {
    if (refusal.stage != "window" || !refusal.reason)
        return {};
    if (refusal.reason->reason == refusal_reason::acquisition_incomplete &&
        refusal.status == static_cast<std::uint8_t>(scoped_scene_status::capacity_exceeded) && refusal.capacity &&
        refusal.capacity->reason == refusal_reason::work_capacity_exceeded &&
        refusal.capacity->budget().view() == "MaxPageReads")
        return map_random::page_read_refusal;
    return {};
}

window_result old_window(const map_random::old_map& old, map_random::square square, shard_report& report) {
    ++report.checked_windows;
    try {
        std::string ground_chain, roof_expansion;
        auto witness = old.window(square, &ground_chain, &roof_expansion);
        return {std::move(witness), std::move(ground_chain), std::move(roof_expansion), true};
    } catch (const map_random::window_refusal& refusal) {
        ++report.refused_windows;
        const auto reason = known_window_refusal(refusal);
        if (reason.empty())
            throw;
        ++report.window_refusals[reason];
        return {"refused " + std::to_string(refusal.status) + " " + std::string(reason), {}, {}, false, reason};
    }
}

edit_coverage compare_windows(const map_random::old_map& old, const map_random::pages& pages,
                              std::span<const map_random::square> squares, std::vector<window_state>& previous,
                              const map_random::shape_index& before_shapes, const map_random::shape_index& after_shapes,
                              std::span<const scene_box> occupied, test_position position, bool compare,
                              bool plant_seed, const map_random::map_edit& edit, shard_report& report) {
    edit_coverage coverage;
    for (std::size_t index = 0; index < squares.size(); ++index) {
        position.square = squares[index];
        const square_place place{position.square.x, position.square.z};
        window_state current{old_window(old, position.square, report),
                             pages.window(place),
                             pages.incoming(place),
                             pages.reach_digest(place),
                             {},
                             {}};
        if (plant_seed && current.old.complete) {
            current.old_plants = old.plant_window(position.square);
            current.new_plants = pages.plant_window(place);
        }
        if (compare) {
            if (edit.plant_edit && !edit.moves_plant_owner &&
                (previous[index].incoming != current.incoming || previous[index].reach != current.reach))
                report.remember({position, "a plant-only edit changed incoming or reach digests"});
            const auto changes = map_random::compare_reach(before_shapes, after_shapes, previous[index].incoming,
                                                           current.incoming, previous[index].reach != current.reach);
            report.stale_things += changes.stale_thing;
            for (const auto& [kind, count] : changes.extra_things) {
                report.extra_things += count;
                report.extra_thing_kinds[kind] += count;
            }
            report.stale_reach += changes.stale_reach;
            report.extra_reach += changes.extra_reach;
            if (changes.stale_thing != 0)
                report.remember({position, "an incoming thing changed shape without changing its digest"});
            else if (changes.stale_reach)
                report.remember({position, "the receiving square kept its reach digest after a shape change"});
        }
        if (compare && previous[index].old.complete && current.old.complete) {
            const auto changed_plants = previous[index].old_plants != current.old_plants;
            const auto changed_scene = previous[index].old.witness != current.old.witness;
            const auto changed = changed_plants || changed_scene;
            if (changed_plants) {
                ++report.observed_plant_changes;
                const auto& prior = previous[index].new_plants;
                const auto& next = current.new_plants;
                const auto settings = prior.settings != next.settings;
                const auto density = prior.density != next.density;
                const auto homes = prior.far_homes != next.far_homes;
                const auto rows = prior.rows != next.rows;
                const auto owner = prior.owner_solid != next.owner_solid;
                report.far_home_only += homes && !settings && !density && !rows && !owner;
                std::cout << "plant delta " << format(position) << ' ' << position.operation << " settings=" << settings
                          << " density=" << density << " farHomes=" << homes << " rows=" << rows << " owner=" << owner
                          << '\n';
                REQUIRE_MESSAGE((settings || density || homes || rows || owner),
                                "KE_RANDOM_MAP_REPLAY="
                                    << format(position)
                                    << " format 9 plants changed with every format 10 plant component unchanged");
            }
            auto& completed = report.completed[position.operation];
            ++completed.both_complete;
            if (changed)
                ++completed.changed;
            const auto visible = previous[index].new_digest != current.new_digest;
            if (!changed && previous[index].old.roof_expansion != current.old.roof_expansion) {
                ++report.roof_expansion;
                if (!visible)
                    ++report.roof_expansion_stale;
            } else if (!changed && previous[index].old.ground_chain != current.old.ground_chain) {
                ++report.ground_chain;
                if (!visible)
                    ++report.ground_chain_stale;
            }
            if (changed_scene && !visible) {
                ++report.stale_changes;
                report.remember({position, "format 9 window changed with every format 10 dependency unchanged"});
            }
            if (!changed && visible)
                ++report.extra_changes;
            if (changed)
                ++report.old_changes;
        } else if (compare)
            ++report.unpaired_windows;
        if (compare && map_random::affected_window(occupied, position.square)) {
            if (previous[index].old.complete && current.old.complete)
                coverage.complete = position.square;
            else
                coverage.refused.push_back(
                    {position.square, current.old.complete ? previous[index].old.refusal : current.old.refusal});
        }
        previous[index] = std::move(current);
    }
    return coverage;
}

struct capped_damage_window {
    map_random::square place;
    std::int64_t limit;
    std::int64_t requested;
};

bool caps_already_present(const map_random::old_map& before, std::span<const capped_damage_window> windows) {
    return !windows.empty() && std::ranges::all_of(windows, [&](const capped_damage_window& window) {
        try {
            static_cast<void>(before.window(window.place));
        } catch (const map_random::window_refusal& failure) {
            const auto& capacity = failure.capacity;
            return !known_window_refusal(failure).empty() && capacity && capacity->limit() == window.limit &&
                   capacity->actual_count() == window.requested;
        }
        return false;
    });
}

void check_damage(const map_random::world& world, std::span<const map_random::asset_file> files, test_position position,
                  const std::optional<std::string>& destination, shard_report& report) {
    const auto damaged = map_random::damage(world.rows(), position.seed);
    position.operation = damaged.edit;
    record_document(destination, position, damaged.document, report);
    const map_random::old_map old(damaged.document, files);
    auto old_failure = old.refusal();
    auto places = world.squares();
    if (damaged.probe)
        places.insert(places.begin(), {damaged.probe->first, damaged.probe->second});
    using map_random::damage_answer;
    bool complete_window = false;
    std::vector<capped_damage_window> caps;
    if (!old_failure) {
        for (const auto place : places) {
            try {
                static_cast<void>(old.window(place));
                complete_window = true;
            } catch (const map_random::window_refusal& failure) {
                if (const auto& capacity = failure.capacity; capacity && !known_window_refusal(failure).empty()) {
                    caps.push_back({place, capacity->limit(), capacity->actual_count()});
                    continue;
                }
                old_failure = failure;
                if (damaged.expected != damage_answer::overlapping_rooms ||
                    (failure.reason &&
                     failure.reason->support_status() == static_cast<std::uint8_t>(support_status::ambiguous)))
                    break;
            }
        }
    }
    const auto resting = damaged.expected == damage_answer::resting_transfer ||
                         damaged.expected == damage_answer::resting_transform ||
                         damaged.expected == damage_answer::retired_attachment;
    const auto unchanged_limit = resting && !damaged.legacy_control && !old_failure && !complete_window &&
                                 caps.size() == places.size() &&
                                 caps_already_present(map_random::old_map(world.document(), files, old.models()), caps);
    folder_budget budget;
    const auto result = convert_folder(old.map(), old.models(), budget,
                                       resting ? convert_work::write_only : convert_work::write_and_check);
    const auto* failure = std::get_if<convert_failure>(&result);
    std::string outcome(damaged.edit);
    outcome.append(" old=");
    outcome.append(old_failure && old_failure->reason ? reason_name(old_failure->reason->reason)
                   : unchanged_limit                  ? "not answerable (unchanged MaxPageReads)"
                                                      : "ready");
    outcome.append(" pages=");
    if (!failure)
        outcome.append("accepted");
    else if (failure->reason)
        outcome.append(reason_name(*failure->reason));
    else if (failure->fault == convert_fault::missing_target)
        outcome.append("missing_target");
    else
        outcome.append(std::to_string(static_cast<unsigned>(failure->fault)));
    ++report.damaged[outcome];

    if (resting) {
        if (old_failure || (!complete_window && !unchanged_limit))
            throw seed_failure{position, old_failure ? format_old_refusal(*old_failure)
                                                     : "no format 9 window accepted the resting row"};
        if (failure)
            throw seed_failure{position, describe_failure(*failure)};
        const auto& converted = std::get<converted_folder>(result);
        if (const auto issue = map_random::check_resting(damaged, converted))
            throw seed_failure{position, std::string(*issue)};
        compare_links(old, converted, position, report);
    } else if (damaged.expected == damage_answer::dead_name) {
        const auto actual =
            old_failure && old_failure->reason ? std::optional(old_failure->reason->reason) : std::nullopt;
        const auto old_agrees = damaged.legacy_accepts_dead_name ? !old_failure && complete_window
                                                                 : actual == refusal_reason::reference_missing;
        if (!old_agrees)
            throw seed_failure{position, old_failure ? format_old_refusal(*old_failure)
                                                     : "format 9 accepted a dead name it should refuse"};
        if (!failure || failure->fault != convert_fault::missing_target || !failure->target ||
            failure->target->kind.view() != damaged.target_kind || failure->target->name.view() != damaged.target)
            throw seed_failure{position, failure ? describe_failure(*failure) : "format 10 accepted a dead name"};
    } else {
        const auto expected = damaged.expected == damage_answer::duplicate_marker
                                  ? refusal_reason::marker_name_duplicate
                                  : refusal_reason::support_unresolved;
        const auto actual =
            old_failure && old_failure->reason ? std::optional(old_failure->reason->reason) : std::nullopt;
        if (!actual || (*actual != expected && !(expected == refusal_reason::support_unresolved &&
                                                 *actual == refusal_reason::marker_support_unresolved)))
            throw seed_failure{position, "format 9 did not refuse the hand edit for its expected reason"};
        if (!failure || failure->reason != expected)
            throw seed_failure{position, failure ? describe_failure(*failure)
                                                 : "format 10 accepted the deliberately refused edit"};
    }
}

void count_required_edit(const test_position& position, bool changed, const edit_coverage& coverage,
                         shard_report& report) {
    const auto& allowances = map_random::accepted_edit_refusals;
    const auto found = std::ranges::find_if(allowances, [&](const auto& allowance) {
        return allowance.seed == position.seed && allowance.edit == position.edit;
    });
    auto& counts = report.required_edits[position.operation];
    ++counts.seen;
    if (found == allowances.end() && changed) {
        ++counts.changed;
        return;
    }
    if (found != allowances.end() && !changed && !coverage.complete &&
        std::ranges::equal(found->windows, coverage.refused)) {
        ++report.excused_edits;
        ++counts.refused;
        counts.refused_windows += coverage.refused.size();
        return;
    }
    auto failed = position;
    if (coverage.complete)
        failed.square = *coverage.complete;
    else if (!coverage.refused.empty())
        failed.square = coverage.refused.front().place;
    throw seed_failure{failed, found == allowances.end()
                                   ? "the edit did not change a complete window of its old or new shape"
                                   : "the edit did not use its exact window refusal allowance"};
}

void run_seed(const map_random::row& sample, const map_random::linked_prefabs& prefabs, std::uint64_t seed,
              const std::optional<replay_case>& only, const std::optional<std::string>& destination,
              shard_report& report) {
    const auto* models = prefabs.for_seed(seed);
    const auto files =
        models ? std::span<const map_random::asset_file>(models->files) : std::span<const map_random::asset_file>();
    map_random::world map(sample, seed, models);
    const auto replay_square = only ? std::array{only->square} : std::array{map_random::square{}};
    const auto squares =
        only ? std::span<const map_random::square>(replay_square) : std::span<const map_random::square>(map.squares());
    auto previous = std::vector<window_state>(squares.size());
    map_random::shape_index previous_shapes;
    map_random::digest_snapshot previous_digests;
    std::string previous_document;
    std::shared_ptr<const scene_generation> previous_scene;
    std::shared_ptr<const verified_assets> verified;
    if (only) {
        REQUIRE(only->edit <= map.edit_count() + 1);
        REQUIRE(std::ranges::find(map.squares(), only->square) != map.squares().end());
    }
    const auto last = only ? std::min(only->edit, map.edit_count()) : map.edit_count();
    const auto before_deletions = map.edit_count() - (seed % 8 == 7 ? 2 : 1);
    test_position position{seed};
    for (; position.edit <= last; ++position.edit) {
        map_random::map_edit applied{};
        if (position.edit != 0) {
            applied = map.edit();
            position.operation = applied.name;
            ++report.edits[position.operation];
        }
        if (only && (only->edit > last || position.edit + 1 < last))
            continue;
        CAPTURE(seed);
        CAPTURE(position.edit);
        CAPTURE(position.operation);
        map_random::count_rows(map.rows(), report.authored);
        auto text = map.document();
        record_document(destination, position, text, report);
        try {
            const map_random::old_map old(text, files, verified);
            verified = old.models();
            if (const auto& refusal = old.refusal())
                throw seed_failure{position, format_old_refusal(*refusal)};
            const auto work = position.edit == map.edit_count() || position.edit == before_deletions
                                  ? convert_work::write_and_check
                                  : convert_work::write_only;
            const auto converted = convert(old.map(), old.models(), position, report, work);
            const auto target = !only || position.edit == last;
            if (target) {
                compare_links(old, converted, position, report);
                if (position.edit == 0)
                    if (const auto issue = map_random::check_page_contracts(converted.files))
                        throw seed_failure{position, std::string(*issue)};
            }
            const map_random::pages pages(converted.files, old.models());
            const auto scene = old.generation();
            REQUIRE(scene != nullptr);
            auto shapes = map_random::authored_shapes(map.rows(), *scene);
            const auto changed_before = applied.plant_edit ? report.observed_plant_changes : report.old_changes;
            const auto occupied =
                previous_scene ? map_random::edit_bounds(*previous_scene, *scene, applied) : std::vector<scene_box>{};
            const auto coverage =
                compare_windows(old, pages, squares, previous, previous_shapes, shapes, occupied, position,
                                position.edit != 0 && target, map.plant_edits(), applied, report);
            auto digests = pages.edit_digests();
            if (position.edit != 0 && target && text != previous_document)
                if (const auto failure = map_random::check_edit_digests(applied, previous_digests, digests)) {
                    auto failed = position;
                    failed.square = squares.front();
                    if (failure->home) {
                        const map_random::square home{failure->home->first, failure->home->second};
                        if (std::ranges::find(squares, home) != squares.end())
                            failed.square = home;
                    }
                    report.remember({failed, failure->detail});
                }
            previous_digests = std::move(digests);
            previous_document = std::move(text);
            previous_shapes = std::move(shapes);
            previous_scene = scene;
            if (!only && applied.must_change) {
                const auto changed =
                    (applied.plant_edit ? report.observed_plant_changes : report.old_changes) != changed_before;
                count_required_edit(position, changed, coverage, report);
            }
            if (!target)
                continue;
            auto reopened = open_map::from_memory(map.permuted_document(seed + position.edit));
            if (const auto* refusal = std::get_if<khaoz::worlddata::map::refusal>(&reopened))
                throw seed_failure{position,
                                   "format 9 refused reordered rows with " + std::string(reason_name(refusal->reason))};
            const auto& reordered = *std::get<std::unique_ptr<open_map>>(reopened);
            const auto alternate = convert(reordered, old.models(), position, report);
            if (auto file = different_file(converted.files, alternate.files))
                throw seed_failure{position, "a permutation of unordered rows changed " + *file};
        } catch (const map_random::window_refusal& failure) {
            if (const auto at = failure.at)
                position.square = *at;
            throw seed_failure{position, format_old_refusal(failure)};
        }
    }
    if (!only || only->edit == position.edit) {
        try {
            check_damage(map, files, position, destination, report);
        } catch (const map_random::window_refusal& failure) {
            if (const auto at = failure.at)
                position.square = *at;
            throw seed_failure{position, format_old_refusal(failure)};
        }
    }
}

void print_report(const shard_report& report, std::uint64_t first, std::uint64_t last,
                  std::chrono::milliseconds elapsed) {
    std::cout << "map seeds " << first << "-" << last << " states=" << report.states << " elapsedMs=" << elapsed.count()
              << " documentsSha256=" << hex_text(report.documents.digest()) << " changedWindows=" << report.old_changes
              << " extraInvalidations=" << report.extra_changes << " windows=" << report.checked_windows
              << " changedPlantWindows=" << report.observed_plant_changes
              << " farPlantHomeOnly=" << report.far_home_only << " staleThingDigests=" << report.stale_things
              << " extraThingDigests=" << report.extra_things << " staleReachDigests=" << report.stale_reach
              << " extraReachDigests=" << report.extra_reach << " refusedWindows=" << report.refused_windows
              << " unpairedWindows=" << report.unpaired_windows << " staleWindows=" << report.stale_changes
              << " groundChain=" << report.ground_chain << " groundChainWithoutPageChange=" << report.ground_chain_stale
              << " roofExpansion=" << report.roof_expansion
              << " roofExpansionWithoutPageChange=" << report.roof_expansion_stale
              << " followedNames=" << report.followed_names << " failedSeeds=" << report.failed_seeds.size();
    for (std::size_t index = 0; index < check_kind_names.size(); ++index)
        std::cout << ' ' << check_kind_names[index] << '=' << report.facts[index].equal << '/' << report.links[index];
    for (const auto& [kind, count] : report.authored)
        std::cout << " authored(" << kind << ")=" << count;
    for (const auto& [reason, count] : report.refusals)
        std::cout << " refused(" << reason << ")=" << count;
    for (const auto& [reason, count] : report.window_refusals)
        std::cout << " windowRefused(" << reason << ")=" << count;
    for (const auto& [reason, count] : report.damaged)
        std::cout << " damage(" << reason << ")=" << count;
    for (const auto& [edit, count] : report.completed)
        std::cout << " completeWindows(" << edit << ")=" << count.both_complete << '/' << count.changed;
    for (const auto& [edit, count] : report.edits)
        std::cout << " edits(" << edit << ")=" << count;
    for (const auto& [kind, count] : report.extra_thing_kinds)
        std::cout << " extraThing(" << kind << ")=" << count;
    for (const auto& [edit, count] : report.required_edits)
        std::cout << " requiredEdits(" << edit << ")=" << count.changed << '/' << count.seen << " editsRefused(" << edit
                  << ")=" << count.refused << " touchedWindowsRefused(" << edit << ")=" << count.refused_windows;
    for (const auto& failure : report.errors)
        std::cout << " red(" << format(failure.position) << ", " << failure.position.operation
                  << ")=" << failure.what();
    std::cout << '\n';
}

TEST_CASE("a strip of touching ground patches reaches the record depth limit" *
          doctest::test_suite("map_random_contracts")) {
    const auto sample = map_random::row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    const map_random::old_map strip(map_random::ground_strip(sample).json());
    try {
        static_cast<void>(strip.window({0, -1}));
    } catch (const map_random::window_refusal& failure) {
        if (const auto& reason = failure.reason) {
            CHECK(reason->reason == refusal_reason::work_capacity_exceeded);
            CHECK(reason->budget().view() == "MaxRecordDepth");
            CHECK(reason->actual_count() == 9);
            CHECK(reason->limit() == 8);
            return;
        }
    }
    FAIL("The ground strip did not give a typed refusal");
}

void run_shard(std::uint64_t shard) {
    const auto only = replay();
    if (only)
        REQUIRE_MESSAGE(only->seed % shard_count == shard, "select the part for the replay seed");
    const auto sample = map_random::row::read(map_prefab_inventory_trace::file("fixtures/map/maps/yard/whole.json"));
    const map_random::linked_prefabs prefabs;
    const auto destination = map_trace::environment("KE_RANDOM_MAP_DUMP");
    const auto first = only ? only->seed : first_seed + shard;
    const auto last = only ? first : first + shard_count * (seeds_per_shard - 1);
    shard_report report;
    const auto start = std::chrono::steady_clock::now();
    for (auto seed = first; seed <= last; seed += shard_count) {
        try {
            run_seed(sample, prefabs, seed, only, destination, report);
        } catch (seed_failure& failure) {
            report.remember(std::move(failure));
        }
        if (seed == last)
            break;
    }
    print_report(report, first, last,
                 std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - start));
    CHECK((report.checked_windows > 0 || (only && !report.damaged.empty())));
    if (!only) {
        CHECK_MESSAGE(report.refused_windows == (shard == 3 ? 42 : 0),
                      report.refused_windows << " of " << report.checked_windows << " regular windows refused");
        CHECK(report.excused_edits == (shard == 3 ? map_random::accepted_edit_refusals.size() : 0));
        CHECK(hex_text(report.documents.digest()) == map_random::document_hashes.at(shard));
    }
    CHECK(report.extra_reach == 0);
    for (const auto& [edit, count] : report.required_edits)
        CHECK_MESSAGE(count.changed > 0, edit << " never changed a complete format 9 window");
    for (const auto& failure : report.errors)
        CHECK_MESSAGE(false, "KE_RANDOM_MAP_REPLAY=" << format(failure.position) << " " << failure.position.operation
                                                     << " " << std::string_view(failure.what()));
}

} // namespace

TEST_CASE("map edits shard 0" * doctest::test_suite("map_random_seeds")) { run_shard(0); }
TEST_CASE("map edits shard 1" * doctest::test_suite("map_random_seeds")) { run_shard(1); }
TEST_CASE("map edits shard 2" * doctest::test_suite("map_random_seeds")) { run_shard(2); }
TEST_CASE("map edits shard 3" * doctest::test_suite("map_random_seeds")) { run_shard(3); }
