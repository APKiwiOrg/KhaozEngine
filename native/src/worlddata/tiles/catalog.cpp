#include "catalog.hpp"

#include "../common/ordinal_fold.hpp"
#include "../json/json_reader.hpp"
#include "catalog_schema.hpp"
#include "catalog_validation.hpp"
#include "common/fp_scope.hpp"
#include "manifest.hpp"

#include <algorithm>
#include <charconv>
#include <exception>
#include <initializer_list>
#include <span>
#include <system_error>
#include <type_traits>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::value_kind;
using text = std::string_view;
template <class T> using list = std::optional<std::vector<std::optional<T>>>;

struct invalid_member final : std::exception {};

struct member {
    const fp::FpScope& scope;
    json::node value;
    std::string& path;

    void require(value_kind kind) const {
        if (value.kind() != kind)
            throw invalid_member{};
    }

    template <class Visit> void members(Visit visit) const {
        require(value_kind::object);
        value.for_each_member([&](text name, json::node child) {
            const auto length = path.size();
            path += '.';
            path += name;
            visit(folded_member_name(name), member{scope, child, path});
            path.resize(length);
        });
    }

    template <class T> void read(std::optional<T>& item) const {
        if (value.kind() == value_kind::null)
            item.reset();
        else
            read(item.emplace());
    }

    template <class T> void read(std::vector<std::optional<T>>& items) const {
        require(value_kind::array);
        items.reserve(value.size());
        value.for_each_element([&](std::size_t i, json::node child) {
            const auto length = path.size();
            path += '[' + std::to_string(i) + ']';
            member{scope, child, path}.read(items.emplace_back());
            path.resize(length);
        });
    }

    void read(manifest_text& result) const {
        require(value_kind::string);
        result = std::string(value.string());
    }

    void read(bool& result) const {
        const auto flag = value.boolean();
        if (!flag)
            throw invalid_member{};
        result = *flag;
    }

    void read(float& result) const {
        require(value_kind::number);
        if (json::parse_number(scope, value.number_text(), result) != json::number_status::parsed)
            throw invalid_member{};
    }

    template <class T>
        requires std::is_integral_v<T>
    void read(T& result) const {
        require(value_kind::number);
        const auto raw = value.number_text();
        const auto [end, error] = std::from_chars(raw.data(), raw.data() + raw.size(), result);
        if (error != std::errc{} || end != raw.data() + raw.size())
            throw invalid_member{};
    }

    // The schema checks the first occurrence. Later duplicates still use JsonStringEnumConverter.
    template <class T> void enumeration(T& result, std::initializer_list<text> names) const {
        std::int32_t number = 0;
        if (value.kind() == value_kind::number) {
            read(number);
        } else {
            require(value_kind::string);
            const auto folded = folded_member_name(value.string());
            text raw = trim_file_text(folded);
            if (!raw.empty() &&
                (raw.front() == '-' || raw.front() == '+' || (raw.front() >= '0' && raw.front() <= '9'))) {
                if (raw.starts_with('+')) {
                    raw.remove_prefix(1);
                    if (raw.empty() || raw.front() < '0' || raw.front() > '9')
                        throw invalid_member{};
                }
                const auto [end, error] = std::from_chars(raw.data(), raw.data() + raw.size(), number);
                if (error != std::errc{} || end != raw.data() + raw.size())
                    throw invalid_member{};
            } else {
                std::uint32_t combined = 0;
                for (;;) {
                    const auto comma = raw.find(',');
                    const auto it = std::ranges::find(names, trim_file_text(raw.substr(0, comma)));
                    if (it == names.end())
                        throw invalid_member{};
                    combined |= static_cast<std::uint32_t>(it - names.begin());
                    if (comma == text::npos)
                        break;
                    raw.remove_prefix(comma + 1);
                }
                number = static_cast<std::int32_t>(combined);
            }
        }
        result = static_cast<T>(number);
    }

    void read(catalog_material& m) const {
        members([&](text key, const member& v) {
            if (key == "id")
                v.read(m.id);
            else if (key == "name")
                v.read(m.name);
            else if (key == "color")
                v.read(m.color);
            else if (key == "texture")
                v.read(m.texture);
            else if (key == "normaltexture")
                v.read(m.normal_texture);
            else if (key == "roughnesstexture")
                v.read(m.roughness_texture);
            else if (key == "heighttexture")
                v.read(m.height_texture);
            else if (key == "heightblendsharpness")
                v.read(m.height_blend_sharpness);
            else if (key == "feather")
                v.read(m.feather);
            else if (key == "antitiling")
                v.enumeration(m.tiling, {"none", "offset", "rotate"});
            else if (key == "kind")
                v.enumeration(m.kind, {"ground", "water"});
            else if (key == "tilespermetre")
                v.read(m.tiles_per_metre);
            else if (key == "steep")
                v.read(m.steep);
        });
    }

    void read(catalog_feather& f) const {
        members([&](text key, const member& v) {
            if (key == "widthmetres")
                v.read(f.width_metres);
            else if (key == "breakup")
                v.read(f.breakup);
        });
    }

