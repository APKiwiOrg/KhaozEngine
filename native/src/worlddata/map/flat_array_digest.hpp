#pragma once

#include "../common/sha256.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// The digest of one flat array in the indented form of Utf8JsonWriter, written block by block.
class flat_array_digest {
  public:
    flat_array_digest() { block_[used_++] = '['; }

    void quoted(std::string_view value);
    void literal(std::string_view value);
    void integer(std::int64_t value);
    void bits(float value) { integer(std::bit_cast<std::int32_t>(value)); }
    [[nodiscard]] std::string finish();

  private:
    /// Leaves room for so many bytes of the value.
    void separate(std::size_t room);
    void append(std::string_view text);
    void flush();

    sha256_stream hash_;
    std::array<char, 4096> block_{};
    std::size_t used_ = 0;
    bool first_ = true;
};

} // namespace khaoz::worlddata::map
