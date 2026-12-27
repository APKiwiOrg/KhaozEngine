#include "prefab_input.hpp"

#include "member_name.hpp"

#include <array>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

struct capacity {
    std::string_view name;
    std::int64_t limits::* limit;
    bool aggregate = false;
};

constexpr std::array capacities{
    capacity{"instances", &limits::instances, true},
    capacity{"children", &limits::children, true},
    capacity{"entries", &limits::entries, true},
    capacity{"overrides", &limits::overrides, true},
    capacity{"transfers", &limits::transfers, true},
    capacity{"attachments", &limits::transfers, true},
    capacity{"materializedAttachments", &limits::transfers, true},
    capacity{"references", &limits::references},
    capacity{"patches", &limits::patches},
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
    explicit capacity_walk(const limits& budget) : budget_(budget) {}

    void read(const json_value& value) {
        visit(value, "", "");
        while (!stack_.empty()) {
            auto& frame = stack_.back();
            path_.resize(frame.path_length);
            const auto next = frame.items.next();
            if (!next) {
                stack_.pop_back();
                continue;
            }
            if (next->name) {
                auto name = readable_text(*next->name);
                append_property(path_, name);
                visit(next->value, std::move(name), frame.name);
            } else {
                path_ = item_path(path_, frame.index++);
                visit(next->value, frame.name, frame.parent);
            }
        }
    }

  private:
    struct frame {
        json_children items;
        std::string name;
        std::string parent;
        std::size_t path_length;
        std::size_t index = 0;
    };

    void visit(const json_value& value, std::string name, std::string_view parent) {
        switch (value.kind()) {
        case json_kind::object:
            object(value, path_);
            break;
        case json_kind::array:
            array(value, name, path_);
            break;
        case json_kind::null:
            if ((name == "parentSpace" && parent == "indoorSpan") ||
                (std::ranges::find(nullable, name) == nullable.end() &&
                 !(parent == "supportBinding" && std::ranges::find(nullable_support, name) != nullable_support.end())))
                reject(refusal(reason::schema_value_required).field_path(std::string_view(path_)));
            return;
        default:
            return;
        }
        stack_.push_back({json_children(value), std::move(name), std::string(parent), path_.size()});
    }

    void object(const json_value& value, std::string_view path) {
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
            geometry_ += static_cast<std::int64_t>(width + 1) * (depth + 1) + static_cast<std::int64_t>(width) * depth;
            require_count(geometry_, budget_.geometry, "GeometryElements", path);
        }
        if (fields.has(2) && fields.has(3)) {
            fields[3].for_each_member([&](const raw_text& raw, const json_value& member) {
                if (member.kind() == json_kind::null)
                    reject(refusal(reason::schema_value_required)
                               .field_path(std::string_view(
                                   member_path(member_path(path, "supportBinding"), readable_text(raw)))));
            });
        }
    }

    void array(const json_value& value, std::string_view name, std::string_view path) {
        std::int64_t count = 0;
        value.for_each_element([&](std::size_t, const json_value&) { ++count; });
        const auto found = std::ranges::find(capacities, name, &capacity::name);
        const auto limit = found == capacities.end() ? budget_.geometry : budget_.*found->limit;
        if (found != capacities.end() && found->aggregate) {
            auto& total = totals_[static_cast<std::size_t>(found - capacities.begin())];
            total += count;
            if (total > limit)
                require_count(total, limit, std::string("Aggregate.").append(name), path);
        }
        require_count(count, limit, name, path);
        if (name == "references")
            edges_ += count;
        if (name == "patches")
            patches_ += count;
        if (name == "records")
            records_ += count;
        geometry_ += count;
        require_count(edges_, budget_.references, "Aggregate.ReferenceEdges", path);
        require_count(patches_, budget_.patches, "Aggregate.Patches", path);
        require_count(records_, budget_.records, "Aggregate.Records", path);
        require_count(geometry_, budget_.geometry, "Aggregate.GeometryElements", path);
    }

    const limits& budget_;
    std::string path_ = "$";
    std::vector<frame> stack_;
    std::array<std::int64_t, capacities.size()> totals_{};
    std::int64_t edges_ = 0;
    std::int64_t patches_ = 0;
    std::int64_t records_ = 0;
    std::int64_t geometry_ = 0;
};

} // namespace

void require_payload_bytes(std::int64_t bytes, std::int64_t limit) {
    if (bytes > limit)
        reject(refusal(reason::work_capacity_exceeded)
                   .budget("PayloadBytes")
                   .actual_byte_count(bytes)
                   .limit(limit)
                   .field_path("ByteLength")
                   .operation("MapPrefabCapacity"));
}

void preflight_collections(const json_value& value, const limits& budget) { capacity_walk(budget).read(value); }

void preflight(const json_value& value, const limits& budget) {
    require_payload_bytes(value.compact_size(), budget.payload_bytes);
    preflight_collections(value, budget);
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
