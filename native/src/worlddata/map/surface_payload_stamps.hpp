#pragma once

#include <cstdint>
#include <filesystem>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

enum class surface_file_kind : char;

struct surface_file_stamp {
    std::uintmax_t bytes;
    std::filesystem::file_time_type changed;
    bool operator==(const surface_file_stamp&) const = default;
};

struct surface_payload_observer {
    void* context = nullptr;
    void (*observe)(void*, surface_file_kind, std::string_view) noexcept = nullptr;

    void record(surface_file_kind kind, std::string_view digest) const noexcept {
        if (observe)
            observe(context, kind, digest);
    }
};

[[nodiscard]] std::optional<surface_file_stamp>
stamp_surface_file(const std::filesystem::path& root, surface_file_kind kind, std::string_view digest) noexcept;

} // namespace khaoz::worlddata::map
