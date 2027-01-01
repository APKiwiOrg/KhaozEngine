#pragma once

#include "held_piece.hpp"

#include <cstdint>
#include <memory>
#include <utility>

namespace khaoz::worlddata::map {

/// A complete file held by a window, with stable storage whether read directly or shared.
template <typename Content> class loaded_folder_piece {
  public:
    loaded_folder_piece() noexcept = default;
    explicit loaded_folder_piece(std::unique_ptr<const Content> local) noexcept : local_(std::move(local)) {}
    explicit loaded_folder_piece(held_piece<Content> shared) noexcept : shared_(std::move(shared)) {}

    [[nodiscard]] const Content* get() const noexcept { return local_ ? local_.get() : shared_.get(); }
    [[nodiscard]] const Content& operator*() const noexcept { return *get(); }
    [[nodiscard]] const Content* operator->() const noexcept { return get(); }
    [[nodiscard]] bool has_value() const noexcept { return get() != nullptr; }
    [[nodiscard]] explicit operator bool() const noexcept { return has_value(); }

    /// Direct storage is charged by its window, and the shared handle returns its own charge.
    [[nodiscard]] std::uint64_t local_bytes() const noexcept {
        return local_ ? sizeof(Content) + local_->retained_bytes() : 0;
    }
    [[nodiscard]] std::uint64_t kept() const noexcept { return local_bytes() + shared_.kept(); }
    [[nodiscard]] held_piece<Content>& shared() noexcept { return shared_; }
    [[nodiscard]] const held_piece<Content>& shared() const noexcept { return shared_; }

  private:
    std::unique_ptr<const Content> local_;
    held_piece<Content> shared_;
};

template <typename Content> [[nodiscard]] const Content& filled(const loaded_folder_piece<Content>& piece) noexcept {
    return *piece;
}

} // namespace khaoz::worlddata::map
