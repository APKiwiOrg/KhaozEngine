#pragma once

#include "file_handle.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::files {

template <typename Reader>
read_result read_snapshot(std::uint64_t extent, std::uint64_t limit, Reader read_at) noexcept {
    try {
        std::vector<std::byte> bytes;
        if (extent > limit || extent > bytes.max_size())
            return read_failure{read_reason::too_large, 0, std::min<std::uint64_t>(limit, bytes.max_size()), extent};
        bytes.resize(static_cast<std::size_t>(extent));
        std::size_t consumed = 0;
        while (consumed < bytes.size()) {
            const auto chunk = read_at(std::span(bytes).subspan(consumed), consumed);
            const auto* count = std::get_if<std::size_t>(&chunk);
            if (count == nullptr)
                return *std::get_if<read_failure>(&chunk);
            if (*count == 0)
                return read_failure{read_reason::changed, 0, extent, consumed};
            consumed += *count;
        }
        std::array<std::byte, 1> probe{};
        const auto extra = read_at(probe, extent);
        const auto* count = std::get_if<std::size_t>(&extra);
        if (count == nullptr)
            return *std::get_if<read_failure>(&extra);
        if (*count != 0)
            return read_failure{read_reason::changed, 0, extent, extent + 1};
        return bytes;
    } catch (const std::bad_alloc&) {
        return read_failure{read_reason::out_of_memory, 0, {}, {}};
    } catch (const std::length_error&) {
        return read_failure{read_reason::too_large, 0,
                            std::min<std::uint64_t>(limit, std::vector<std::byte>().max_size()), extent};
    }
}

} // namespace khaoz::worlddata::files
