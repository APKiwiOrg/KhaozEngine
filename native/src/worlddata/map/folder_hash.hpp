#pragma once

#include "normal_form.hpp"

#include "common/fp_scope.hpp"

#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// What a hash takes at one time, whatever goes into it: its buffer, and the members of the objects that are open.
constexpr std::uint64_t hash_room = form_writer::hash_buffer + 8192;

/// Hashes one JSON list whose first element is the name. The body writes the others.
template <typename Body> digest256 hash_named_list(const fp::FpScope& scope, std::string_view name, const Body& body) {
    std::string buffer;
    buffer.reserve(form_writer::hash_buffer);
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
