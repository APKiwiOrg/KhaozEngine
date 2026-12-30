#pragma once

#include "normal_form.hpp"

#include "common/fp_scope.hpp"

#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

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
