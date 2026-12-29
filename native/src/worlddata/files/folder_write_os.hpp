#pragma once

#include "folder_os.hpp"
#include "folder_write.hpp"

namespace khaoz::worlddata::files {

struct lease_file {
    opened_file handle;
    bool exclusive;
};

durability platform_durability() noexcept;
[[nodiscard]] std::string scratch_suffix();
outcome create_lock_directory(const std::filesystem::path& path);
result<lease_file> acquire_lease(const opened_file& directory, const std::filesystem::path& name);
outcome create_subdirectory(const opened_file& parent, const std::filesystem::path& name);
result<opened_file> create_exclusive(const opened_file& parent, const std::filesystem::path& name);
result<opened_file> open_flushable(const opened_file& parent, const std::filesystem::path& name);
result<folder_identity> child_identity(const opened_file& parent, const std::filesystem::path& name);
outcome write_payload(const opened_file& file, std::span<const std::byte> bytes) noexcept;
outcome flush_payload(const opened_file& file, durability guarantee) noexcept;
outcome flush_folder(const opened_file& folder, durability guarantee) noexcept;
outcome flush_created_parents(const opened_file& world, const std::filesystem::path& spelling, std::uint64_t volume,
                              durability guarantee);
outcome finish_payload(opened_file& file) noexcept;
rename_effect rename_failure_effect(std::uint32_t code) noexcept;
rename_result replace_child(const opened_file& parent, const std::filesystem::path& source,
                            const std::filesystem::path& destination);
outcome remove_child(const opened_file& parent, const std::filesystem::path& name);
outcome visit_children(const opened_file& parent, const std::function<bool(std::u16string_view, entry_kind)>& visitor);

} // namespace khaoz::worlddata::files
