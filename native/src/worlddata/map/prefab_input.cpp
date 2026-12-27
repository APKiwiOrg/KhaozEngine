#include "prefab_input.hpp"

#include <array>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

constexpr std::int64_t geometry_limit = 16'777'216;
constexpr std::int64_t edge_limit = 262'144;
constexpr std::int64_t patch_limit = 1'048'576;
constexpr std::int64_t record_limit = 4'194'304;
constexpr std::int64_t payload_limit = 268'435'456;

struct capacity {
    std::string_view name;
    std::int64_t limit;
    bool aggregate = false;
};

constexpr std::array capacities{
    capacity{"instances", 65'536, true},
    capacity{"children", 1'048'576, true},
    capacity{"entries", 2'097'152, true},
    capacity{"overrides", 1'048'576, true},
    capacity{"transfers", 1'048'576, true},
    capacity{"attachments", 1'048'576, true},
    capacity{"materializedAttachments", 1'048'576, true},
    capacity{"references", edge_limit},
    capacity{"patches", patch_limit},
};

constexpr std::array<std::string_view, 19> nullable{"numericId",
                                                    "parentSpace",
                                                    "owner",
                                                    "shadowExclusion",
                                                    "instanceId",
                                                    "previous",
                                                    "transform",
                                                    "assetId",
                                                    "tags",
                                                    "parent",
                                                    "aliasOf",
                                                    "sourcePatch",
                                                    "heightUnits",
                                                    "opening",
                                                    "surfaceId",
                                                    "bandTop",
                                                    "paintTargetSurfaceId",
                                                    "indoorSpan",
                                                    "anchor"};
constexpr std::array<std::string_view, 5> nullable_support{"surfaceId", "spaceId", "referenceY", "searchBelow",
                                                           "searchAbove"};

void require_count(std::int64_t count, std::int64_t limit, std::string_view budget, std::string_view path) {
    if (count > limit)
        reject(refusal(reason::work_capacity_exceeded)
                   .budget(budget)
                   .actual_count(count)
                   .limit(limit)
                   .field_path(path)
                   .operation("MapPrefabCapacity"));
}

class capacity_walk {
  public:
    // The root already checked text, duplicates and the 64-level depth limit.
    void visit(const json_value& value, std::string_view name, std::string_view path, std::string_view parent = "") {
        switch (value.kind()) {
        case json_kind::object:
            object(value, name, path);
            break;
        case json_kind::array:
            array(value, name, path, parent);
            break;
        case json_kind::null:
            if ((name == "parentSpace" && parent == "indoorSpan") ||
                (std::ranges::find(nullable, name) == nullable.end() &&
                 !(parent == "supportBinding" && std::ranges::find(nullable_support, name) != nullable_support.end())))
                reject(refusal(reason::schema_value_required).field_path(path));
            break;
        default:
            break;
        }
    }

  private:
    void object(const json_value& value, std::string_view name, std::string_view path) {
        constexpr std::array<std::string_view, 4> names{"width", "depth", "heightMode", "supportBinding"};
        const object_fields fields(value, names);
        if (fields.has(0) && fields.has(1)) {
            std::int32_t width{};
            std::int32_t depth{};
            if (fields[0].kind() != json_kind::number || !parse_integer(fields[0].number(), width) ||
                fields[1].kind() != json_kind::number || !parse_integer(fields[1].number(), depth))
                refuse_unreadable();
            if (width < 1 || width > 64 || depth < 1 || depth > 64)
                reject(refusal(reason::bounds_invalid).width(width).depth(depth).field_path(path));
            geometry_ += static_cast<std::int64_t>(width + 1) * (depth + 1) + width * depth;
            require_count(geometry_, geometry_limit, "GeometryElements", path);
        }
        if (fields.has(2) && fields.has(3)) {
            fields[3].for_each_member([&](const raw_text& raw, const json_value& member) {
                if (member.kind() == json_kind::null)
                    reject(refusal(reason::schema_value_required)
                               .field_path(std::string_view(
                                   member_path(member_path(path, "supportBinding"), readable_text(raw)))));
            });
        }
        value.for_each_member([&](const raw_text& raw, const json_value& child) {
            const auto decoded = raw.escaped ? readable_text(raw) : std::string{};
            const auto member = raw.escaped ? std::string_view(decoded) : raw.raw;
            visit(child, member, member_path(path, member), name);
        });
    }

    void array(const json_value& value, std::string_view name, std::string_view path, std::string_view parent) {
        std::int64_t count = 0;
        value.for_each_element([&](std::size_t, const json_value&) { ++count; });
        const auto found = std::ranges::find(capacities, name, &capacity::name);
        if (found != capacities.end() && found->aggregate) {
            auto& total = totals_[static_cast<std::size_t>(found - capacities.begin())];
            total += count;
            if (total > found->limit)
                require_count(total, found->limit, std::string("Aggregate.").append(name), path);
        }
        require_count(count, found == capacities.end() ? geometry_limit : found->limit, name, path);
        if (name == "references")
            edges_ += count;
        if (name == "patches")
            patches_ += count;
        if (name == "records")
            records_ += count;
        geometry_ += count;
        require_count(edges_, edge_limit, "Aggregate.ReferenceEdges", path);
        require_count(patches_, patch_limit, "Aggregate.Patches", path);
        require_count(records_, record_limit, "Aggregate.Records", path);
        require_count(geometry_, geometry_limit, "Aggregate.GeometryElements", path);
        value.for_each_element(
            [&](std::size_t index, const json_value& child) { visit(child, name, item_path(path, index), parent); });
    }

    std::array<std::int64_t, capacities.size()> totals_{};
    std::int64_t edges_ = 0;
    std::int64_t patches_ = 0;
    std::int64_t records_ = 0;
    std::int64_t geometry_ = 0;
};

} // namespace

void preflight(const json_value& value) {
    const auto bytes = value.compact_size();
    if (bytes > payload_limit)
        reject(refusal(reason::work_capacity_exceeded)
                   .budget("PayloadBytes")
                   .actual_byte_count(bytes)
                   .limit(payload_limit)
                   .field_path("ByteLength")
                   .operation("MapPrefabCapacity"));
    capacity_walk{}.visit(value, "", "$");
}

std::string_view exact_enum(const json_value& value, std::span<const std::string_view> names,
                            std::string_view enum_type, std::string_view path) {
    auto error = refusal(reason::schema_enum_unsupported).enum_type(enum_type).field_path(path);
    if (value.kind() == json_kind::string) {
        const auto decoded = readable_text(value.string());
        const auto at = std::ranges::find(names, decoded);
        if (at != names.end())
            return *at;
        error.actual_text(std::string_view(decoded));
    }
    reject(error);
}

void check_kind(const json_value& value, json_kind kind, std::string_view path) {
    if (value.kind() != kind)
        refuse_value(path);
}

} // namespace khaoz::worlddata::map::prefab_wire
