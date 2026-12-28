#pragma once

#include "surface_page_lookup.hpp"

#include <set>

namespace khaoz::worlddata::map {

struct resident_surface_directory {
    std::string sha256;
    decoded_directory_page pages;
};

struct resident_surface_index {
    std::string sha256;
    decoded_index_page entries;
};

class surface_storage_index {
  public:
    [[nodiscard]] static surface_result<surface_storage_index>
    make(std::vector<directory_page_ref> manifest, std::span<const std::string_view> surfaces,
         std::vector<resident_surface_directory>&& directories = {},
         std::vector<resident_surface_index>&& indexes = {}) noexcept;

    [[nodiscard]] const std::vector<directory_page_ref>& directory() const noexcept { return directory_; }
    [[nodiscard]] const std::map<surface_page_key, surface_index_entry, surface_detail::key_less>&
    entries() const noexcept {
        return entries_;
    }
    [[nodiscard]] const decoded_directory_page* read_directory(std::string_view sha256) const noexcept;
    [[nodiscard]] surface_patch_status status_of(patch_key_view key) const noexcept;

    /// covering for a visitor whose exceptions go through to the caller.
    [[nodiscard]] std::optional<refusal> visit_covering(std::string_view surface, surface_slot_rect range,
                                                        surface_page_budget* budget,
                                                        const covering_surface_page& visit) const {
        return lookup_.covering(directory_, surface, range, budget, visit);
    }
    [[nodiscard]] std::optional<refusal> covering(std::string_view surface, surface_slot_rect range,
                                                  surface_page_budget* budget,
                                                  const covering_surface_page& visit) const noexcept;

  private:
    surface_storage_index() = default;

    std::vector<directory_page_ref> directory_;
    std::map<std::string, decoded_directory_page, std::less<>> directories_;
    std::set<std::string, std::less<>> read_index_pages_;
    std::map<surface_page_key, surface_index_entry, surface_detail::key_less> entries_;
    surface_detail::page_lookup lookup_;
};

} // namespace khaoz::worlddata::map
