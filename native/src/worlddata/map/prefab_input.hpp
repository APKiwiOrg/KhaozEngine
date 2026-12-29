#pragma once

#include "map_json.hpp"
#include "map_text.hpp"
#include "map_write.hpp"
#include "root_block.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::prefab_wire {

using reason = refusal_reason;

class texts {
  public:
    std::string_view intern(std::string value) {
        const auto at = values_.lower_bound(value);
        if (at != values_.end() && *at == value)
            return *at;
        return *values_.emplace_hint(at, std::move(value));
    }

  private:
    std::set<std::string, std::less<>> values_;
};

template <std::size_t Count> class object_fields {
  public:
    object_fields(const json_value& value, const std::array<std::string_view, Count>& names) : names_(names) {
        value.for_each_member([&](const raw_text& raw, const json_value& member) {
            const auto name = raw.escaped ? readable_text(raw) : std::string{};
            const auto at = find(raw.escaped ? std::string_view(name) : raw.raw);
            if (at != Count)
                members_[at] = member;
        });
    }

    const json_value& operator[](std::size_t at) const {
        const auto& member = members_[at];
        if (!member)
            refuse_unreadable();
        return *member;
    }
    [[nodiscard]] bool has(std::size_t at) const { return members_[at].has_value(); }
    [[nodiscard]] std::size_t find(std::string_view name) const {
        return static_cast<std::size_t>(std::ranges::find(names_, name) - names_.begin());
    }
    void require(std::size_t at, std::string_view path) const {
        if (!has(at))
            reject(refusal(reason::schema_member_missing).field_path(std::string_view(member_path(path, names_[at]))));
    }

  private:
    const std::array<std::string_view, Count>& names_;
    std::array<std::optional<json_value>, Count> members_;
};

[[nodiscard]] std::string_view exact_enum(const json_value& value, std::span<const std::string_view> names,
                                          std::string_view enum_type, std::string_view path);
void check_kind(const json_value& value, json_kind kind, std::string_view path);
inline constexpr std::int64_t max_prefab_payload_bytes = 268'435'456;

struct limits {
    std::int64_t instances = 65'536;
    std::int64_t children = 1'048'576;
    std::int64_t references = 262'144;
    std::int64_t patches = 1'048'576;
    std::int64_t records = 4'194'304;
    std::int64_t geometry = 16'777'216;
    std::int64_t entries = 2'097'152;
    std::int64_t overrides = 1'048'576;
    std::int64_t transfers = 1'048'576;
    std::int64_t payload_bytes = max_prefab_payload_bytes;
};

void require_payload_bytes(std::int64_t bytes, std::int64_t limit);
struct collection_usage {
    std::array<std::int64_t, 9> totals{};
    std::int64_t edges = 0;
    std::int64_t patches = 0;
    std::int64_t records = 0;
    std::int64_t geometry = 0;

    void add(const collection_usage& other) noexcept;
    void add_children(std::int64_t count) noexcept;
    [[nodiscard]] bool fits(const limits& budget = {}) const noexcept;
};

[[nodiscard]] collection_usage measure_collections(const json_value& value);
void preflight_collections(const json_value& value, const limits& budget = {});
void preflight_payload(const json_value& value, const limits& budget = {});
void preflight(const json_value& value, const limits& budget = {});

inline std::string_view text(texts& storage, const json_value& value, std::string_view path) {
    check_kind(value, json_kind::string, path);
    return storage.intern(readable_text(value.string()));
}

template <typename T> T integer(const json_value& value, std::string_view path) {
    check_kind(value, json_kind::number, path);
    T result{};
    if (!parse_integer(value.number(), result))
        refuse_value(path);
    return result;
}

template <typename T> T number(const fp::FpScope& scope, const json_value& value, std::string_view path) {
    check_kind(value, json_kind::number, path);
    T result{};
    (void)json::parse_number(scope, value.number(), result);
    return result;
}

template <typename Read> auto list(const json_value& value, std::string_view path, Read read) {
    check_kind(value, json_kind::array, path);
    std::vector<decltype(read(value, path))> rows;
    value.for_each_element(
        [&](std::size_t at, const json_value& item) { rows.push_back(read(item, item_path(path, at))); });
    return rows;
}

template <typename Read> void read_fields(const json_value& value, std::string_view path, Read read) {
    check_kind(value, json_kind::object, path);
    value.for_each_member([&](const raw_text& raw, const json_value& member) {
        const auto name = raw.escaped ? readable_text(raw) : std::string{};
        const auto submitted = raw.escaped ? std::string_view(name) : raw.raw;
        const auto at = member_path(path, submitted);
        if (!read(submitted, member, at))
            refuse_value(at);
    });
}

template <typename Row, typename Key> auto ordered_rows(std::span<const Row> values, Key key) {
    return stable_row_order(values, [&](const Row& left, const Row& right) {
        const auto a = key(left);
        const auto b = key(right);
        for (std::size_t i = 0; i < a.size(); ++i)
            if (const auto order = ordinal_compare(a[i], b[i]); order != 0)
                return order;
        return 0;
    });
}

template <typename Row, typename Key, typename Write>
void write_sorted(form_writer& out, std::span<const Row> values, Key key, Write write) {
    const auto rows = ordered_rows(values, key);
    out.array([&] {
        for (const auto* row : rows)
            write(*row);
    });
}

} // namespace khaoz::worlddata::map::prefab_wire
