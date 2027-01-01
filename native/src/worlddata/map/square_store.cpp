#include "square_store.hpp"

#include "folder_refusal.hpp"

#include <optional>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

template <typename Value> Value taken(folder_answer<Value>&& answer) {
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        throw folder_refused(*failure);
    return std::get<Value>(std::move(answer));
}

} // namespace

template <typename Content, typename Read>
folder_answer<held_piece<Content>> square_store::take(const opened_folder& map, const folder_file& name,
                                                      const std::optional<file_ref>& file, folder_budget& budget,
                                                      const Read& read) const noexcept {
    auto answer = folder_guarded(name, [&]() -> folder_answer<held_piece<Content>> {
        if (!file)
            return held_piece<Content>{};
        return pieces_.take<Content>({name, *file, map.map().start().settings.sha256}, budget, read);
    });
    // How far the reading came says whether a neighbour was there, so a window without room hears the name alone.
    if (auto* failure = std::get_if<folder_failure>(&answer);
        failure != nullptr && failure->fault == folder_fault::over_budget)
        *failure = {folder_fault::over_budget, name, file};
    return answer;
}

folder_answer<held_piece<region_page>> square_store::region(const opened_folder& map, square_place region,
                                                            folder_budget& budget) const noexcept {
    const auto* entry = map.map().start().region(region);
    return take<region_page>(map, {folder_kind::region, region}, entry == nullptr ? std::nullopt : entry->region,
                             budget, [&](folder_budget& own) { return *taken(map.map().region(region, own)); });
}

folder_answer<held_piece<reach_page>> square_store::reach(const opened_folder& map, square_place region,
                                                          folder_budget& budget) const noexcept {
    const auto* entry = map.map().start().region(region);
    return take<reach_page>(map, {folder_kind::reach, region}, entry == nullptr ? std::nullopt : entry->reach, budget,
                            [&](folder_budget& own) { return *taken(map.map().reach(region, own)); });
}

folder_answer<held_piece<things_piece>> square_store::things(const opened_folder& map, const square_entry& square,
                                                             folder_budget& budget) const noexcept {
    const folder_file name{folder_kind::things, square.place};
    return take<things_piece>(map, name, square.things, budget, [&](folder_budget& own) {
        return read_things_piece(taken(map.map().read(name, *square.things, own)), square.place,
                                 map.map().start().map_id, map.form(), own);
    });
}

folder_answer<held_piece<ground_piece>> square_store::ground(const opened_folder& map, const square_entry& square,
                                                             folder_budget& budget) const noexcept {
    const folder_file name{folder_kind::ground, square.place};
    return take<ground_piece>(map, name, square.ground, budget, [&](folder_budget& own) {
        return read_ground_piece(taken(map.map().read(name, *square.ground, own)), square.place,
                                 map.map().start().map_id, own);
    });
}

} // namespace khaoz::worlddata::map
