#include "resource_transforms.hpp"

#include "map_root.hpp"
#include "prefab_input.hpp"

#include <array>

namespace khaoz::worlddata::map {
namespace {

using namespace prefab_wire;

constexpr std::array<std::string_view, 4> row_names{"kind", "ownerId", "transform", "sourceDigest"};
constexpr std::array<std::string_view, 5> pose_names{"x", "y", "z", "yawRadians", "scale"};

void require_row(const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::object)
        return;
    const object_fields fields(value, row_names);
    for (std::size_t i = 0; i < row_names.size(); ++i) {
        fields.require(i, path);
        if (i == 2)
            require_effective_transform(fields[i], member_path(path, row_names[i]));
    }
}

standalone_transform read_row(const fp::FpScope& scope, texts& storage, const json_value& value,
                              std::string_view path) {
    standalone_transform result{};
    read_fields(value, path, [&](std::string_view name, const json_value& field, std::string_view at) {
        if (name == "kind")
            result.kind = child_kind(field, at);
        else if (name == "ownerId")
            result.owner_id = text(storage, field, at);
        else if (name == "transform")
            result.pose = read_effective_transform(scope, field, at);
        else if (name == "sourceDigest")
            result.source_digest = text(storage, field, at);
        else
            return false;
        return true;
    });
    return result;
}

void write_row(form_writer& out, const standalone_transform& row) {
    out.object({{"kind", [&] { out.text(row.kind); }},
                {"ownerId", [&] { out.text(row.owner_id); }},
                {"transform", [&] { write_effective_transform(out, row.pose); }},
                {"sourceDigest", [&] { out.text(row.source_digest); }}});
}

} // namespace

void prefab_wire::require_effective_transform(const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::object)
        return;
    const object_fields fields(value, pose_names);
    for (std::size_t i = 0; i < pose_names.size(); ++i)
        fields.require(i, path);
}

effective_transform prefab_wire::read_effective_transform(const fp::FpScope& scope, const json_value& value,
                                                          std::string_view path) {
    constexpr std::array slots{&effective_transform::x, &effective_transform::y, &effective_transform::z,
                               &effective_transform::yaw_radians, &effective_transform::scale};
    effective_transform result{};
    read_fields(value, path, [&](std::string_view name, const json_value& field, std::string_view at) {
        const auto index = std::ranges::find(pose_names, name) - pose_names.begin();
        if (index == static_cast<std::ptrdiff_t>(slots.size()))
            return false;
        result.*slots[static_cast<std::size_t>(index)] = number<double>(scope, field, at);
        return true;
    });
    return result;
}

void prefab_wire::write_effective_transform(form_writer& out, const effective_transform& pose) {
    out.object({{"x", [&] { out.number(pose.x); }},
                {"y", [&] { out.number(pose.y); }},
                {"z", [&] { out.number(pose.z); }},
                {"yawRadians", [&] { out.number(pose.yaw_radians); }},
                {"scale", [&] { out.number(pose.scale); }}});
}

std::string_view prefab_wire::child_kind(const json_value& value, std::string_view path) {
    constexpr std::array<std::string_view, 10> kinds{"Placement", "Surface", "Record", "Storey",   "WaterMedium",
                                                     "WaterBody", "Light",   "Marker", "RoofLink", "RoofGroup"};
    return exact_enum(value, kinds, "MapPrefabChildKind", path);
}

struct resource_transforms_block::storage {
    texts strings;
    std::vector<standalone_transform> rows;
};

resource_transforms_block::resource_transforms_block() : storage_(std::make_unique<storage>()) {}
resource_transforms_block::~resource_transforms_block() = default;

std::span<const standalone_transform> resource_transforms_block::rows() const noexcept { return storage_->rows; }

void resource_transforms_block::write(form_writer& out) const {
    write_sorted(
        out, rows(), [](const auto& row) { return std::array{row.kind, row.owner_id}; },
        [&](const auto& row) { write_row(out, row); });
}

std::unique_ptr<const root_block> read_resource_transforms(const json_value& value, std::string_view /*path*/) {
    preflight(value);
    value.for_each_element([&](std::size_t index, const json_value& row) {
        require_row(row, item_path("$.nativeResourceTransforms", index));
    });
    auto result = std::unique_ptr<resource_transforms_block>(new resource_transforms_block);
    const fp::FpScope scope;
    result->storage_->rows = list(value, "$", [&](const json_value& item, std::string_view path) {
        return read_row(scope, result->storage_->strings, item, path);
    });
    return result;
}

const resource_transforms_block* map_root::resource_transforms() const noexcept {
    const auto found = blocks_.find("nativeResourceTransforms");
    return found == blocks_.end() ? nullptr : static_cast<const resource_transforms_block*>(found->second.get());
}

} // namespace khaoz::worlddata::map
