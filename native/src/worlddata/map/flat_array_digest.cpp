#include "flat_array_digest.hpp"

#include "root_surfaces.hpp"

#include "../json/js_escape.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cstring>
#include <limits>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {

void flat_array_digest::quoted(std::string_view value) {
    std::string text(1, '"');
    json::append_escaped(text, value);
    text.push_back('"');
    literal(text);
}

void flat_array_digest::literal(std::string_view value) {
    separate(0);
    append(value);
}

void flat_array_digest::integer(std::int64_t value) {
    // A sign and one digit more than digits10 stands for.
    constexpr std::size_t longest = std::numeric_limits<std::int64_t>::digits10 + 2;
    separate(longest);
    const auto end = std::to_chars(block_.data() + used_, block_.data() + block_.size(), value).ptr;
    used_ = static_cast<std::size_t>(end - block_.data());
}

std::string flat_array_digest::finish() {
    append("\n]");
    flush();
    return hex_text(hash_.digest());
}

void flat_array_digest::separate(std::size_t room) {
    constexpr std::array indent{'\n', ' ', ' '};
    if (block_.size() - used_ < 1 + indent.size() + room)
        flush();
    if (!std::exchange(first_, false))
        block_[used_++] = ',';
    std::memcpy(block_.data() + used_, indent.data(), indent.size());
    used_ += indent.size();
}

void flat_array_digest::append(std::string_view text) {
    while (!text.empty()) {
        if (used_ == block_.size())
            flush();
        const auto count = std::min(text.size(), block_.size() - used_);
        std::memcpy(block_.data() + used_, text.data(), count);
        used_ += count;
        text.remove_prefix(count);
    }
}

void flat_array_digest::flush() {
    hash_.append(std::as_bytes(std::span(block_).first(used_)));
    used_ = 0;
}

} // namespace khaoz::worlddata::map
