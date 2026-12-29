#include "siphash.hpp"

#include <random>

namespace khaoz::worlddata {

const siphash_key& process_text_key() {
    static const auto key = [] {
        std::random_device source;
        const auto word = [&source] { return (std::uint64_t{source()} << 32U) | source(); };
        return siphash_key{word(), word()};
    }();
    return key;
}

} // namespace khaoz::worlddata
