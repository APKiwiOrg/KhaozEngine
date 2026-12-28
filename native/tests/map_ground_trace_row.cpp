#include "map_ground_trace.hpp"

#include "worlddata/common/sha256.hpp"
#include "worlddata/map/ground_vertices.hpp"

#include <doctest/doctest.h>

#include <cstring>
#include <ostream>

namespace map_ground_tests {
namespace {

void append(std::string& row, map::refusal_text value) { row.append(hex(value.view())); }
void append(std::string& row, const map::refusal_key& key) {
    append(row, key.surface_id);
    row.append(",").append(std::to_string(key.slot_x)).append(",").append(std::to_string(key.slot_z));
}
void append(std::string& row, const map::lattice_address& at) {
    row.append(std::to_string(at.x)).append(",").append(std::to_string(at.z));
    row.append(",").append(std::to_string(at.denominator));
}
void append(std::string& row, const map::refusal_versions& versions) { row.append(std::to_string(versions[0])); }
void append(std::string& row, double value) { row.append(std::to_string(std::bit_cast<std::int64_t>(value))); }
void append(std::string& row, const map::refusal_pose& pose) {
    for (const auto part : {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale}) {
        append(row, part);
        row.append(",");
    }
}
void append(std::string& row, const map::refusal_names& names) {
    for (const auto& name : *names)
        row.append(hex(name)).append(",");
}
template <typename Integer> void append(std::string& row, Integer value) { row.append(std::to_string(value)); }

void write_counts(const compiled_case& of, words& into) {
    const auto surface = of.input.surface();
    const auto validated = map::validate_ground(surface, of.patch);
    const auto* ground = std::get_if<map::validated_ground>(&validated);
    REQUIRE(ground != nullptr);
    into.add(map::count_faces(*ground, of.input.mask));
    into.add(map::count_faces(*ground, map::cell_mask::all(), true));
    const auto& r = of.patch.data().rectangle;
    for (int z = 0; z < r.depth; ++z) {
        const int x = z * 7 % r.width;
        into.add(map::count_cell_faces(*ground, (r.min_z + z) * 64 + r.min_x + x));
    }
    std::vector<map::fallback_cell> fallback(4096);
    fallback.resize(map::list_fallback_cells(*ground, of.input.mask, fallback));
    into.add(static_cast<std::int64_t>(fallback.size()));
    for (const auto& cell : fallback)
        into.add(cell);
}

} // namespace

std::string hex(std::string_view bytes) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result;
    result.reserve(bytes.size() * 2);
    for (const auto byte : bytes) {
        const auto value = static_cast<unsigned char>(byte);
        result += digits[value >> 4U];
        result += digits[value & 15U];
    }
    return result;
}

void words::word(std::uint64_t bits) {
    for (unsigned i = 0; i < 8; ++i)
        bytes_.push_back(static_cast<std::byte>((bits >> (8 * i)) & 0xffU));
}

void words::add(float value) { add(std::bit_cast<std::uint32_t>(value)); }

void words::add(const map::fallback_cell& cell) {
    add(cell.slot_cell);
    add(cell.heights.sw);
    add(cell.heights.se);
    add(cell.heights.nw);
    add(cell.heights.ne);
}

void words::text(std::string_view value) {
    for (const auto character : value)
        bytes_.push_back(static_cast<std::byte>(character));
}

std::string words::digest() const {
    const auto digest = khaoz::worlddata::sha256(bytes_);
    std::string text(digest.size(), '\0');
    std::memcpy(text.data(), digest.data(), digest.size());
    return hex(text);
}

void group::add(const std::string& digest, std::optional<map::refusal_reason> refused) {
    ++count_;
    digests_.append(digest).append("\n");
    if (refused)
        tally(static_cast<int>(*refused));
}

std::string group::row(std::string_view name, long long items) const {
    std::string counts;
    for (const auto& [kind, count] : kinds_) {
        counts.append(counts.empty() ? "" : ",");
        counts.append(std::to_string(kind)).append(":").append(std::to_string(count));
    }
    words text;
    text.text(digests_);
    std::string row(name);
    row.append("\t").append(std::to_string(count_)).append("\t").append(std::to_string(items)).append("\t");
    return row.append(counts.empty() ? "-" : counts).append("\t").append(text.digest());
}

