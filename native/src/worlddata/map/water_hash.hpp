#pragma once

#include "normal_form.hpp"
#include "root_surfaces.hpp"

#include <array>
#include <cstddef>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

template <typename Emit> digest256 hash_water_bytes(const fp::FpScope& scope, std::string_view domain, Emit emit) {
    auto hash = digest_stream(domain);
    constexpr std::array marker{std::byte{0}};
    hash.append(marker);
    std::string buffer;
    form_writer writer(scope, buffer, member_order::written, hash);
    emit(writer);
    writer.flush();
    return hash.digest();
}

template <typename Emit> std::string hash_water(const fp::FpScope& scope, std::string_view domain, Emit emit) {
    return hex_text(hash_water_bytes(scope, domain, emit));
}

} // namespace khaoz::worlddata::map
