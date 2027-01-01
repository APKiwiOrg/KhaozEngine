#pragma once

#include "folder_budget.hpp"
#include "foliage.hpp"
#include "map_root.hpp"
#include "surface_storage.hpp"

#include <functional>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map::conversion {

/// The files that a tiled map of format 9 names, by their paths in its folder, to find the ones that it does not name.
class named_files {
  public:
    explicit named_files(folder_budget& budget) : budget_(budget) {}

    void add(const root_tile& tile);
    void add(surface_file_kind kind, std::string_view sha256);
    void add(const foliage::pack& pack);
    /// Everything else under `tiles`, as the check of C# looks for it. Nothing when the folder does not give its list.
    [[nodiscard]] std::optional<std::vector<std::string>> others(std::string_view folder) const;

  private:
    void add(std::string path);

    folder_budget& budget_;
    std::set<std::string, std::less<>> paths_;
};

} // namespace khaoz::worlddata::map::conversion
