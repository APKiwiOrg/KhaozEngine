#pragma once

#include "refusal.hpp"
#include "save_transaction.hpp"

namespace khaoz::worlddata::tiles {

class save_failure_reply {
  public:
    explicit save_failure_reply(std::u16string_view directory);

    [[nodiscard]] khaoz_status reserve();
    void publish_io(khaoz_tiles_refusal& reply, const files::error& error, files::folder_part folder,
                    const files::entry_name* name, std::optional<region_coord> region);
    void publish_conflict(khaoz_tiles_refusal& reply, const khaoz_tiles_file_revision& expected,
                          const khaoz_tiles_file_revision& actual, const files::entry_name& manifest);

  private:
    void select_path(files::folder_part folder, const files::entry_name& name);

    std::string root_prefix_;
    std::string region_prefix_;
    std::string world_directory_;
    std::string regions_directory_;
    std::string path_;
    reserved_refusal_detail detail_;
};

} // namespace khaoz::worlddata::tiles
