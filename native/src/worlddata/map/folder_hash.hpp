#pragma once

#include "normal_form.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// What hash_named_list takes for a list that has at most this many bytes with its escapes.
constexpr std::uint64_t hash_room(std::uint64_t text) noexcept {
    // The writer hands its buffer on at 64 KiB, which can have one more piece of a text behind it by then. It grows by
    // doubling, beside the old buffer.
    constexpr std::uint64_t buffer = std::uint64_t{96} * 1024, fixed = 1024;
    return 3 * std::min(text, buffer) + fixed;
}

/// Hashes one JSON list whose first element is the name. The body writes the others.
template <typename Body> digest256 hash_named_list(const fp::FpScope& scope, std::string_view name, const Body& body) {
    std::string buffer;
    sha256_stream hash;
    form_writer out(scope, buffer, member_order::written, hash);
    out.array([&] {
        out.text(name);
        body(out);
    });
    out.flush();
    return hash.digest();
}

} // namespace khaoz::worlddata::map
