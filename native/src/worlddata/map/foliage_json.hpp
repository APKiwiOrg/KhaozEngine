#pragma once

#include "foliage.hpp"

#include <algorithm>
#include <array>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <utility>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map::foliage {

using reason = refusal_reason;

struct location {
    std::string path = "$";
    std::optional<std::int32_t> index;
    std::optional<std::string_view> layer_id;
    std::optional<coord> key;
    bool track_members = true;

    [[nodiscard]] location property(std::string_view name) const;
    [[nodiscard]] location item(std::string_view name, std::size_t position) const;
    [[nodiscard]] refusal error(reason code) const noexcept;
    [[noreturn]] void reject(reason code) const;
};

[[nodiscard]] std::string_view text_view(const raw_text& raw, std::string& decoded);
void require_object(const json_value& value, const location& at);
[[nodiscard]] std::size_t count_array(const json_value& value, std::string_view name, std::size_t max,
                                      const location& at);
[[nodiscard]] std::size_t compact_byte_count(const json_value& value);
[[nodiscard]] std::size_t encoded_text_size(const raw_text& token);
[[nodiscard]] digest256 parse_digest(std::string_view text);

/// Records the places of a small closed object's members in the codec's declared order.
template <std::size_t N> class object {
  public:
    object(const json_value& value, const location& at, const std::array<std::string_view, N>& names,
           std::size_t required = N) {
        require_object(value, at);
        value.for_each_member([&](const raw_text& raw, const json_value& member) {
            std::string decoded;
            const auto name = text_view(raw, decoded);
            const auto found = std::ranges::find(names, name);
            if (found == names.end())
                at.property(name).reject(reason::schema_member_unknown);
            auto& previous = values_[static_cast<std::size_t>(found - names.begin())];
            if (previous)
                at.property(name).reject(reason::schema_member_duplicate);
            if (member.kind() == json_kind::null)
                at.property(name).reject(reason::schema_value_required);
            previous = member;
        });
        for (std::size_t index = 0; index < required; ++index)
            if (!values_[index])
                at.property(names[index]).reject(reason::schema_value_required);
    }

    [[nodiscard]] const json_value& operator[](std::size_t slot) const {
        const auto& value = values_[slot];
        if (!value)
            throw std::logic_error("missing checked foliage member");
        return *value;
    }
    [[nodiscard]] bool has(std::size_t slot) const { return values_[slot].has_value(); }

  private:
    std::array<std::optional<json_value>, N> values_{};
};

template <typename Read> auto read_rows(const json_value& array, std::size_t count, Read read) {
    std::vector<decltype(read(array, std::size_t{}))> result;
    result.reserve(count);
    array.for_each_element([&](std::size_t index, const json_value& value) { result.push_back(read(value, index)); });
    return result;
}

class values {
  public:
    values(const fp::FpScope& fp, block& result) : fp_(fp), result_(result) {}
    [[nodiscard]] std::string_view text(const json_value& value, const location& at) const;
    [[nodiscard]] float finite(const json_value& value, const location& at) const;
    [[nodiscard]] std::int32_t integer(const json_value& value, const location& at) const;
    [[nodiscard]] std::uint16_t material_id(const json_value& value, const location& at) const;
    [[nodiscard]] static bool boolean(const json_value& value, const location& at);
    void version(const json_value& value, const location& at) const;

    template <typename Enum>
    [[nodiscard]] static Enum name(const json_value& value, const location& at, std::span<const std::string_view> names,
                                   std::string_view type) {
        // The refusal is built only when it is given, because a refusal holds a failed allocation without a throw.
        std::string decoded;
        std::optional<std::string_view> text;
        if (value.kind() == json_kind::string) {
            text = text_view(value.string(), decoded);
            const auto found = std::ranges::find(names, *text);
            if (found != names.end())
                return static_cast<Enum>(found - names.begin());
        }
        auto detail = at.error(reason::schema_enum_unsupported).enum_type(type);
        if (text)
            detail.actual_text(*text);
        khaoz::worlddata::map::reject(detail);
    }

  private:
    [[nodiscard]] std::optional<double> number(const json_value& value) const;
    [[nodiscard]] std::int64_t integer_in(const json_value& value, const location& at, std::int64_t minimum,
                                          std::int64_t maximum) const;

    const fp::FpScope& fp_;
    block& result_;
};

} // namespace khaoz::worlddata::map::foliage
