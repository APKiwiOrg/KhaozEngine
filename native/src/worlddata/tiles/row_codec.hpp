#pragma once

#include "abi/utf8.hpp"
#include "layer.hpp"
#include "manifest.hpp"

#include <bit>
#include <cstring>
#include <limits>
#include <span>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::tiles::row_codec {

using u8 = std::uint8_t;
using u16 = std::uint16_t;
using u32 = std::uint32_t;
using i32 = std::int32_t;
using i64 = std::int64_t;

enum class scalar : u8 {
    invalid,
    boolean = 1,
    byte = 2,
    material = 3,
    count = 4,
    revision = 5,
    integer = 7,
    wide = 8,
    single = 9,
    utf8 = 11,
    bytes = 12,
    raw_utf16_le = 0x10
};

/// The number, the type, the presence and the length in front of each field.
inline constexpr std::size_t field_header_size = 10;

template <class T> inline constexpr scalar type_code = scalar::invalid;
template <> inline constexpr scalar type_code<bool> = scalar::boolean;
template <> inline constexpr scalar type_code<u8> = scalar::byte;
template <> inline constexpr scalar type_code<u16> = scalar::material;
template <> inline constexpr scalar type_code<u32> = scalar::count;
template <> inline constexpr scalar type_code<std::uint64_t> = scalar::revision;
template <> inline constexpr scalar type_code<i32> = scalar::integer;
template <> inline constexpr scalar type_code<i64> = scalar::wide;
template <> inline constexpr scalar type_code<float> = scalar::single;

inline u32 narrow(std::size_t size) {
    if (size > std::numeric_limits<u32>::max())
        throw invalid_manifest_row{};
    return static_cast<u32>(size);
}

/// Refuses a text that no row can hold.
inline void require_text(const nullable_manifest_text& value) {
    if (!value)
        return;
    if (const auto* units = std::get_if<std::u16string>(&*value)) {
        if (units->size() > std::numeric_limits<u32>::max() / 2)
            throw invalid_manifest_row{};
        return;
    }
    const auto& bytes = std::get<std::string>(*value);
    if (!abi::valid_utf8(bytes))
        throw invalid_manifest_row{};
    static_cast<void>(narrow(bytes.size()));
}

/// The length of a layer in its row.
template <class T> u32 layer_bytes(const layer<T>& values) {
    if (values.size() > std::numeric_limits<u32>::max() / sizeof(T))
        throw invalid_manifest_row{};
    return static_cast<u32>(values.size() * sizeof(T));
}

template <typename T>
using bits = std::conditional_t<sizeof(T) == 8, std::uint64_t,
                                std::conditional_t<sizeof(T) == 4, u32, std::conditional_t<sizeof(T) == 2, u16, u8>>>;

class writer {
  public:
    template <class T> void number(u32 id, T value) {
        static_assert(type_code<T> != scalar::invalid);
        header(id, type_code<T>, true, sizeof(T));
        append(std::bit_cast<bits<T>>(value));
    }

    void string(u32 id, const nullable_manifest_text& value) {
        require_text(value);
        if (!value) {
            header(id, scalar::utf8, false, 0);
            return;
        }
        if (const auto* units = std::get_if<std::u16string>(&*value)) {
            header(id, scalar::raw_utf16_le, true, narrow(units->size() * 2));
            for (const auto unit : *units)
                append(static_cast<u16>(unit));
            return;
        }
        const auto& bytes = std::get<std::string>(*value);
        header(id, scalar::utf8, true, narrow(bytes.size()));
        bytes_ += bytes;
    }

    template <class T> void layer(u32 id, const std::optional<tiles::layer<T>>& values) {
        if (!values) {
            header(id, scalar::bytes, false, 0);
            return;
        }
        header(id, scalar::bytes, true, layer_bytes(*values));
        for (const auto value : *values)
            append(std::bit_cast<bits<T>>(value));
    }

    void raw_layer(u32 id, const std::optional<std::span<const std::byte>>& values) {
        header(id, scalar::bytes, values.has_value(), values ? narrow(values->size()) : 0);
        if (values && !values->empty()) {
            const auto offset = bytes_.size();
            bytes_.resize(offset + values->size());
            std::memcpy(bytes_.data() + offset, values->data(), values->size());
        }
    }

    void density(const std::vector<std::byte>& bytes) { raw_layer(34, std::span(bytes)); }

    void tags(u32 id, const std::optional<manifest_text_rows>& values) {
        if (!values) {
            tag_count(id, std::nullopt);
            return;
        }
        tag_count(id, narrow(values->size()));
        for (const auto& tag : *values)
            string(id + 1, tag);
    }

    void tag_count(u32 id, std::optional<u32> length) {
        if (length)
            number(id, *length);
        else
            header(id, type_code<u32>, false, 0);
    }

