#pragma once

#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <span>
#include <vector>

namespace khaoz::test {

template <class T> bool all_zero(const T& record) {
    return std::ranges::all_of(std::as_bytes(std::span(&record, 1)),
                               [](std::byte value) { return value == std::byte{0}; });
}

template <class T> bool same_bytes(const T& left, const T& right) {
    return std::ranges::equal(std::as_bytes(std::span(&left, 1)), std::as_bytes(std::span(&right, 1)));
}

inline constexpr int canary = 0xa5;

template <class... Records> void dirty(Records&... records) { (std::memset(&records, canary, sizeof(records)), ...); }

/// The storage of one call, where any two arguments can share bytes.
class arena {
  public:
    explicit arena(std::size_t size) : bytes_(size, std::byte{canary}) {}

    template <class T> [[nodiscard]] T* at(std::size_t offset) {
        void* place = &bytes_.at(offset);
        return static_cast<T*>(place);
    }
    template <class T> void put(std::size_t offset, const T& value) {
        REQUIRE(offset + sizeof(T) <= bytes_.size());
        std::memcpy(&bytes_.at(offset), &value, sizeof(T));
    }
    void clear(std::size_t offset, std::size_t count) {
        REQUIRE(offset + count <= bytes_.size());
        std::memset(&bytes_.at(offset), 0, count);
    }
    [[nodiscard]] const std::vector<std::byte>& bytes() const noexcept { return bytes_; }

  private:
    std::vector<std::byte> bytes_;
};

/// The offset of an argument that a call leaves out.
inline constexpr std::size_t absent = std::numeric_limits<std::size_t>::max();

template <class T> T* place_in(arena& storage, std::size_t offset) {
    return offset == absent ? nullptr : storage.at<T>(offset);
}

/// The published generation of the document that a writer token names.
inline std::uint64_t head_generation(khaoz_worldstore_token writer) {
    RetainedLease lease;
    khaoz_worldstore_lease_info head{};
    REQUIRE(khaoz_worldstore_lease_current(writer, &head) == KHAOZ_OK);
    lease.token = head.lease;
    return head.generation;
}

} // namespace khaoz::test
