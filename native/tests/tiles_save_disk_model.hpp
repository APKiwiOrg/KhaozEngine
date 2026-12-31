#pragma once

#include "worlddata/tiles/save_plan.hpp"

#include <map>
#include <memory>
#include <set>

namespace khaoz::test {

namespace save_tiles = worlddata::tiles;
namespace save_files = worlddata::files;

struct save_disk_image {
    struct payload {
        using bytes = std::shared_ptr<const std::vector<std::byte>>;

        bytes cached;
        bytes durable;
        bool dirty = false;

        [[nodiscard]] const std::vector<std::byte>& cached_bytes() const noexcept;
        [[nodiscard]] bool has_pending_bytes() const noexcept;
    };

    class names {
      public:
        using directory = std::map<std::u16string, std::size_t, std::less<>>;

        [[nodiscard]] const directory& entries() const noexcept;
        [[nodiscard]] std::size_t size() const noexcept { return entries().size(); }
        [[nodiscard]] bool operator==(const names& other) const;
        void set(std::u16string_view name, std::size_t inode);
        void remove(std::u16string_view name);
        void clear() noexcept { entries_.reset(); }

      private:
        directory& edit();

        std::shared_ptr<directory> entries_;
    };

    struct name_edit {
        save_files::folder_part part;
        std::u16string source;
        std::u16string destination;
        std::size_t inode;
    };

    unsigned visible_parents = 0;
    unsigned durable_parents = 0;
    bool visible_regions = false;
    bool durable_regions = false;
    names visible_root;
    names durable_root;
    names visible_region_names;
    names durable_region_names;
    std::vector<payload> payloads;
    std::set<std::size_t> unreadable_inodes;
    std::vector<name_edit> pending_names;

    [[nodiscard]] unsigned optional_writeback() const;
    [[nodiscard]] save_disk_image power_cut(unsigned background,
                                            std::optional<std::span<const std::size_t>> edits = {}) const;
    [[nodiscard]] save_files::result<save_files::file_bytes>
    read(save_files::folder_part part, const save_files::entry_name& name, save_files::read_limit limit) const noexcept;
    void put(save_files::folder_part folder, std::u16string_view name, std::string_view bytes,
             std::optional<std::string_view> stale = {});
};

struct saved_disk_event {
    save_tiles::save_file_step kind;
    save_files::folder_part folder;
    std::u16string source;
    save_disk_image disk;
};

struct save_disk_fault {
    enum class effect : std::uint8_t {
        none,
        no_flush,
        disk_full,
        sharing_violation,
        failed_writeback,
        reuse_stage,
        after_rename,
        unknown_unapplied,
        unknown_applied
    };
    std::size_t at = 0;
    effect mode = effect::none;
    bool block_refusal_removal = false;
    bool deny_root_listing = false;
};

class save_disk_model final : public save_tiles::save_file_ops {
  public:
    explicit save_disk_model(save_disk_image disk, save_disk_fault fault = {}, bool trace = true)
        : disk(std::move(disk)), fault_(fault), trace_(trace) {}

    save_tiles::save_step_result execute(const save_tiles::save_step& step,
                                         std::span<const std::byte> bytes) noexcept override;
    save_files::result<save_files::file_bytes> read(save_files::folder_part part, const save_files::entry_name& name,
                                                    save_files::read_limit limit) noexcept override;
    save_files::outcome
    visit(save_files::folder_part part,
          const std::function<bool(std::u16string_view, save_files::entry_kind)>& entry) noexcept override;

    save_disk_image disk;
    std::vector<saved_disk_event> events;
    std::vector<std::pair<save_files::folder_part, std::u16string>> reads;

  private:
    save_tiles::save_step_result operate(const save_tiles::save_step& step, std::span<const std::byte> bytes,
                                         save_disk_fault::effect fault);
    save_disk_fault fault_;
    bool trace_;
    std::size_t step_ = 0;
    bool failed_ = false;
    std::optional<std::size_t> open_;
    std::optional<std::size_t> sealed_;
};

} // namespace khaoz::test