    void action(u32 id, block_action action, bool present) {
        if (action > block_action::replace || (action == block_action::replace) != present)
            throw invalid_manifest_row{};
        number(id, static_cast<u8>(action));
    }

    size_t size() const noexcept { return bytes_.size(); }

    std::string finish() {
        for (unsigned i = 0; i < 4; ++i)
            bytes_[i] = static_cast<char>((fields_ >> (8U * i)) & 0xffU);
        return std::move(bytes_);
    }

  private:
    template <class T> void append(T value) {
        for (unsigned i = 0; i < sizeof(T); ++i)
            bytes_.push_back(static_cast<char>((static_cast<std::uint64_t>(value) >> (8U * i)) & 0xffU));
    }

    void header(u32 id, scalar type, bool present, u32 length) {
        if (fields_ == std::numeric_limits<u32>::max())
            throw invalid_manifest_row{};
        ++fields_;
        append(id);
        append(static_cast<u8>(type));
        append(static_cast<u8>(present));
        append(length);
    }

    std::string bytes_ = std::string(4, '\0');
    u32 fields_ = 0;
};

class reader {
  public:
    explicit reader(std::string_view data) : bytes_(data), fields_(take<u32>()) {}

    template <class T> T number(u32 id) {
        static_assert(type_code<T> != scalar::invalid);
        if (!header(id, type_code<T>) || length_ != sizeof(T))
            throw invalid_manifest_row{};
        if constexpr (std::is_same_v<T, bool>) {
            const auto value = take<u8>();
            if (value > 1)
                throw invalid_manifest_row{};
            return value != 0;
        } else {
            return std::bit_cast<T>(take<bits<T>>());
        }
    }

    u32 count(u32 id) {
        const auto value = number<u32>(id);
        if (value > fields_ || value > bytes_.size() / field_header_size)
            throw invalid_manifest_row{};
        return value;
    }

    nullable_manifest_text string(u32 id) {
        const bool raw = bytes_.size() >= 5 && static_cast<u8>(bytes_[4]) == static_cast<u8>(scalar::raw_utf16_le);
        if (!header(id, raw ? scalar::raw_utf16_le : scalar::utf8))
            return std::nullopt;
        if (raw) {
            if ((length_ & 1U) != 0)
                throw invalid_manifest_row{};
            std::u16string units(length_ / 2, u'\0');
            for (auto& unit : units)
                unit = static_cast<char16_t>(take<u16>());
            return units;
        }
        const auto value = bytes_.substr(0, length_);
        if (!abi::valid_utf8(value))
            throw invalid_manifest_row{};
        bytes_.remove_prefix(length_);
        return std::string(value);
    }

    std::optional<std::span<const std::byte>> layer(u32 id) {
        if (!header(id, scalar::bytes))
            return std::nullopt;
        auto data = std::as_bytes(std::span(bytes_.substr(0, length_)));
        bytes_.remove_prefix(length_);
        return data;
    }

    std::vector<std::byte> density() {
        if (!header(34, scalar::bytes))
            throw invalid_manifest_row{};
        const auto data = std::as_bytes(std::span(bytes_.substr(0, length_)));
        bytes_.remove_prefix(length_);
        return {data.begin(), data.end()};
    }

    std::optional<manifest_text_rows> tags(u32 id) {
        if (!header(id, type_code<u32>))
            return std::nullopt;
        if (length_ != 4)
            throw invalid_manifest_row{};
        manifest_text_rows values;
        for (auto n = take<u32>(); n != 0; --n)
            values.push_back(string(id + 1));
        return values;
    }

    block_action action(u32 id) {
        const auto value = static_cast<block_action>(number<u8>(id));
        if (value > block_action::replace)
            throw invalid_manifest_row{};
        return value;
    }

    bool done() const { return fields_ == 0 && bytes_.empty(); }

  private:
    template <class T> T take() {
        if (bytes_.size() < sizeof(T))
            throw invalid_manifest_row{};
        std::uint64_t value = 0;
        for (unsigned i = 0; i < sizeof(T); ++i)
            value |= static_cast<std::uint64_t>(static_cast<u8>(bytes_[i])) << (8U * i);
        bytes_.remove_prefix(sizeof(T));
        return static_cast<T>(value);
    }

    bool header(u32 id, scalar type) {
        if (fields_ == 0 || take<u32>() != id || take<u8>() != static_cast<u8>(type))
            throw invalid_manifest_row{};
        --fields_;
        const auto present = take<u8>();
        length_ = take<u32>();
        if (present > 1 || (present == 0 && length_ != 0) || length_ > bytes_.size())
            throw invalid_manifest_row{};
        return present != 0;
    }

    std::string_view bytes_;
    u32 fields_;
    u32 length_ = 0;
};

} // namespace khaoz::worlddata::tiles::row_codec
