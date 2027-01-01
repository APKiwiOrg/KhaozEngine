#include "opened_folder.hpp"

#include "folder_refusal.hpp"
#include "folder_root.hpp"

#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

template <typename Value> Value taken(folder_answer<Value>&& answer) {
    if (const auto* failure = std::get_if<folder_failure>(&answer))
        throw folder_refused(*failure);
    return std::get<Value>(std::move(answer));
}

row_form form_of(const folder_settings& settings, folder_budget& budget) {
    budget_scope charged(budget);
    // The texts are parts of map.json, and each is built once more.
    if (!budget.charge(2 * settings.retained_bytes()))
        throw budget_exceeded{};
    row_form form(settings.members());
    charged.keep(form.retained_bytes());
    return form;
}

std::string digest_of(const map_folder& map, folder_budget& budget) {
    // A digest is written as text for every region, and the whole list once more for the hash.
    constexpr std::uint64_t region_row = 512;
    const budget_room room(budget, map.start().regions.size() * region_row);
    return map.world_digest();
}

} // namespace

opened_folder::opened_folder(opening, folder_source source, map_folder map,
                             std::shared_ptr<const verified_assets> models, folder_budget& budget)
    : source_(std::move(source)), map_(std::move(map)), models_(std::move(models)),
      root_(root_of_settings(map_.settings(), budget)), form_(form_of(map_.settings(), budget)),
      world_digest_(digest_of(map_, budget)) {
    if (const auto failure = map_.check_models(*models_, budget))
        throw folder_refused(*failure);
    if (!budget.charge(sizeof(opened_folder) + world_digest_.capacity()))
        throw budget_exceeded{};
    cost_ = {budget.used(), budget.peak()};
}

folder_answer<std::shared_ptr<const opened_folder>> opened_folder::open(std::string_view directory,
                                                                        std::shared_ptr<const verified_assets> models,
                                                                        std::uint64_t limit) noexcept {
    folder_budget budget(limit);
    return open(directory, std::move(models), budget);
}

folder_answer<std::shared_ptr<const opened_folder>> opened_folder::open(std::string_view directory,
                                                                        std::shared_ptr<const verified_assets> models,
                                                                        folder_budget& parent) noexcept {
    return folder_guarded({folder_kind::world}, [&]() -> folder_answer<std::shared_ptr<const opened_folder>> {
        if (!models)
            return folder_failure{folder_fault::missing_target, {folder_kind::models}};
        auto budget = folder_budget::nested(parent);
        auto source = taken(folder_source::open(directory));
        auto map = taken(map_folder::open(directory, budget));
        return std::make_shared<const opened_folder>(opening{}, std::move(source), std::move(map), std::move(models),
                                                     budget);
    });
}

std::optional<folder_failure> opened_folder::superseded(folder_budget& budget) const noexcept {
    const auto changed = source_.start_changed(map_.start().revision, budget);
    if (const auto* unknown = std::get_if<folder_failure>(&changed))
        return *unknown;
    const auto* newer = std::get_if<bool>(&changed);
    if (newer == nullptr || !*newer)
        return std::nullopt;
    return folder_failure{folder_fault::newer_revision, {folder_kind::world}, map_.start().revision};
}

} // namespace khaoz::worlddata::map
