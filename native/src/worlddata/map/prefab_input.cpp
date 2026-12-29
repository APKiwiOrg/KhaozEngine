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

enum class name_role : std::uint8_t {
    ordinary,
    nullable,
    nullable_in_binding,
    parent_space,
    indoor_span,
    support_binding,
    references,
    patches,
    records
};

struct property_name {
    std::size_t offset = 0;
    std::size_t length = 0;
    const capacity* collection = nullptr;
    name_role role = name_role::ordinary;
};

name_role role_of(std::string_view name) {
    if (name == "parentSpace")
        return name_role::parent_space;
    if (name == "indoorSpan")
        return name_role::indoor_span;
    if (name == "supportBinding")
        return name_role::support_binding;
    if (name == "references")
        return name_role::references;
    if (name == "patches")
        return name_role::patches;
    if (name == "records")
        return name_role::records;
    if (std::ranges::find(nullable, name) != nullable.end())
        return name_role::nullable;
    if (std::ranges::find(nullable_support, name) != nullable_support.end())
        return name_role::nullable_in_binding;
    return name_role::ordinary;
}

bool admits_null(const property_name& name, name_role parent) {
    switch (name.role) {
    case name_role::nullable:
    case name_role::indoor_span:
        return true;
    case name_role::parent_space:
        return parent != name_role::indoor_span;
    case name_role::nullable_in_binding:
        return parent == name_role::support_binding;
    default:
        return false;
    }
}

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
    explicit capacity_walk(const limits& budget, bool check_members = false)
        : budget_(budget), check_members_(check_members) {}

    void read(const json_value& value) {
        visit(value, {}, name_role::ordinary);
        while (!stack_.empty()) {
            auto& frame = stack_.back();
            path_.resize(frame.path_length);
            const auto next = frame.items.next();
            if (!next) {
                stack_.pop_back();
                continue;
            }
            if (next->name) {
                const auto decoded = next->name->escaped ? readable_text(*next->name) : std::string{};
                const auto name = next->name->escaped ? std::string_view(decoded) : next->name->raw;
                if (frame.names && !frame.names->emplace(name).second)
                    reject(refusal(reason::schema_member_duplicate).field_path(std::string_view(path_)));
                visit(next->value, append_name(name), frame.name.role);
            } else {
                append_index(frame.index++);
                visit(next->value, frame.name, frame.parent);
            }
        }
    }

    [[nodiscard]] collection_usage usage() const noexcept { return {totals_, edges_, patches_, records_, geometry_}; }

  private:
    struct insensitive {
        bool operator()(std::string_view left, std::string_view right) const { return member_name_before(left, right); }
    };

    struct frame {
        json_children items;
        property_name name;
        name_role parent;
        std::size_t path_length;
        std::size_t index = 0;
        std::optional<std::set<std::string, insensitive>> names;
    };

    property_name append_name(std::string_view name) {
        const auto before = path_.size();
        append_property(path_, name);
        const auto suffix = path_[before] == '[' ? 2U : 0U;
        const auto found = std::ranges::find(capacities, name, &capacity::name);
        const auto* collection = found == capacities.end() ? nullptr : &*found;
        return {path_.size() - suffix - name.size(), name.size(), collection, role_of(name)};
    }

    void append_index(std::size_t index) {
        std::array<char, 24> digits{};
        const auto end = std::to_chars(digits.data(), digits.data() + digits.size(), index).ptr;
        path_.push_back('[');
        path_.append(digits.data(), end);
        path_.push_back(']');
    }

    void visit(const json_value& value, property_name name, name_role parent) {
        const auto kind = value.kind();
        switch (kind) {
        case json_kind::object:
            object(value, path_);
            break;
        case json_kind::array:
            array(value, name, path_);
            break;
        case json_kind::null:
            if (!admits_null(name, parent))
                reject(refusal(reason::schema_value_required).field_path(std::string_view(path_)));
            return;
        default:
            return;
        }
        stack_.push_back({json_children(value), name, parent, path_.size(), 0, std::nullopt});
        if (check_members_ && kind == json_kind::object)
            stack_.back().names.emplace();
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

    void array(const json_value& value, property_name name, std::string_view path) {
        std::int64_t count = 0;
        value.for_each_element([&](std::size_t, const json_value&) { ++count; });
        const auto* found = name.collection;
        const auto limit = found == nullptr ? budget_.geometry : budget_.*found->limit;
        const auto submitted_name = std::string_view(path).substr(name.offset, name.length);
        if (found != nullptr && found->aggregate) {
            auto& total = totals_[static_cast<std::size_t>(found - capacities.data())];
            total += count;
            if (total > limit)
                require_count(total, limit, std::string("Aggregate.").append(submitted_name), path);
        }
        require_count(count, limit, submitted_name, path);
        if (name.role == name_role::references)
            edges_ += count;
        if (name.role == name_role::patches)
            patches_ += count;
        if (name.role == name_role::records)
            records_ += count;
        geometry_ += count;
        require_count(edges_, budget_.references, "Aggregate.ReferenceEdges", path);
        require_count(patches_, budget_.patches, "Aggregate.Patches", path);
        require_count(records_, budget_.records, "Aggregate.Records", path);
        require_count(geometry_, budget_.geometry, "Aggregate.GeometryElements", path);
    }

    const limits& budget_;
    bool check_members_;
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

void collection_usage::add(const collection_usage& other) noexcept {
    for (std::size_t i = 0; i < totals.size(); ++i)
        totals[i] += other.totals[i];
    edges += other.edges;
    patches += other.patches;
    records += other.records;
    geometry += other.geometry;
}

void collection_usage::add_children(std::int64_t count) noexcept {
    constexpr auto children = std::ranges::find(capacities, "children", &capacity::name) - capacities.begin();
    totals[static_cast<std::size_t>(children)] += count;
    geometry += count;
}

bool collection_usage::fits(const limits& budget) const noexcept {
    static_assert(std::tuple_size_v<decltype(totals)> == capacities.size());
    for (std::size_t i = 0; i < totals.size(); ++i)
        if (totals[i] > budget.*capacities[i].limit)
            return false;
    return edges <= budget.references && patches <= budget.patches && records <= budget.records &&
           geometry <= budget.geometry;
}

collection_usage measure_collections(const json_value& value) {
    const limits budget;
    capacity_walk walk(budget);
    walk.read(value);
    return walk.usage();
}

void preflight_collections(const json_value& value, const limits& budget) { capacity_walk(budget).read(value); }

void preflight_payload(const json_value& value, const limits& budget) { capacity_walk(budget, true).read(value); }

void preflight(const json_value& value, const limits& budget) {
    require_payload_bytes(value.compact_size(), budget.payload_bytes);
    preflight_collections(value, budget);
}

std::string_view exact_enum(const json_value& value, std::span<const std::string_view> names,
                            std::string_view enum_type, std::string_view path) {
    const auto error = [&] { return refusal(reason::schema_enum_unsupported).enum_type(enum_type).field_path(path); };
    if (value.kind() == json_kind::string) {
        const auto decoded = readable_text(value.string());
        const auto at = std::ranges::find(names, decoded);
        if (at != names.end())
            return *at;
        reject(error().actual_text(std::string_view(decoded)));
    }
    reject(error());
}

void check_kind(const json_value& value, json_kind kind, std::string_view path) {
    if (value.kind() != kind)
        refuse_value(path);
}

} // namespace khaoz::worlddata::map::prefab_wire
