#pragma once

#include "folder_answers.hpp"
#include "folder_budget.hpp"

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <memory>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

struct folder_bytes {
    std::vector<std::byte> bytes;
    /// The file still has the name of a save that has not finished.
    bool staged = false;

    [[nodiscard]] std::string_view text() const noexcept {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): bytes and characters share their storage.
        return {reinterpret_cast<const char*>(bytes.data()), bytes.size()};
    }
};

/// What has been read of a folder. A file that is refused before a byte of it is read does not count.
struct folder_reads {
    std::uint64_t files = 0;
    std::uint64_t bytes = 0;

    bool operator==(const folder_reads&) const = default;
};

/// Reads the files of one map folder. It follows no link below the folder, writes nothing and never lists the folder.
class folder_source {
  public:
    [[nodiscard]] static folder_answer<folder_source> open(std::string_view directory) noexcept;

    /// The start page, which nothing else vouches for. The budget keeps the charge for the bytes that are given.
    [[nodiscard]] folder_answer<folder_bytes> start(folder_budget& budget) const noexcept;
    /// A file that a page names. One longer than its page says is refused before a byte is read, and nothing is given
    /// out before its hash is right. The budget keeps the charge for the bytes that are given.
    [[nodiscard]] folder_answer<folder_bytes> read(const folder_file& file, const file_ref& expected,
                                                   folder_budget& budget) const noexcept;
    /// Whether another start page stands there now. A failure when there is no room or no memory to look.
    [[nodiscard]] folder_answer<bool> start_changed(const file_ref& opened, folder_budget& budget) const noexcept;

    [[nodiscard]] folder_reads reads() const noexcept {
        return {counts_->files.load(std::memory_order_relaxed), counts_->bytes.load(std::memory_order_relaxed)};
    }
    /// The files so far that still had the name of a save.
    [[nodiscard]] std::uint32_t staged_files() const noexcept {
        return counts_->staged.load(std::memory_order_relaxed);
    }

  private:
    struct counts {
        std::atomic_uint64_t files = 0;
        std::atomic_uint64_t bytes = 0;
        std::atomic_uint32_t staged = 0;
    };

    explicit folder_source(std::filesystem::path root) : root_(std::move(root)), counts_(std::make_unique<counts>()) {}

    /// Reads a path that folder_path has made, so its parts are plain ASCII names. When nobody has said how long the
    /// file is, the budget gets the charge for its length before a byte is read.
    [[nodiscard]] folder_answer<folder_bytes> read_path(const folder_file& file, std::string_view path,
                                                        std::uint64_t limit, folder_budget* unmeasured = nullptr) const;

    std::filesystem::path root_;
    std::unique_ptr<counts> counts_;
};

} // namespace khaoz::worlddata::map
