#include "square_store.hpp"

#include "find_folder_name.hpp"
#include "folder_refusal.hpp"
#include "folder_square_plants.hpp"

#include <algorithm>
#include <cstdint>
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
        return pieces_.take<Content>({name, file, map.map().start().settings.sha256}, budget, read);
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

piece_key square_store::ground_key(const map_folder& map, const square_entry& square) noexcept {
    return {{folder_kind::ground, square.place}, square.ground, map.start().settings.sha256, square.things};
}

folder_answer<held_piece<square_ground>> square_store::cached_ground(const map_folder& map, const square_entry& square,
                                                                     folder_budget& budget) const noexcept {
    const folder_file name{folder_kind::ground, square.place};
    auto answer = folder_guarded(name, [&]() -> folder_answer<held_piece<square_ground>> {
        auto decoded = decoded_.find<square_ground>(ground_key(map, square));
        if (!decoded)
            return held_piece<square_ground>{};
        const auto cost = decoded->source_cost;
        return held_piece<square_ground>(std::move(decoded), cost, budget);
    });
    if (auto* failure = std::get_if<folder_failure>(&answer);
        failure != nullptr && failure->fault == folder_fault::over_budget)
        failure->expected = square.ground;
    return answer;
}

folder_answer<held_piece<plants_piece>> square_store::plants(const opened_folder& map, square_place region,
                                                             const settings_layer& layer, const file_ref& file,
                                                             folder_budget& budget) const noexcept {
    const folder_file name{folder_kind::plants, region, layer.number};
    return take<plants_piece>(map, name, file, budget, [&](folder_budget& own) {
        return read_region_plants(taken(map.map().read(name, file, own)), name, file, map.map().start().map_id, layer,
                                  own);
    });
}

folder_answer<std::vector<name_home>> square_store::find_name(const opened_folder& map, std::string_view name,
                                                              folder_budget& budget) const noexcept {
    const auto& start = map.map().start();
    return find_folder_name(name, start.id_buckets, budget, [&](std::int64_t number) {
        const auto id = std::ranges::lower_bound(start.ids, number, {}, &numbered_file::n);
        const auto file = id != start.ids.end() && id->n == number ? std::optional(id->file) : std::nullopt;
        return take<ids_page>(map, {folder_kind::ids, {}, number}, file, budget,
                              [&](folder_budget& own) { return *taken(map.map().ids(number, own)); });
    });
}

} // namespace khaoz::worlddata::map
