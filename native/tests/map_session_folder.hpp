#pragma once

#include "map_open_folder.hpp"

#include <doctest/doctest.h>

#include <charconv>
#include <filesystem>
#include <map>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

/// The maps of the session traces and the damages that both sides make to their files.
namespace map_session {

namespace fs = map_trace::fs;

[[nodiscard]] std::vector<std::string> split(std::string_view text, char separator);
[[nodiscard]] std::vector<std::string> lines_of(const fs::path& path);

template <typename Number> Number number_of(std::string_view text) {
    Number value{};
    const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), value);
    REQUIRE(error == std::errc());
    REQUIRE(end == text.data() + text.size());
    return value;
}

using folder_files = std::map<fs::path, std::string>;

/// The files of one of the maps by their place in its folder.
[[nodiscard]] folder_files files_of_map(std::string_view name);
/// Brings the folder to these files, writing only what differs.
void restore(const fs::path& folder, folder_files wanted);
/// Makes the damages of one row of a trace, separated by a blank.
void damage(const fs::path& folder, std::string_view damages);

} // namespace map_session
