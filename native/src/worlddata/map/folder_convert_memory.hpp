#pragma once

#include "folder_budget.hpp"

#include <cstddef>
#include <cstdint>
#include <memory_resource>

namespace khaoz::worlddata::map::conversion {

/// Takes the room for a retained conversion list or index before the allocator runs.
class conversion_memory final : public std::pmr::memory_resource {
  public:
    explicit conversion_memory(folder_budget& budget) noexcept : budget_(budget) {}
    /// What is allocated now.
    [[nodiscard]] std::uint64_t held() const noexcept { return held_; }

  private:
    [[nodiscard]] void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (!budget_.charge(bytes))
            throw budget_exceeded{};
        try {
            void* const data = std::pmr::new_delete_resource()->allocate(bytes, alignment);
            held_ += bytes;
            return data;
        } catch (...) {
            budget_.release(bytes);
            throw;
        }
    }

    void do_deallocate(void* data, std::size_t bytes, std::size_t alignment) override {
        std::pmr::new_delete_resource()->deallocate(data, bytes, alignment);
        budget_.release(bytes);
        held_ -= bytes;
    }

    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

    folder_budget& budget_;
    std::uint64_t held_ = 0;
};

} // namespace khaoz::worlddata::map::conversion
