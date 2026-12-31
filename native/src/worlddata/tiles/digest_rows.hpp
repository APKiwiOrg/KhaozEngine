#pragma once

#include "manifest_text.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/json/utf16_text.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <concepts>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>

namespace khaoz::worlddata::tiles {

class digest_rows {
  public:
    void append(char value) {
        if (used_ == buffer_.size())
            flush();
        buffer_[used_++] = value;
    }

    void append(std::string_view text) {
        if (text.size() > buffer_.size() - used_) {
            flush();
            if (text.size() > buffer_.size()) {
                sha_.append(std::as_bytes(std::span(text)));
                return;
            }
        }
        std::ranges::copy(text, buffer_.begin() + static_cast<std::ptrdiff_t>(used_));
        used_ += text.size();
    }

    template <std::integral Number> void append(Number value) {
        constexpr std::size_t room = 21;
        if (buffer_.size() - used_ < room)
            flush();
        const auto result = std::to_chars(buffer_.data() + used_, buffer_.data() + buffer_.size(), value);
        used_ = static_cast<std::size_t>(result.ptr - buffer_.data());
    }

    template <class... Cells> void row(const Cells&... cells) {
        (append(cells), ...);
        append('\n');
    }

    void bits(std::uint32_t word) {
        for (unsigned left = 32; left != 0; left -= 4)
            append(std::string_view("0123456789ABCDEF")[(word >> (left - 4U)) & 15U]);
    }

    void utf16_text(text_ref text) {
        if (const auto units = ordinal_key(text)) {
            append(units->size());
            append('/');
            if (const auto* bytes = text.bytes()) {
                append(*bytes);
            } else {
                std::string encoded;
                json::append_utf8(encoded, *units);
                append(encoded);
            }
        } else {
            append("0/");
        }
    }

    [[nodiscard]] digest256 finish() {
        flush();
        return sha_.digest();
    }

  private:
    void flush() {
        sha_.append(std::as_bytes(std::span(buffer_).first(used_)));
        used_ = 0;
    }

    sha256_stream sha_;
    std::array<char, 8192> buffer_{};
    std::size_t used_ = 0;
};

} // namespace khaoz::worlddata::tiles
