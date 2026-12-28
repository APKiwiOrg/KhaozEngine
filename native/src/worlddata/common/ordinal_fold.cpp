#include "ordinal_fold.hpp"

#include <algorithm>
#include <iterator>

namespace khaoz::worlddata {
namespace {

struct ordinal_pair {
    char source[5];
    char target[5];
};

// Invariant casing keeps native reads deterministic. The managed loader can miss pairs newer than its host ICU data.
constexpr ordinal_pair ordinal_fold[] = {
#include "ordinal_fold_table.inc"
};

} // namespace

std::string folded_member_name(std::string_view key) {
    std::string folded;
    folded.reserve(key.size());
    while (!key.empty()) {
        const auto lead = static_cast<unsigned char>(key.front());
        if (lead < 0x80) {
            folded.push_back(lead >= 'A' && lead <= 'Z' ? static_cast<char>(lead + ('a' - 'A')) : key.front());
            key.remove_prefix(1);
            continue;
        }

        // The byte order of UTF-8 sorts scalars in the same order as the generated table.
        const auto scalar = key.substr(0, lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : 4);
        const auto match = std::ranges::lower_bound(
            ordinal_fold, scalar, {}, [](const ordinal_pair& pair) { return std::string_view(pair.source); });
        folded.append(match != std::end(ordinal_fold) && scalar == match->source ? match->target : scalar);
        key.remove_prefix(scalar.size());
    }
    return folded;
}

} // namespace khaoz::worlddata