    void read(catalog_steep& s) const {
        members([&](text key, const member& v) {
            if (key == "material")
                v.read(s.material);
            else if (key == "fromdegrees")
                v.read(s.from_degrees);
            else if (key == "todegrees")
                v.read(s.to_degrees);
        });
    }

    void read(catalog_archetype& a) const {
        members([&](text key, const member& v) {
            if (key == "id")
                v.read(a.id);
            else if (key == "name")
                v.read(a.name);
            else if (key == "meshref")
                v.read(a.mesh_ref);
            else if (key == "lodmeshref")
                v.read(a.lod_mesh_ref);
            else if (key == "sizex")
                v.read(a.size_x);
            else if (key == "sizez")
                v.read(a.size_z);
            else if (key == "collisionkind")
                v.enumeration(a.collision, {"none", "solid", "wall", "wallcorner", "diagonal"});
            else if (key == "isroof")
                v.read(a.is_roof);
            else if (key == "interactive")
                v.read(a.interactive);
            else if (key == "yawoffsetdegrees")
                v.read(a.yaw_offset_degrees);
            else if (key == "tags")
                v.read(a.tags);
            else if (key == "walksurfaces")
                v.read(a.walk_surfaces);
            else if (key == "collisionheight")
                v.read(a.collision_height);
            else if (key == "collisionboxes")
                v.read(a.collision_boxes);
        });
    }

    void read(catalog_surface& s) const {
        members([&](text key, const member& v) {
            if (key == "height")
                v.read(s.height);
            else if (key == "minx")
                v.read(s.min_x);
            else if (key == "maxx")
                v.read(s.max_x);
            else if (key == "minz")
                v.read(s.min_z);
            else if (key == "maxz")
                v.read(s.max_z);
        });
    }

    void read(catalog_box& b) const {
        members([&](text key, const member& v) {
            if (key == "minx")
                v.read(b.min_x);
            else if (key == "maxx")
                v.read(b.max_x);
            else if (key == "miny")
                v.read(b.min_y);
            else if (key == "maxy")
                v.read(b.max_y);
            else if (key == "minz")
                v.read(b.min_z);
            else if (key == "maxz")
                v.read(b.max_z);
            else if (key == "yawdegrees")
                v.read(b.yaw_degrees);
        });
    }
};

} // namespace

khaoz_status parse_catalog(const fp::FpScope& scope, const catalog_source& source, catalog_block& result,
                           refusal_detail& refusal) {
    refusal = {};
    schema_report report;
    const auto status = validate_catalog_schema(scope, std::as_bytes(std::span(source.text)), {source.name}, report);
    if (status != KHAOZ_OK) {
        refusal = std::move(report.refusal);
        refusal.schema_fields = std::move(report.fields);
        refusal.schema_findings = std::move(report.findings);
        return status;
    }
    list<catalog_material> materials;
    list<catalog_archetype> archetypes;
    std::string path = "$";
    const auto malformed = [&] {
        refusal.reason = KHAOZ_TILES_REASON_CATALOG_JSON_MALFORMED;
        refusal.source_name = source.name;
        refusal.field = path;
        refusal.cause = manifest_cause::json;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };
    try {
        if (!json::reader::read(source.text, [&](const fp::FpScope& active, json::node root) {
                member{active, root, path}.members([&](text key, const member& item) {
                    if (key == "materials")
                        item.read(materials);
                    else if (key == "archetypes")
                        item.read(archetypes);
                });
            }))
            return malformed();
    } catch (const invalid_member&) {
        return malformed();
    } catch (const json::invalid_text&) {
        return malformed();
    }

    catalog_data data;
    const auto append = [&](auto& entries, auto add, std::string_view member_path) {
        if (!entries)
            return true;
        for (std::size_t i = 0; i < entries->size(); ++i) {
            auto& entry = (*entries)[i];
            if (!entry) {
                refusal.untyped = refusal_detail::untyped_failure::null_reference;
                if (!source.store_row_sources)
                    refusal.field = std::string(member_path) + "[" + std::to_string(i) + "]";
                return false;
            }
            if (source.store_row_sources)
                entry->source_name = std::string(source.name);
            entry->is_file = source.is_file;
            if (!add(data, std::move(*entry), refusal))
                return false;
        }
        return true;
    };
    if (!append(materials, add_material, "$.materials") || !append(archetypes, add_archetype, "$.archetypes") ||
        !validate_materials(scope, data, refusal)) {
        if (!source.store_row_sources && refusal.reason)
            refusal.source_name = source.name;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    result.rows_ = std::move(data);
    result.origin_ = catalog_block::origin::validated;
    return KHAOZ_OK;
}

khaoz_status merge_source(catalog_block& target, const catalog_block& source, refusal_detail& refusal) {
    refusal = {};
    if (source.origin_ != catalog_block::origin::validated || target.origin_ == catalog_block::origin::effective)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    auto merged = target.rows();
    for (const auto& m : source.rows().materials)
        if (!add_material(merged, m, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    for (const auto& a : source.rows().archetypes)
        if (!add_archetype(merged, a, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
    target.rows_ = std::move(merged);
    target.origin_ = catalog_block::origin::merged;
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
