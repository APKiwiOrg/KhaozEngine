#pragma once

#include "worlddata/map/json_value.hpp"
#include "worlddata/map/normal_form.hpp"

#include <algorithm>
#include <cstdint>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_random {

class random_bits {
  public:
    explicit random_bits(std::uint64_t seed) : state_(seed) {}

    [[nodiscard]] std::uint64_t below(std::uint64_t bound) {
        auto bits = (state_ += 0x9e3779b97f4a7c15ULL);
        bits = (bits ^ (bits >> 30U)) * 0xbf58476d1ce4e5b9ULL;
        bits = (bits ^ (bits >> 27U)) * 0x94d049bb133111ebULL;
        return (bits ^ (bits >> 31U)) % bound;
    }

    template <typename T> void shuffle(std::vector<T>& rows) {
        for (auto remaining = rows.size(); remaining > 1; --remaining)
            std::swap(rows[remaining - 1], rows[static_cast<std::size_t>(below(remaining))]);
    }

  private:
    std::uint64_t state_;
};

class row {
  public:
    using list = std::vector<row>;

    static row read(std::string_view bytes);
    static row text(std::string_view value);
    static row integer(std::int64_t value);
    static row number(double value);
    static row flag(bool value);

    [[nodiscard]] const row* find(std::string_view name) const;
    [[nodiscard]] const row& get(std::string_view name) const;
    [[nodiscard]] row& get(std::string_view name);
    [[nodiscard]] const list& elements() const;
    [[nodiscard]] list& elements();
    [[nodiscard]] std::string text() const;
    [[nodiscard]] bool enabled() const { return kind_ == json_kind::boolean && scalar_ == "true"; }
    [[nodiscard]] bool is_null() const { return kind_ == json_kind::null; }

    void set(std::string_view name, row value);
    [[nodiscard]] std::string json() const;

  private:
    using json_kind = khaoz::worlddata::map::json_kind;

    explicit row(json_kind kind) : kind_(kind) {}
    static row read(const khaoz::worlddata::map::json_value& value);
    [[nodiscard]] std::size_t required_member(std::string_view name) const;
    void require_array() const;
    void write(khaoz::worlddata::map::form_writer& out) const;

    std::string scalar_;
    json_kind kind_;
    std::vector<std::string> names_;
    list children_;
};

} // namespace map_random