std::string refused(const map::refusal& error) {
    std::string row = "refused|";
    append(row, static_cast<unsigned>(error.reason));
#define KHAOZ_MAP_FIELD(type, name)                                                                                    \
    if (error.has(map::refusal_field::name)) {                                                                         \
        row.append("|" #name "=");                                                                                     \
        append(row, error.name());                                                                                     \
    }
#include "worlddata/map/refusal_fields.inc"
#undef KHAOZ_MAP_FIELD
    return row;
}

compiled_case compile_case(const ground_input& input, std::string_view wire) {
    const map::patch_key_view key{"ground", input.slot_x, input.slot_z};
    auto decoded = map::decode_surface_patch(wire, key);
    auto* patch = std::get_if<map::surface_patch>(&decoded);
    REQUIRE(patch != nullptr);
    compiled_case of{input, std::move(*patch), map::refusal(map::refusal_reason::out_of_memory)};
    const auto surface = of.input.surface();
    const auto validated = map::validate_ground(surface, of.patch);
    if (const auto* error = std::get_if<map::refusal>(&validated)) {
        of.result = *error;
        return of;
    }
    of.result =
        map::compile_ground(std::get<map::validated_ground>(validated), {input.mask, input.max_faces, input.logical});
    return of;
}

std::size_t write_shape(const compiled_case& of, words& into) {
    const auto& shape = of.shape()->data();
    into.add(shape.anchor.x);
    into.add(shape.anchor.y);
    into.add(shape.anchor.z);
    into.add(static_cast<std::int64_t>(shape.role));
    into.add(static_cast<std::int64_t>(shape.faces.size()));
    into.add(static_cast<std::int64_t>(shape.addresses.size()));
    into.add(static_cast<std::int64_t>(shape.fallback.size()));
    for (std::size_t i = 0; i < shape.addresses.size(); ++i) {
        into.add(shape.addresses[i].x);
        into.add(shape.addresses[i].z);
        into.add(shape.addresses[i].denominator);
        into.add(shape.exact[i].x);
        into.add(shape.exact[i].y);
        into.add(shape.exact[i].z);
        into.add(shape.offsets[i]);
    }
    for (std::size_t i = 0; i < shape.faces.size(); ++i) {
        const auto& face = shape.faces[i];
        const auto& paint = shape.paint[i];
        into.add(face.slot_cell);
        into.add(face.parent);
        into.add(face.child);
        into.add(shape.role == map::surface_role::ceiling ? 1 : 0);
        into.add(face.a);
        into.add(face.b);
        into.add(face.c);
        into.add(face.normal);
        into.add(paint.underlay);
        into.add(paint.overlay);
        into.add(paint.overlay_covers ? 1 : 0);
        into.add(paint.feather ? 1 : 0);
    }
    for (const auto& cell : shape.fallback)
        into.add(cell);
    write_counts(of, into);
    return shape.faces.size();
}

std::string evaluate(const compiled_case& of, words& into) {
    if (const auto* error = of.error())
        return refused(*error);
    into.clear();
    const auto faces = write_shape(of, into);
    const auto& shape = of.shape()->data();
    std::string row = "ok|faces=" + std::to_string(faces);
    row.append("|vertices=").append(std::to_string(shape.addresses.size()));
    row.append("|fallback=").append(std::to_string(shape.fallback.size()));
    row.append("|anchor=").append(std::to_string(shape.anchor.x)).append(",").append(std::to_string(shape.anchor.y));
    return row.append(",").append(std::to_string(shape.anchor.z)).append("|").append(into.digest());
}

std::string shared_vertex() {
    map::exact_value three, five, raised;
    map::exact_value::make(3, 1, three);
    map::exact_value::make(5, 1, five);
    map::exact_value::make(1, 100, raised);
    const map::exact_point expected{three, {}, five};
    const map::ground_vertex vertex{{7, 9, 2}, {three, raised, five}, {}};
    const auto error = map::check_shared_vertex(expected, vertex, {"ground", -1, 4});
    REQUIRE_FALSE(map::check_shared_vertex(vertex.exact, vertex, {"ground", -1, 4}).has_value());
    return error ? refused(*error) : "ok";
}

} // namespace map_ground_tests
