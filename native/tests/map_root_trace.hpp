#pragma once

#include "worlddata/map/map_root.hpp"

#include <span>
#include <string>
#include <string_view>

namespace map_root_trace {

[[nodiscard]] std::string refusal_row(const khaoz::worlddata::map::refusal& error);

/// The answer row of one file, in the form of the managed MapRootReference.
[[nodiscard]] std::string answer(std::string_view bytes, khaoz::worlddata::map::root_form form,
                                 std::span<const std::string_view> feature_types = {});

/// A digest, "refused:" and its refusal row, or "-" where C# cannot write a value.
[[nodiscard]] std::string digest_text(const khaoz::worlddata::map::root_digest& value);

} // namespace map_root_trace
