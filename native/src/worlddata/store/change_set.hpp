#pragma once

#include "block_key.hpp"

#include <vector>

namespace khaoz::worlddata {

class version;

enum class change_kind : uint8_t { added, changed, removed };
enum class change_cause : uint8_t { edit, residency };

struct change_entry {
    block_key key;
    change_kind kind;
    change_cause cause;
    uint64_t generation;
};

std::vector<change_entry> diff(const version& from, const version& to);

} // namespace khaoz::worlddata
