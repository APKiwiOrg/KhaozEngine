#include "folder_scene_loads.hpp"

#include "folder_refusal.hpp"
#include "folder_root.hpp"
#include "refusal_error.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

map_folder opened(std::string_view directory, folder_budget& budget) {
    auto answer = map_folder::open(directory, budget);
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        throw folder_refused(*failure);
    return std::get<map_folder>(std::move(answer));
}

} // namespace

folder_scene_loads::folder_scene_loads(std::string_view directory, std::shared_ptr<const verified_assets> assets,
                                       std::uint64_t limit)
    : budget_(limit), assets_(std::move(assets)), map_(opened(directory, budget_)),
      root_(root_of_settings(map_.settings(), budget_)), world_digest_(map_.world_digest()), squares_(map_, budget_),
      reading_(squares_, budget_), rows_(map_, *root_, *assets_, reading_, budget_) {}

scene_refused folder_scene_loads::end_with(scene_refused reason) {
    if (!end_)
        end_ = std::move(reason);
    return *end_;
}

refusal folder_scene_loads::no_room() {
    auto detail = refusal(reason::work_capacity_exceeded).budget("MaxFolderBytes");
    static_cast<void>(end_with({scene_status::capacity_exceeded, detail}));
    return detail;
}

scene_refused folder_scene_loads::window_end(const folder_failure& failure) {
    const auto named = [&](refusal detail) {
        if (const auto path = folder_path(failure.file))
            detail.path(std::string_view(*path));
        return detail;
    };
    switch (failure.fault) {
    case folder_fault::newer_revision:
        return {scene_status::stale, named(refusal(reason::document_stale_window))};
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
    const auto window = squares_touched(box);
    // Each patch under the window is read in a search of its own, which takes in the patches beside it. What stands
    // further out comes when somebody asks.
    constexpr std::int32_t lowest = -32768, highest = 32767;
    const square_window around{{std::max(window.first.x - 1, lowest), std::max(window.first.z - 1, lowest)},
                               {std::min(window.last.x + 1, highest), std::min(window.last.z + 1, highest)}};
    guarded([&] {
        before_load();
        ++counts_.windows;
        if (const auto failure = squares_.load(window, around))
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
        auto homes = map_.find_name(name, budget_);
        if (const auto* failure = std::get_if<folder_failure>(&homes))
            throw folder_refused(*failure);
        rows_.add_name(name, std::get<std::vector<name_home>>(std::move(homes)));
    }
}

} // namespace khaoz::worlddata::map
