#include "manifest_text.hpp"

#include "abi/utf8.hpp"

#include <cstdint>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

/// Reads well-formed UTF-8 one UTF-16 unit at a time.
class unit_reader {
  public:
    explicit unit_reader(std::string_view bytes) noexcept : bytes_(bytes) {}

    /// Nothing at the end.
    [[nodiscard]] std::optional<char16_t> next() noexcept {
        if (const auto low = std::exchange(low_, char16_t{0}); low != 0)
            return low;
        if (bytes_.empty())
            return std::nullopt;
        const auto lead = static_cast<unsigned char>(bytes_.front());
        const std::size_t width = lead < 0x80U ? 1 : lead < 0xe0U ? 2 : lead < 0xf0U ? 3 : 4;
        unsigned scalar = width == 1 ? lead : lead & (0x7fU >> width);
        for (std::size_t i = 1; i < width; ++i)
            scalar = (scalar << 6U) | (static_cast<unsigned char>(bytes_[i]) & 0x3fU);
        bytes_.remove_prefix(width);
        if (scalar <= 0xffffU)
            return static_cast<char16_t>(scalar);
        const auto pair = scalar - 0x10000U;
        low_ = static_cast<char16_t>(0xdc00U + (pair & 0x3ffU));
        return static_cast<char16_t>(0xd800U + (pair >> 10U));
    }

  private:
    std::string_view bytes_;
    /// The second unit of the last scalar, or zero.
    char16_t low_ = 0;
};

/// FNV-1a over whole units.
class unit_hash {
  public:
    void add(char16_t unit) noexcept { state_ = (state_ ^ unit) * 0x100000001b3U; }
    [[nodiscard]] std::size_t value() const noexcept { return static_cast<std::size_t>(state_); }

  private:
    std::uint64_t state_ = 0xcbf29ce484222325U;
};

} // namespace

std::optional<std::u16string> ordinal_key(const text_ref& name) {
    if (const auto* raw = name.units())
        return std::u16string(*raw);
    const auto* bytes = name.bytes();
    if (!bytes || !abi::valid_utf8(*bytes))
        return std::nullopt;
    std::u16string key;
    key.reserve(bytes->size());
    unit_reader units(*bytes);
    while (const auto unit = units.next())
        key.push_back(*unit);
    return key;
}

std::optional<std::u16string> ordinal_key(const manifest_text& name) { return ordinal_key(text_ref(name)); }

bool same_text(const text_ref& left, const text_ref& right) noexcept {
    if (!left || !right)
        return !left && !right;
    const auto *left_bytes = left.bytes(), *right_bytes = right.bytes();
    if (left_bytes && right_bytes)
        return *left_bytes == *right_bytes;
    const auto *left_units = left.units(), *right_units = right.units();
    if (left_units && right_units)
        return *left_units == *right_units;
    const auto bytes = left_bytes ? *left_bytes : *right_bytes;
    const auto units = left_units ? *left_units : *right_units;
    return abi::valid_utf8(bytes) && utf8_key{bytes} == units;
}

bool utf8_key::operator==(std::u16string_view units) const noexcept {
    unit_reader own(bytes);
    for (const auto unit : units)
        if (own.next() != unit)
            return false;
    return !own.next();
}

std::size_t ordinal_hash::operator()(std::u16string_view units) const noexcept {
    unit_hash hash;
    for (const auto unit : units)
        hash.add(unit);
    return hash.value();
}

std::size_t ordinal_hash::operator()(utf8_key key) const noexcept {
    unit_hash hash;
    unit_reader units(key.bytes);
    while (const auto unit = units.next())
        hash.add(*unit);
    return hash.value();
}

} // namespace khaoz::worlddata::tiles
