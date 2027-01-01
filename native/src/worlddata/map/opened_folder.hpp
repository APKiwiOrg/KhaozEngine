#pragma once

#include "folder_row_form.hpp"
#include "held_piece.hpp"
#include "map_folder.hpp"
#include "map_root.hpp"

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// One revision of a map folder with everything that each of its windows needs once. It never changes, so the windows
/// of all threads share it.
class opened_folder {
    /// Only open can make one.
    struct opening {
        explicit opening() = default;
    };

  public:
    opened_folder(opening, folder_source source, map_folder map, std::shared_ptr<const verified_assets> models,
                  folder_budget& budget);
    /// Reads the map that stands in the folder now and compares its models with these, because the boxes on its pages
    /// are right for no others. It takes no more than the limit.
    [[nodiscard]] static folder_answer<std::shared_ptr<const opened_folder>>
    open(std::string_view directory, std::shared_ptr<const verified_assets> models, std::uint64_t limit) noexcept;
    [[nodiscard]] static folder_answer<std::shared_ptr<const opened_folder>>
    open(std::string_view directory, std::shared_ptr<const verified_assets> models, folder_budget& parent) noexcept;

    [[nodiscard]] const map_folder& map() const noexcept { return map_; }
    [[nodiscard]] const std::shared_ptr<const map_root>& root() const noexcept { return root_; }
    [[nodiscard]] const row_form& form() const noexcept { return form_; }
    [[nodiscard]] const std::shared_ptr<const verified_assets>& models() const noexcept { return models_; }
    /// The digest of everything that the map says.
    [[nodiscard]] std::string_view world_digest() const noexcept { return world_digest_; }
    [[nodiscard]] const share_cost& cost() const noexcept { return cost_; }

    /// What a window asks at its end: newer_revision when a save has put another start page there since the opening.
    [[nodiscard]] std::optional<folder_failure> superseded(folder_budget& budget) const noexcept;

  private:
    folder_source source_;
    map_folder map_;
    std::shared_ptr<const verified_assets> models_;
    std::shared_ptr<const map_root> root_;
    row_form form_;
    std::string world_digest_;
    share_cost cost_;
};

} // namespace khaoz::worlddata::map
