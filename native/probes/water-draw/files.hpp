#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <span>
#include <string>
#include <vector>

namespace water {

inline constexpr uint32_t side = 384;
inline constexpr std::size_t pixel_count = std::size_t{side} * side;

using bytes = std::vector<std::byte>;
using color = std::array<uint8_t, 4>;
using picture = std::vector<color>;

std::string sha256(std::span<const std::byte> data);

// Reads a whole file and prints its size and SHA-256. A size of zero takes any.
bytes read_file(const std::filesystem::path& path, std::size_t size = 0);
picture read_picture(const std::filesystem::path& path);
void write_picture(const std::filesystem::path& path, const picture& image);

} // namespace water
