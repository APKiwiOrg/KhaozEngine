#pragma once

#include "folder_budget.hpp"
#include "folder_name_pages.hpp"
#include "folder_pages.hpp"
#include "folder_settings.hpp"
#include "folder_source.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

class verified_assets;

/// Where something with a name stands.
struct name_home {
    square_place square;
    thing_kind kind;
    /// Nothing alive has this name.
    bool kept;

    bool operator==(const name_home&) const = default;
};

/// A map of format 10 that is open for reading. It holds the start page and the settings and nothing of any square.
class map_folder {
  public:
    /// Reads the start page and the settings, and no other file. The budget keeps the charge for retained_bytes.
    [[nodiscard]] static folder_answer<map_folder> open(std::string_view directory, folder_budget& budget) noexcept;

    [[nodiscard]] const start_page& start() const noexcept { return start_; }
    [[nodiscard]] const folder_settings& settings() const noexcept { return settings_; }
    [[nodiscard]] std::string world_digest() const;
    /// What has been read of the folder since the opening began.
    [[nodiscard]] folder_reads reads() const noexcept { return source_.reads(); }
    /// The files so far that still had the name of a save. A save or a rebuild has to finish them.
    [[nodiscard]] std::uint32_t staged_files() const noexcept { return source_.staged_files(); }
    [[nodiscard]] std::uint64_t retained_bytes() const noexcept;
    /// Whether nobody has compared the models yet, or the last comparison found a difference. The map is open and whole
    /// either way.
    [[nodiscard]] bool models_unchecked() const noexcept { return models_unchecked_; }
    /// Compares `kemap/model-boxes/1` of every model on the page `models`. No failure proves that the boxes of these
    /// models are the ones that the pages were made with, and not that the page names every model that the map uses.
    [[nodiscard]] std::optional<folder_failure> check_models(const verified_assets& assets,
                                                             folder_budget& budget) noexcept;

    /// The pages of one region, or an empty answer for a region that has no such page. The budget keeps the charge for
    /// the retained_bytes of the page.
    [[nodiscard]] folder_answer<std::optional<region_page>> region(square_place region,
                                                                   folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<std::optional<reach_page>> reach(square_place region,
                                                                 folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<std::optional<places_page>> places(square_place region,
                                                                   folder_budget& budget) const noexcept;
    [[nodiscard]] folder_answer<std::optional<models_page>> models(folder_budget& budget) const noexcept;
    /// The numbered pages of names.
    [[nodiscard]] folder_answer<std::optional<ids_page>> ids(std::int64_t n, folder_budget& budget) const noexcept;
    /// The page that holds this number when anything has it.
    [[nodiscard]] folder_answer<std::optional<numbers_page>> numbers_with(std::int64_t number,
                                                                          folder_budget& budget) const noexcept;
    /// Everything with this name, kept names too. The name is plain UTF-8. Nothing stays charged.
    [[nodiscard]] folder_answer<std::vector<name_home>> find_name(std::string_view name,
                                                                  folder_budget& budget) const noexcept;
    /// A file that a page names. When it is wrong, the start page tells whether a save ran in between. The budget keeps
    /// the charge for the bytes.
    [[nodiscard]] folder_answer<folder_bytes> read(const folder_file& file, const file_ref& expected,
                                                   folder_budget& budget) const noexcept;

  private:
    map_folder(folder_source source, start_page start, folder_settings settings) noexcept
        : source_(std::move(source)), start_(std::move(start)), settings_(std::move(settings)) {}

    template <typename Page, typename Read>
    [[nodiscard]] folder_answer<std::optional<Page>> page(const folder_file& name, const std::optional<file_ref>& file,
                                                          folder_budget& budget, const Read& read_page) const noexcept;

    folder_source source_;
    start_page start_;
    folder_settings settings_;
    bool models_unchecked_ = true;
};

} // namespace khaoz::worlddata::map
