#pragma once

#include "surface_patch.hpp"

#include <cstddef>
#include <optional>
#include <set>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::map {

class patch_storage_budget final : public std::pmr::memory_resource {
  public:
    patch_storage_budget(std::pmr::memory_resource& upstream, std::size_t input_size) noexcept
        : upstream_(upstream), limit_(128 * input_size + 8192) {}

    [[nodiscard]] std::size_t live() const noexcept { return live_; }

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (bytes > limit_ - live_)
            throw std::bad_alloc{};
        auto* allocated = upstream_.allocate(bytes, alignment);
        live_ += bytes;
        return allocated;
    }

    void do_deallocate(void* allocated, std::size_t bytes, std::size_t alignment) override {
        upstream_.deallocate(allocated, bytes, alignment);
        live_ -= bytes;
    }

    bool do_is_equal(const memory_resource& other) const noexcept override { return this == &other; }

    std::pmr::memory_resource& upstream_;
    std::size_t limit_;
    std::size_t live_ = 0;
};

struct patch_storage_layout {
    std::size_t encoded_bytes;
    std::size_t first_block = 0;
};

class patch_storage {
    patch_storage_budget budget_;
    std::pmr::vector<std::max_align_t> initial_;
    std::size_t encoded_bytes_;

  public:
    patch_storage(std::pmr::memory_resource& upstream, std::size_t input_size)
        : budget_(upstream, input_size), initial_(&budget_), encoded_bytes_(0), area(1024, &budget_), records(&area) {}

    patch_storage(std::pmr::memory_resource& upstream, patch_storage_layout layout)
        : budget_(upstream, layout.encoded_bytes),
          initial_((layout.first_block + sizeof(std::max_align_t) - 1) / sizeof(std::max_align_t), &budget_),
          encoded_bytes_(layout.encoded_bytes),
          area(initial_.data(), initial_.size() * sizeof(std::max_align_t), &budget_), records(&budget_) {}

    [[nodiscard]] static std::size_t encoded_bytes(const surface_patch& patch) noexcept {
        return patch.storage_->encoded_bytes_;
    }

    [[nodiscard]] static std::size_t retained_bytes(const surface_patch& patch) noexcept {
        return sizeof(patch_storage) + patch.storage_->budget_.live();
    }

    [[nodiscard]] static surface_patch finish(std::unique_ptr<patch_storage> storage) noexcept {
        storage->view.records = storage->records;
        return surface_patch(std::move(storage));
    }

    [[nodiscard]] static surface_patch retain_view(surface_patch_view view) {
        auto storage = std::make_unique<patch_storage>(*std::pmr::get_default_resource(), 0);
        storage->view = view;
        return surface_patch(std::move(storage));
    }

    /// Holds one record of its own, so replacing the patch frees it.
    [[nodiscard]] static surface_patch retain_record(surface_patch_view view, const topology_record& record) {
        auto storage = std::make_unique<patch_storage>(*std::pmr::get_default_resource(), patch_storage_layout{0});
        storage->view = view;
        storage->records.push_back(record);
        return finish(std::move(storage));
    }

    [[nodiscard]] std::string_view intern(std::string_view text) {
        auto& texts = strings ? *strings : strings.emplace(&area);
        const auto at = texts.lower_bound(text);
        if (at != texts.end() && *at == text)
            return *at;
        return *texts.emplace_hint(at, text);
    }

    template <typename T> [[nodiscard]] T* allocate(std::size_t count) {
        static_assert(std::is_trivially_destructible_v<T>);
        return count == 0 ? nullptr : std::pmr::polymorphic_allocator<T>(&area).allocate(count);
    }

    std::pmr::monotonic_buffer_resource area;
    std::pmr::vector<topology_record> records;
    surface_patch_view view{};

  private:
    // An empty set of Microsoft's library already allocates a node, and so the first block of the arena.
    std::optional<std::pmr::set<std::pmr::string, std::less<>>> strings;
};

} // namespace khaoz::worlddata::map
