#include "folder_child_links.hpp"

#include "prefab_walk.hpp"
#include "refusal_error.hpp"

#include "../json/token_reader.hpp"

#include <algorithm>
#include <array>
#include <exception>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array<std::pair<std::string_view, thing_kind>, 10> child_kinds{{{"Placement", thing_kind::placement},
                                                                               {"Surface", thing_kind::surface},
                                                                               {"Record", thing_kind::record},
                                                                               {"WaterMedium", thing_kind::medium},
                                                                               {"WaterBody", thing_kind::water},
                                                                               {"Light", thing_kind::light},
                                                                               {"Marker", thing_kind::marker},
                                                                               {"RoofLink", thing_kind::roof_link},
                                                                               {"RoofGroup", thing_kind::roof_group},
                                                                               {"Storey", thing_kind::storey}}};

/// Carries what the work throws over the walk, which lets nothing through.
struct carried_work {
    const std::function<void(const child_link&)>& work;
    std::exception_ptr thrown{};

    void give(std::string_view kind, std::string_view id, const std::optional<record_ref>& record) noexcept {
        if (thrown)
            return;
        try {
            const auto of_record = record && kind == "Record";
            work({kind_of_child(kind), id, of_record ? std::optional(record->anchor) : std::nullopt});
        } catch (...) {
            thrown = std::current_exception();
        }
    }
};

} // namespace

thing_kind kind_of_child(std::string_view name) {
    const auto rows = std::span(child_kinds);
    const auto found = std::ranges::find(rows, name, &std::pair<std::string_view, thing_kind>::first);
    if (found == rows.end())
        throw json::read_error{};
    return found->second;
}

void each_child_link(const prefab_child& child, const std::function<void(const child_link&)>& work) {
    carried_work carried{work};
    const auto failure = walk_prefab_child(
        child, {&carried, [](void* context, const prefab_occurrence& found) noexcept -> std::optional<refusal> {
                    static_cast<carried_work*>(context)->give(found.kind, found.id, found.record);
                    return std::nullopt;
                }});
    walk_prefab_annotations(child, {&carried, [](void* context, const prefab_reference& found) noexcept {
                                        static_cast<carried_work*>(context)->give(found.kind, found.id, std::nullopt);
                                    }});
    if (carried.thrown)
        std::rethrow_exception(carried.thrown);
    if (failure)
        reject(*failure);
}

} // namespace khaoz::worlddata::map
