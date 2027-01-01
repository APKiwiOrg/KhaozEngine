#pragma once

#include "opened_folder.hpp"
#include "square_store.hpp"

#include <memory>
#include <mutex>
#include <string>

namespace khaoz::worlddata::map {

/// One map folder for all its windows, on any thread. The caller owns it. It keeps the newest revision that a window
/// has opened, and no square. Revisions and pieces that windows hold may outlive it.
class folder_library {
  public:
    folder_library(std::string directory, std::shared_ptr<const verified_assets> models)
        : directory_(std::move(directory)), models_(std::move(models)) {}

    /// The map that stands in the folder now, for a window that begins. The budget of the window pays for all of it.
    [[nodiscard]] folder_answer<held_piece<opened_folder>> open(folder_budget& budget) const noexcept;
    [[nodiscard]] const square_store& squares() const noexcept { return squares_; }

  private:
    [[nodiscard]] std::shared_ptr<const opened_folder> newest() const;
    /// Whether the start page in the folder has these bytes. Anything else, a failure too, is for the opening to tell.
    [[nodiscard]] bool stands(const file_ref& revision, folder_budget& budget) const noexcept;

    const std::string directory_;
    const std::shared_ptr<const verified_assets> models_;
    square_store squares_;
    mutable std::mutex mutex_;
    mutable std::shared_ptr<const opened_folder> newest_;
};

} // namespace khaoz::worlddata::map
