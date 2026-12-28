#pragma once

#include <filesystem>
#include <string>
#include <string_view>

namespace khaoz::worlddata::files {

bool literal_path(std::wstring_view path) noexcept;
std::wstring extended_path(const std::filesystem::path& path);

} // namespace khaoz::worlddata::files
