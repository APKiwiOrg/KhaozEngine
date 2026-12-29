#include "folder_os.hpp"

#include <array>
#include <utility>

namespace khaoz::worlddata::files {

error path_error(operation step, io_reason reason) noexcept { return {reason, step, 0, {}, {}}; }

result<file_bytes> read_payload(const opened_file& file, read_limit limit) noexcept {
    auto snapshot = read_file(file, limit.max_bytes);
    if (auto* bytes = std::get_if<std::vector<std::byte>>(&snapshot))
        return file_bytes{std::move(*bytes)};
    const auto& failure = *std::get_if<read_failure>(&snapshot);
    constexpr std::array reasons = {
        io_reason::file_missing, io_reason::directory_missing, io_reason::not_regular,       io_reason::limit_exceeded,
        io_reason::read_changed, io_reason::access_denied,     io_reason::sharing_violation, io_reason::io,
        io_reason::out_of_memory};
    const auto step = failure.reason == read_reason::too_large ? operation::measure : operation::read;
    return error{reasons[static_cast<std::size_t>(failure.reason)], step, failure.system_error, failure.expected_bytes,
                 failure.actual_bytes};
}

} // namespace khaoz::worlddata::files
