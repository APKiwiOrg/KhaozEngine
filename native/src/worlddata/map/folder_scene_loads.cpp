#include "folder_scene_loads.hpp"

#include "folder_refusal.hpp"
#include "refusal_error.hpp"

#include <new>
#include <string>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

held_piece<opened_folder> open_window(const std::shared_ptr<const folder_library>& library, folder_budget& budget) {
    if (!library)
        throw folder_refused({folder_fault::missing_target, {folder_kind::world}});
    auto answer = library->open(budget);
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        throw folder_refused(*failure);
    return std::get<held_piece<opened_folder>>(std::move(answer));
}

} // namespace

folder_scene_loads::folder_scene_loads(std::string_view directory, std::shared_ptr<const verified_assets> assets,
                                       std::uint64_t limit)
    : folder_scene_loads(std::make_shared<const folder_library>(std::string(directory), std::move(assets)), limit) {}

folder_scene_loads::folder_scene_loads(std::shared_ptr<const folder_library> library, std::uint64_t limit)
    : budget_(limit), library_(std::move(library)), opened_(open_window(library_, budget_)), map_(opened_->map()),
      revision_room_(std::in_place, budget_, map_.start().revision.bytes),
      squares_(*opened_, library_->squares(), budget_), reading_(squares_, budget_),
      rows_(map_, *opened_->root(), reading_, budget_), records_(rows_, reading_, budget_),
      chunks_(map_, *opened_->root(), opened_->models()->graph(), reading_, budget_),
      owners_(rows_, chunks_, reading_, opened_->root(), opened_->models(), opened_->world_digest(), budget_),
      plants_(rows_, owners_, chunks_, reading_, budget_) {}

void folder_scene_loads::end() noexcept {
    if (std::exchange(ended_, true) || end_)
        return;
    const auto changed = recheck_revision();
    revision_room_.reset();
    const auto finished = folder_guarded({folder_kind::world}, [&]() -> folder_answer<bool> {
        if (changed)
            return *changed;
        reading_.keep_reach();
        return true;
    });
    if (const auto* failure = std::get_if<folder_failure>(&finished)) {
        try {
            end_ = window_end(*failure);
        } catch (const std::bad_alloc&) {
            end_ = scene_refused{scene_status::out_of_memory, refusal(reason::out_of_memory)};
        }
    }
}

std::optional<folder_failure> folder_scene_loads::recheck_revision() const noexcept {
    folder_budget reserved(map_.start().revision.bytes);
    return opened_->superseded(reserved);
}

scene_refused folder_scene_loads::end_load(const folder_failure& failure) {
    if (end_)
        return *end_;
    if (!ended_)
        if (const auto changed = recheck_revision(); changed && changed->fault == folder_fault::newer_revision)
            return end_with(window_end(*changed));
    return end_with(window_end(failure));
}

scene_refused folder_scene_loads::end_with(scene_refused reason) {
    if (!end_) {
        end_ = std::move(reason);
        revision_room_.reset();
    }
    return *end_;
}

refusal folder_scene_loads::no_room() {
    const auto stopped = end_load({folder_fault::over_budget, {folder_kind::world}});
    return stopped.detail.value_or(refusal(reason::work_capacity_exceeded).budget("MaxFolderBytes"));
}

scene_refused folder_scene_loads::window_end(const folder_failure& failure) {
    const auto named = [&](refusal detail) {
        if (const auto path = folder_path(failure.file))
            detail.path(std::string_view(*path));
        return detail;
    };
    switch (failure.fault) {
    case folder_fault::newer_revision:
        return {scene_status::stale, refusal(reason::document_stale_window).path(std::string_view("world.jsonl"))};
    case folder_fault::over_budget:
        return {scene_status::capacity_exceeded,
                named(refusal(reason::work_capacity_exceeded).budget("MaxFolderBytes"))};
    case folder_fault::out_of_memory:
        return {scene_status::out_of_memory, refusal(reason::out_of_memory)};
    case folder_fault::missing:
    case folder_fault::rebuild_needed:
        return {scene_status::missing, named(refusal(reason::storage_read_changed))};
    default:
        return {scene_status::corrupt, named(refusal(reason::storage_read_changed))};
    }
}

void folder_scene_loads::before_load() {
    if (ended_)
        throw end_with({scene_status::invalid, refusal(reason::prefab_state_unreadable).operation("FolderLoad")});
}

void folder_scene_loads::prepare_once(const scene_box& box) {
    if (counts_.windows != 0)
        return;
    guarded([&] {
        before_load();
        ++counts_.windows;
        if (const auto failure = squares_.load_touched(squares_touched(box)))
            throw folder_refused(*failure);
        return true;
    });
}

void folder_scene_loads::load(const not_loaded& missing) {
    before_load();
    ++counts_.rounds;
    const auto require = [](const std::optional<folder_failure>& failure) {
        if (failure)
            throw folder_refused(*failure);
    };
    for (const auto square : missing.squares) {
        if (squares_.state(square) != square_state::not_loaded)
            continue;
        ++counts_.single;
        require(squares_.load(square));
    }
    for (const auto square : missing.reach) {
        if (reading_.reach_read(square))
            continue;
        ++counts_.single;
        require(squares_.load_reach(square));
    }
    for (const auto& name : missing.names) {
        ++counts_.single;
        ++counts_.names;
        auto homes = library_->squares().find_name(*opened_, name, budget_);
        if (const auto* failure = std::get_if<folder_failure>(&homes))
            throw folder_refused(*failure);
        rows_.add_name(name, std::get<std::vector<name_home>>(std::move(homes)));
    }
    for (const auto& [region, layer] : missing.plants) {
        ++counts_.plants;
        require(squares_.load_plants_of(region, layer));
    }
    require(squares_.check_numbers());
}

} // namespace khaoz::worlddata::map
