#pragma once

#include "json_value.hpp"
#include "normal_form.hpp"
#include "surface_refusal_error.hpp"

#include <memory>
#include <span>
#include <string_view>

namespace khaoz::worlddata::map {

/// One block of the root that has a C# converter of its own, read and checked.
class root_block {
  public:
    root_block() = default;
    root_block(const root_block&) = delete;
    root_block& operator=(const root_block&) = delete;
    virtual ~root_block() = default;

    /// Writes the value in the order of C#'s writer. It is called once for each digest.
    virtual void write(form_writer& out) const = 0;
};

/// Reads one block, or refuses it through surface_detail::reject_surface with C#'s reason and identifiers.
using root_block_reader = std::unique_ptr<const root_block> (*)(const json_value& value);

struct root_block_slot {
    std::string_view member;
    /// The JSON that C# reads for a missing member, empty when it then writes nothing.
    std::string_view absent;
    /// Null while the block is not read, and a root with it has no digest.
    root_block_reader read;
};

[[nodiscard]] std::span<const root_block_slot> root_block_slots() noexcept;

[[nodiscard]] std::unique_ptr<const root_block> read_support_recipe(const json_value& value);

} // namespace khaoz::worlddata::map
