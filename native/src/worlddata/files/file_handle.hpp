#pragma once

#include "file_read.hpp"

#include <span>
#include <utility>

namespace khaoz::worlddata::files {

struct file_handle_access {
    static constexpr std::intptr_t invalid = -1;

    static opened_file take(std::intptr_t handle) noexcept { return opened_file(handle); }
    static std::intptr_t get(const opened_file& file) noexcept { return file.handle_; }
    static std::intptr_t release(opened_file& file) noexcept { return std::exchange(file.handle_, invalid); }
};

using open_result = std::variant<opened_file, read_failure>;
using measure_result = std::variant<std::uint64_t, read_failure>;
using chunk_result = std::variant<std::size_t, read_failure>;

void close_file(std::intptr_t handle) noexcept;
open_result open_read(const std::filesystem::path& path);
measure_result measure_file(const opened_file& file) noexcept;
chunk_result read_chunk(const opened_file& file, std::span<std::byte> bytes, std::uint64_t offset) noexcept;

} // namespace khaoz::worlddata::files
