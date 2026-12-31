#pragma once

#include <cstddef>
#include <memory>
#include <vector>

namespace khaoz::render::text {

// What stb_truetype asks for during one call. It goes back with this object, also when the call ends early.
class call_memory {
  public:
    [[nodiscard]] void* allocate(size_t bytes);

  private:
    std::vector<std::unique_ptr<std::byte[]>> blocks_;
    std::byte* free_{};
    size_t left_{};
};

} // namespace khaoz::render::text
