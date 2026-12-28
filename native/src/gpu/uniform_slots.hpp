#pragma once

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <unordered_map>
#include <vector>

namespace khaoz::gpu {

// Marks the 256 byte slots a byte range of a buffer touches. Draws select uniforms by whole slots.
class uniform_slots {
  public:
    void mark(const void* buffer, uint64_t begin, uint64_t end) {
        auto& words = marked_[buffer];
        const auto needed = (end + word_bytes - 1) / word_bytes;
        if (words.size() < needed)
            words.resize(needed);
        each_word(begin, end, [&](std::size_t word, uint64_t bits) {
            words[word] |= bits;
            return false;
        });
    }

    bool any(const void* buffer, uint64_t begin, uint64_t end) const {
        const auto found = marked_.find(buffer);
        return found != marked_.end() && each_word(begin, end, [&](std::size_t word, uint64_t bits) {
                   return word < found->second.size() && (found->second[word] & bits) != 0;
               });
    }

    void clear() noexcept { marked_.clear(); }

  private:
    static constexpr uint64_t slot_bytes = 256;
    static constexpr uint64_t word_slots = 64;
    static constexpr uint64_t word_bytes = slot_bytes * word_slots;

    template <class Visit> static bool each_word(uint64_t begin, uint64_t end, Visit visit) {
        const auto last = (end + slot_bytes - 1) / slot_bytes;
        for (auto slot = begin / slot_bytes; slot < last;) {
            const auto first = slot % word_slots;
            const auto count = std::min(word_slots - first, last - slot);
            if (visit(slot / word_slots, (~uint64_t{0} >> (word_slots - count)) << first))
                return true;
            slot += count;
        }
        return false;
    }

    std::unordered_map<const void*, std::vector<uint64_t>> marked_;
};

} // namespace khaoz::gpu
