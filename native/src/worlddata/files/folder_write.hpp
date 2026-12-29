#pragma once

#include "folder_read.hpp"

#include <functional>

namespace khaoz::worlddata::files {

enum class durability : std::uint8_t { local_power_loss, process_exit };

/// A flushed file whose write handle is closed. Only this can be renamed.
class sealed_file {
  public:
    sealed_file(sealed_file&&) noexcept;
    sealed_file& operator=(sealed_file&&) noexcept;
    ~sealed_file();

  private:
    friend class fresh_file;
    friend class locked_folder;
    struct state;
    explicit sealed_file(std::unique_ptr<state> state) noexcept;
    std::unique_ptr<state> state_;
};

class fresh_file {
  public:
    fresh_file(fresh_file&&) noexcept;
    fresh_file& operator=(fresh_file&&) noexcept;
    ~fresh_file();
    outcome write(std::span<const std::byte> bytes);
    outcome flush(durability guarantee);
    result<sealed_file> seal() &&;

  private:
    friend class locked_folder;
    struct state;
    explicit fresh_file(std::unique_ptr<state> state) noexcept;
    std::unique_ptr<state> state_;
};

enum class folder_part : std::uint8_t { root, regions, created_parents };
enum class entry_kind : std::uint8_t { file, folder, link, other };
enum class rename_effect : std::uint8_t { unchanged, replaced, unknown };

struct rename_result {
    rename_effect effect;
    std::optional<error> failure;
};

class locked_folder {
  public:
    using identity_reader = result<folder_identity> (*)(const opened_file&) noexcept;
    static result<locked_folder> acquire(const std::filesystem::path& caller_path, bool create);
    locked_folder(locked_folder&&) noexcept;
    locked_folder& operator=(locked_folder&&) noexcept;
    ~locked_folder();

    [[nodiscard]] bool exclusive() const noexcept;
    [[nodiscard]] folder_identity identity() const noexcept;
    durability guarantee() const noexcept;
    outcome ensure_regions();
    result<fresh_file> create_fresh(folder_part parent, const entry_name& name, identity_reader identify = nullptr);
    outcome flush_existing(folder_part parent, const entry_name& name, durability guarantee);
    outcome flush_directory(folder_part parent, durability guarantee);
    rename_result replace(sealed_file& file, const entry_name& destination);
    rename_result promote_region(const entry_name& staged, const entry_name& normal);
    outcome remove_regular(folder_part parent, const entry_name& name);
    result<file_bytes> read(folder_part parent, const entry_name& name, read_limit limit) const;
    outcome visit(folder_part parent, const std::function<bool(std::u16string_view, entry_kind)>& entry) const;

  private:
    struct state;
    explicit locked_folder(std::unique_ptr<state> state) noexcept;
    std::unique_ptr<state> state_;
};

} // namespace khaoz::worlddata::files
