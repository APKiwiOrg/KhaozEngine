#include "sha256.hpp"

#include "hacl_sha256.h"

#include <stdexcept>

namespace khaoz::worlddata {

void detail::check_sha256_length(std::uint64_t length) {
    if (length >= (std::uint64_t{1} << 61u))
        throw std::length_error("SHA-256 input length exceeds its bit count");
}

digest256 sha256(std::span<const std::byte> input) {
    detail::check_sha256_length(input.size());
    digest256 digest{};
    khaoz_hacl_sha256(input.data(), input.size(), digest.data(), false);
    return digest;
}

} // namespace khaoz::worlddata
