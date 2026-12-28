#include "siphash.hpp"

#include <stdexcept>

#if defined(_WIN32)
#define NOMINMAX
#include <windows.h>

#include <bcrypt.h>
#else
#include <sys/random.h>
#endif

namespace khaoz::worlddata {
namespace {

siphash_key draw_text_key() {
    siphash_key key{};
#if defined(_WIN32)
    void* const buffer = &key;
    if (BCryptGenRandom(nullptr, static_cast<unsigned char*>(buffer), static_cast<ULONG>(sizeof(key)),
                        BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0)
#else
    if (getentropy(&key, sizeof(key)) != 0)
#endif
        throw std::runtime_error("Could not initialize the worlddata text hash key");
    return key;
}

} // namespace

const siphash_key& process_text_key() {
    static const auto key = draw_text_key();
    return key;
}

} // namespace khaoz::worlddata
