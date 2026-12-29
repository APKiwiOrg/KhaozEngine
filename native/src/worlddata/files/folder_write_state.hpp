#pragma once

#include "folder_write_os.hpp"

namespace khaoz::worlddata::files {

struct sealed_file::state {
    std::weak_ptr<const folder_identity> owner;
    folder_part part;
    std::filesystem::path name;
    folder_identity identity{};
};

struct fresh_file::state {
    std::unique_ptr<sealed_file::state> sealed;
    opened_file handle = file_handle_access::take(file_handle_access::invalid);
    bool flushed = false;
};

} // namespace khaoz::worlddata::files
