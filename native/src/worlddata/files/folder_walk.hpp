#pragma once

#include "folder_os.hpp"

#include <deque>

namespace khaoz::worlddata::files {

using path_components = std::deque<std::filesystem::path>;

struct walked_entry {
    node_kind kind;
    std::filesystem::path name;
};

class folder_walk {
  public:
    static result<folder_walk> open(const std::filesystem::path& path);
    folder_identity identity() const noexcept { return identity_; }
    outcome enter_caller_directory(const std::filesystem::path& directory);
    result<walked_entry> follow(path_components pending);
    result<std::filesystem::path> resolved_path(const walked_entry& entry);
    const opened_file& parent() const noexcept { return parents_.back().handle; }

  private:
    struct held_directory {
        opened_file handle;
        std::filesystem::path component;
    };

    folder_walk(std::filesystem::path spelling, folder_identity identity, opened_file&& root);
    outcome find_real_root();
    result<path_components> beneath_root(const std::filesystem::path& absolute);

    std::filesystem::path spelling_;
    std::filesystem::path real_root_;
    folder_identity identity_;
    std::vector<held_directory> parents_;
    std::size_t start_depth_ = 1;
};

result<path_components> content_components(std::u16string_view reference);

} // namespace khaoz::worlddata::files
