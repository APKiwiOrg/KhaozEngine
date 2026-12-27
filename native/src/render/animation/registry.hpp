#pragma once

#include "failure.hpp"
#include "storage.hpp"

#include <cstdint>
#include <memory>
#include <mutex>
#include <vector>

namespace khaoz::render::animation {

enum class token_kind : uint8_t { none = 0, skeleton = 1, clip = 2, mask = 3, animator = 4 };

// The process-wide table of animation tokens. A lookup returns a reference of its own, so a release only ends the
// token.
class registry {
  public:
    static registry& shared() noexcept;

    khaoz_animation_token insert(token_kind kind, std::shared_ptr<void> object);
    void replace(khaoz_animation_token token, token_kind kind, std::shared_ptr<void> object, where at);
    void release(khaoz_animation_token token);
    std::shared_ptr<void> find(khaoz_animation_token token, token_kind kind, where at);

    template <class T> std::shared_ptr<T> get(khaoz_animation_token token, token_kind kind, where at) {
        return std::static_pointer_cast<T>(find(token, kind, at));
    }

  private:
    struct slot {
        std::shared_ptr<void> object;
        uint32_t generation{1};
        token_kind kind{};
    };

    slot& resolve(khaoz_animation_token token, where at);

    std::mutex mutex_;
    std::vector<slot> slots_;
    std::vector<uint32_t> free_;
};

} // namespace khaoz::render::animation
