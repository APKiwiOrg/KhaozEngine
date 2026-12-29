#pragma once

#include "khaoz/khaoz_tiles.h"
#include "read_types.hpp"
#include "worlddata/files/folder_write.hpp"

namespace khaoz::worlddata::tiles {

struct prepared_recovery {
    std::u16string_view directory;
    files::durability guarantee;
    khaoz_status& status;
};

struct save_region_name {
    region_coord key;
    std::u16string_view staged_hash;
    bool exact;
};

[[nodiscard]] std::optional<save_region_name> save_region_entry(std::u16string_view name);
[[nodiscard]] bool save_entry_matches(std::u16string_view name, std::u16string_view expected);
[[nodiscard]] bool save_scratch_entry(files::folder_part part, std::u16string_view name);

enum class save_file_step : std::uint8_t {
    create_directory,
    create_file,
    write,
    flush_file,
    seal_file,
    abandon_file,
    flush_directory,
    replace_stage,
    replace_manifest,
    promote_region,
    remove
};

struct save_step {
    save_file_step kind;
    files::folder_part folder;
    const files::entry_name* source;
    const files::entry_name* destination;
    files::durability guarantee;
};

struct save_step_result {
    files::rename_effect effect;
    std::optional<files::error> failure;
};

class save_file_ops {
  public:
    virtual ~save_file_ops() = default;
    virtual save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept = 0;
    virtual files::result<files::file_bytes> read(files::folder_part folder, const files::entry_name& name,
                                                  files::read_limit limit) noexcept = 0;
    virtual files::outcome visit(files::folder_part folder,
                                 const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept = 0;
};

class locked_save_file_ops final : public save_file_ops {
  public:
    explicit locked_save_file_ops(files::locked_folder& folder) : folder_(folder) {}

    save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept override;
    files::result<files::file_bytes> read(files::folder_part part, const files::entry_name& name,
                                          files::read_limit limit) noexcept override;
    files::outcome visit(files::folder_part part,
                         const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept override;

  private:
    files::locked_folder& folder_;
    std::optional<files::fresh_file> fresh_;
    std::optional<files::sealed_file> sealed_;
};

[[nodiscard]] khaoz_tiles_save_reply finish_recovery(const prepared_recovery& plan, khaoz_tiles_finish_mode mode,
                                                     save_file_ops& files) noexcept;

struct prepared_commit;
[[nodiscard]] khaoz_tiles_save_reply commit_files(const prepared_commit& plan, save_file_ops& files) noexcept;

} // namespace khaoz::worlddata::tiles
