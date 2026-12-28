#pragma once

#include "asset_manifest.hpp"

#include "json_value.hpp"
#include "map_json.hpp"
#include "refusal_error.hpp"
#include "typed_value.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::asset_wire {

using reason = refusal_reason;

inline constexpr std::array<std::string_view, 3> manifest_fields{"payloadVersion", "assets", "resources"};
inline constexpr std::array<std::string_view, 3> resource_fields{"reference", "kind", "dependencies"};
inline constexpr std::array<std::string_view, 4> reference_fields{"id", "path", "sha256", "payloadVersion"};
inline constexpr std::array<std::string_view, 16> descriptor_fields{
    "id",
    "meshResourceId",
    "collisionResourceId",
    "selectionResourceId",
    "supportResourceIds",
    "materialResourceIds",
    "lodResourceIds",
    "lightResourceIds",
    "sourceUnitsToMetres",
    "renderBounds",
    "lodBounds",
    "lightBounds",
    "source",
    "license",
    "category",
    "textured",
};
inline constexpr std::array<std::string_view, 2> bounds_fields{"min", "max"};
inline constexpr std::array<std::string_view, 3> vector_fields{"x", "y", "z"};

void reject_duplicate_members(const json_value& root);
[[nodiscard]] refusal with_json_position(refusal detail, std::string_view text, std::size_t offset) noexcept;
[[nodiscard]] std::size_t token_end(const json_value& value);
[[nodiscard]] std::size_t object_end(const json_value& value);

class manifest_shape {
  public:
    manifest_shape(const fp::FpScope& scope, std::string_view text) noexcept : scope_(scope), text_(text) {}
    void check(const json_value& root, asset_entry_budget& count) const;

  private:
    template <std::size_t Count, typename Read>
    void object(const json_value& value, std::string_view path, const std::array<std::string_view, Count>& fields,
                std::uint32_t required, Read read) const {
        kind(value, path, json_kind::object);
        std::uint32_t seen = 0;
        value.for_each_member([&](const raw_text& raw, const json_value& member) {
            const auto name = readable_text(raw);
            const auto field = std::ranges::find(fields, name);
            const auto at = member_path(path, name);
            if (field == fields.end())
                fail(at, member.tokens().position());
            const auto index = static_cast<std::size_t>(field - fields.begin());
            seen |= std::uint32_t{1} << index;
            read(index, member, at);
        });
        if ((seen & required) != required)
            fail(path, object_end(value));
    }

    [[nodiscard]] refusal locate(refusal detail, std::size_t position) const noexcept;
    [[noreturn]] void fail(std::string_view path, std::size_t position) const;
    void kind(const json_value& value, std::string_view path, json_kind expected) const;
    void text(const json_value& value, std::string_view path) const;
    void version(const json_value& value, std::string_view path) const;
    void strings(const json_value& value, std::string_view path, asset_entry_budget& count) const;
    void resource(const json_value& value, std::string_view path, asset_entry_budget& count) const;
    void descriptor(const json_value& value, std::string_view path, asset_entry_budget& count) const;
    void vector(const json_value& value) const;
    void bounds(const json_value& value, std::string_view path) const;

    const fp::FpScope& scope_;
    std::string_view text_;
};

} // namespace khaoz::worlddata::map::asset_wire
