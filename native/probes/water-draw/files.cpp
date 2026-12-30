#include "files.hpp"

#include <bit>
#include <cstdio>
#include <cstring>
#include <fstream>
#include <stdexcept>

namespace water {
namespace {

constexpr std::array<uint32_t, 64> round_constants{
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};

void add_block(std::array<uint32_t, 8>& state, std::span<const std::byte, 64> block) {
    std::array<uint32_t, 64> words{};
    for (std::size_t i = 0; i < 64; ++i)
        words[i / 4] = (words[i / 4] << 8U) | std::to_integer<uint32_t>(block[i]);
    for (std::size_t i = 16; i < 64; ++i) {
        const uint32_t a = words[i - 15];
        const uint32_t b = words[i - 2];
        words[i] = words[i - 16] + words[i - 7] + (std::rotr(a, 7) ^ std::rotr(a, 18) ^ (a >> 3U)) +
                   (std::rotr(b, 17) ^ std::rotr(b, 19) ^ (b >> 10U));
    }
    auto [a, b, c, d, e, f, g, h] = state;
    for (std::size_t i = 0; i < 64; ++i) {
        const uint32_t first = h + (std::rotr(e, 6) ^ std::rotr(e, 11) ^ std::rotr(e, 25)) + ((e & f) ^ (~e & g)) +
                               round_constants[i] + words[i];
        const uint32_t second = (std::rotr(a, 2) ^ std::rotr(a, 13) ^ std::rotr(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
        h = g;
        g = f;
        f = e;
        e = d + first;
        d = c;
        c = b;
        b = a;
        a = first + second;
    }
    const std::array<uint32_t, 8> next{a, b, c, d, e, f, g, h};
    for (std::size_t i = 0; i < 8; ++i)
        state[i] += next[i];
}

} // namespace

std::string sha256(std::span<const std::byte> data) {
    std::array<uint32_t, 8> state{0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
                                  0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
    bytes padded(data.begin(), data.end());
    padded.push_back(std::byte{0x80});
    while (padded.size() % 64 != 56)
        padded.push_back(std::byte{});
    const uint64_t bits = uint64_t{data.size()} * 8;
    for (uint32_t i = 0; i < 8; ++i)
        padded.push_back(static_cast<std::byte>((bits >> (56U - 8U * i)) & 255U));
    for (std::size_t at = 0; at < padded.size(); at += 64)
        add_block(state, std::span<const std::byte, 64>{padded.data() + at, 64});

    constexpr std::string_view digits = "0123456789abcdef";
    std::string text;
    for (const uint32_t word : state)
        for (uint32_t i = 0; i < 8; ++i)
            text.push_back(digits[(word >> (28U - 4U * i)) & 15U]);
    return text;
}

bytes read_file(const std::filesystem::path& path, std::size_t size) {
    std::ifstream file{path, std::ios::binary | std::ios::ate};
    if (!file)
        throw std::runtime_error("Could not open " + path.string());
    std::vector<char> text(static_cast<std::size_t>(file.tellg()));
    file.seekg(0);
    file.read(text.data(), static_cast<std::streamsize>(text.size()));
    if (!file || (size != 0 && text.size() != size))
        throw std::runtime_error(path.string() + " has the wrong size");
    bytes data(text.size());
    std::memcpy(data.data(), text.data(), text.size());
    std::printf("input %-20s %7zu bytes %s\n", path.filename().string().c_str(), data.size(), sha256(data).c_str());
    return data;
}

picture read_picture(const std::filesystem::path& path) {
    const std::string header = "P6\n384 384\n255\n";
    const auto data = read_file(path, header.size() + pixel_count * 3);
    picture image(pixel_count);
    for (std::size_t i = 0; i < pixel_count; ++i)
        image[i] = {std::to_integer<uint8_t>(data[header.size() + i * 3]),
                    std::to_integer<uint8_t>(data[header.size() + i * 3 + 1]),
                    std::to_integer<uint8_t>(data[header.size() + i * 3 + 2]), uint8_t{255}};
    return image;
}

void write_picture(const std::filesystem::path& path, const picture& image) {
    std::ofstream file{path, std::ios::binary};
    file << "P6\n384 384\n255\n";
    for (const auto& pixel : image)
        for (std::size_t lane = 0; lane < 3; ++lane)
            file.put(static_cast<char>(pixel[lane]));
}

} // namespace water
