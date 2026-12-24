#pragma once

#include "buffer.hpp"
#include "gpu/uniform_slots.hpp"

#include <span>

namespace khaoz::metal {

// Uniform writes a recording holds until its submit, because no command before them uses their bytes.
class uniform_front {
  public:
    struct held_write {
        buffer_use target;
        std::size_t first_byte;
    };

    // Refuses a write that has to stay in its place. The recording's use list tells what came before it.
    bool take(const buffer_use& target, std::span<const std::byte> bytes, std::span<const buffer_use> recorded);

    // Hands the writes to the part of a recording that submits first. What that part used stays used.
    void split(uniform_front& first, std::span<const buffer_use> recorded);
    void rejoin(uniform_front& first) noexcept;

    std::span<const held_write> writes() const noexcept { return writes_; }
    // Lists the written ranges as uses. The caller has reserved the room.
    void land(std::vector<buffer_use>& uses);

  private:
    void note(std::span<const buffer_use> recorded);

    gpu::uniform_slots used_;
    std::size_t noted_{};
    std::vector<held_write> writes_;
    std::vector<std::byte> bytes_;
};

} // namespace khaoz::metal
