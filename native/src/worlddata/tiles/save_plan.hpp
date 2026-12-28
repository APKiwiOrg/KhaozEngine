#pragma once

#include "byte_codec.hpp"
#include "manifest.hpp"
#include "read_types.hpp"
#include "save_transaction.hpp"
#include "world_file.hpp"

namespace khaoz::worlddata {
class version;
}

namespace khaoz::worlddata::tiles {

struct save_disk_manifest {
    khaoz_tiles_file_revision revision{};
    std::shared_ptr<const world_capture> capture;
    std::optional<manifest> content;
};

struct planned_region_file {
    region_coord key;
    files::entry_name normal;
    files::entry_name stage;
    files::entry_name scratch;
    std::string bytes;
    bool already_selected;
};

struct planned_region_promotion {
    region_coord key;
    files::entry_name stage;
    files::entry_name normal;
};

struct planned_region_removal {
    region_coord key;
    files::entry_name name;
};

struct prepared_commit {
    std::u16string directory;
    files::durability guarantee;
    save_disk_manifest previous;
    save_disk_manifest next;
    files::entry_name manifest_name;
    files::entry_name manifest_scratch;
    bool regions_exist;
    std::vector<planned_region_file> writes;
    std::vector<planned_region_promotion> recovery;
    std::vector<planned_region_removal> deletes;
    std::string receipt;
};

struct save_plan_request {
    const version& snapshot;
    std::u16string_view directory;
    khaoz_tiles_folder_id identity;
    files::durability guarantee;
    const khaoz_tiles_save_version_input& input;
    const manifest* baseline;
    const manifest* uncertain;
};

[[nodiscard]] khaoz_status prepare_version_save(const fp::FpScope& scope, const save_plan_request& request,
                                                save_file_ops& fs, std::optional<prepared_commit>& result,
                                                refusal_detail& refusal);

[[nodiscard]] bool same_save_revision(const khaoz_tiles_file_revision& a, const khaoz_tiles_file_revision& b) noexcept;

} // namespace khaoz::worlddata::tiles
