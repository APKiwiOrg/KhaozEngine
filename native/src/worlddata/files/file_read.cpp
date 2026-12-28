#include "file_snapshot.hpp"

#include <utility>

namespace khaoz::worlddata::files {

opened_file::opened_file(std::intptr_t handle) noexcept : handle_(handle) {}

opened_file::opened_file(opened_file&& other) noexcept
    : handle_(std::exchange(other.handle_, file_handle_access::invalid)) {}

opened_file& opened_file::operator=(opened_file&& other) noexcept {
    if (this != &other) {
        close_file(handle_);
        handle_ = std::exchange(other.handle_, file_handle_access::invalid);
    }
    return *this;
}

opened_file::~opened_file() { close_file(handle_); }

read_result read_file(const opened_file& file, std::uint64_t max_bytes) noexcept {
    const auto measured = measure_file(file);
    const auto* extent = std::get_if<std::uint64_t>(&measured);
    if (extent == nullptr)
        return *std::get_if<read_failure>(&measured);
    return read_snapshot(*extent, max_bytes, [&](std::span<std::byte> bytes, std::uint64_t offset) noexcept {
        return read_chunk(file, bytes, offset);
    });
}

read_result read_file(const std::filesystem::path& path, std::uint64_t max_bytes) noexcept {
    try {
        auto opened = open_read(path);
        if (const auto* file = std::get_if<opened_file>(&opened))
            return read_file(*file, max_bytes);
        return *std::get_if<read_failure>(&opened);
    } catch (const std::bad_alloc&) {
        return read_failure{read_reason::out_of_memory, 0, {}, {}};
    } catch (const std::filesystem::filesystem_error& failure) {
        return read_failure{read_reason::io, static_cast<std::uint32_t>(failure.code().value()), {}, {}};
    }
}

} // namespace khaoz::worlddata::files
