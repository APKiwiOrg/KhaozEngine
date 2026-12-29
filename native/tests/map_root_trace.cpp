#include "map_root_trace.hpp"

#include "worlddata/map/lattice_address.hpp"
#include "worlddata/map/map_text.hpp"
#include "worlddata/map/surface_pages.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <map>
#include <optional>
#include <utility>
#include <variant>
#include <vector>

namespace map_root_trace {
namespace {

using namespace khaoz::worlddata::map;

std::string hex(std::string_view text) {
    constexpr std::string_view digits = "0123456789abcdef";
    constexpr std::size_t capacity = refusal_text::capacity;
    auto count = std::min(text.size(), capacity);
    while (count > 0 && count < text.size() && (static_cast<unsigned char>(text[count]) & 0xc0U) == 0x80U)
        --count;
    std::string result;
    for (const auto character : text.substr(0, count)) {
        const auto byte = static_cast<unsigned char>(character);
        result += digits[byte >> 4U];
        result += digits[byte & 15U];
    }
    if (count < text.size())
        result += '+';
    return result;
}

std::string shown(const refusal_text& value) { return hex(value.view()) + (value.truncated() ? "+" : ""); }

std::string shown(const refusal_key& value) {
    return shown(value.surface_id) + ',' + std::to_string(value.slot_x) + ',' + std::to_string(value.slot_z);
}

std::string shown(const refusal_versions& value) {
    return std::to_string(value[0]) + (value.size() == 2 ? ',' + std::to_string(value[1]) : "");
}

std::string shown(const refusal_names& value) {
    std::string result;
    for (const auto& name : *value)
        result.append(result.empty() ? "" : ",").append(hex(name));
    return result;
}

std::string shown(const lattice_address& value) {
    return std::to_string(value.x) + ',' + std::to_string(value.z) + ',' + std::to_string(value.denominator);
}

std::string shown(double value) { return std::to_string(std::bit_cast<std::int64_t>(value)); }

std::string shown(const refusal_pose& value) {
    std::string result = shown(value.x);
    for (const auto part : {value.y, value.z, value.yaw_radians, value.scale})
        result.append(",").append(shown(part));
    return result;
}

template <typename Integer> std::string shown(Integer value) { return std::to_string(value); }

std::string refused(const refusal& error) {
    std::map<std::string_view, std::string> fields;
#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    if (error.has(refusal_field::name))                                                                                \
        fields.emplace(#name, shown(error.name()));
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
    std::string row = "E|" + std::to_string(static_cast<unsigned>(error.reason));
    for (const auto& [name, value] : fields)
        row.append("|").append(name).append("=").append(value);
    return row;
}

std::string digits_or_refusal(const root_digest& value) {
    if (const auto* digits = std::get_if<std::string>(&value))
        return *digits;
    if (const auto* failure = std::get_if<digest_refusal>(&value))
        return "refused:" + refused(*failure->detail);
    return "-";
}

class row {
  public:
    void number(std::int64_t value) { data_ += '|' + std::to_string(value); }
    void bits(float value) { number(std::bit_cast<std::uint32_t>(value)); }
    void text(std::string_view value) { data_ += '|' + hex(value); }
    void text(const std::optional<std::string>& value) { value ? text(std::string_view(*value)) : blank(); }
    void digest(const root_digest& value) { text(std::string_view(digits_or_refusal(value))); }
    void blank() { data_ += "|-"; }
    [[nodiscard]] std::string take() { return std::move(data_); }

  private:
    std::string data_ = "D";
};

std::string accepted(const map_root& root, root_form form) {
    row out;
    out.bits(root.tile_size());
    out.bits(root.sculpt_cell_size());
    if (const auto& bounds = root.bounds()) {
        out.bits(bounds->min_x);
        out.bits(bounds->min_z);
        out.bits(bounds->max_x);
        out.bits(bounds->max_z);
    } else {
        out.blank();
    }
    out.text(root.id());
    out.digest(root.manifest_digest());
    out.digest(root.native_digest());
    std::vector<patch_key_view> keys;
    for (const auto& patch : root.patches())
        keys.push_back(patch.data().key);
    std::ranges::sort(keys, [](const patch_key_view& left, const patch_key_view& right) {
        if (left.surface_id != right.surface_id)
            return ordinal_less{}(left.surface_id, right.surface_id);
        return std::pair(left.slot_z, left.slot_x) < std::pair(right.slot_z, right.slot_x);
    });
    out.number(static_cast<std::int64_t>(keys.size()));
    for (const auto& key : keys) {
        out.text(key.surface_id);
        out.number(key.slot_x);
        out.number(key.slot_z);
    }
    out.number(static_cast<std::int64_t>(root.surfaces().size()));
    for (const auto& surface : root.surfaces()) {
        out.text(surface.id);
        out.number(surface.paint_priority);
    }
    if (form == root_form::manifest) {
        out.number(root.scheme_version());
        out.number(static_cast<std::int64_t>(root.tiles().size()));
        for (const auto& tile : root.tiles()) {
            out.number(tile.x);
            out.number(tile.z);
            out.text(std::string_view(tile.hash));
        }
        out.number(static_cast<std::int64_t>(root.directory().size()));
        for (const auto& page : root.directory()) {
            out.text(std::string_view(page.surface_id));
            out.number(page.covers.min_x);
            out.number(page.covers.min_z);
            out.number(page.covers.max_x);
            out.number(page.covers.max_z);
            out.text(std::string_view(page.sha256));
        }
    }
    return out.take();
}

} // namespace

std::string refusal_row(const refusal& error) { return refused(error); }

std::string digest_text(const root_digest& value) { return digits_or_refusal(value); }

std::string answer(std::string_view bytes, root_form form, std::span<const std::string_view> feature_types) {
    const auto result = read_map_root(bytes, {form, feature_types});
    if (const auto* error = std::get_if<refusal>(&result))
        return refusal_row(*error);
    return accepted(*std::get<std::shared_ptr<const map_root>>(result), form);
}

} // namespace map_root_trace
