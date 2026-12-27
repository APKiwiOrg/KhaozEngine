#include "patch_read.hpp"

#include "../common/base64.hpp"

#include <bit>

namespace khaoz::worlddata::map {
namespace {

using namespace patch_wire;
using enum refusal_reason;

bool strict_structure(std::string_view input) noexcept {
    std::size_t depth = 0;
    bool quoted = false;
    bool escaped = false;
    char previous = 0;
    for (const auto ch : input) {
        if (quoted) {
            if (escaped)
                escaped = false;
            else if (ch == '\\')
                escaped = true;
            else if (ch == '"')
                quoted = false;
            continue;
        }
        switch (ch) {
        case '"':
            quoted = true;
            break;
        case '/':
            return false;
        case '{':
        case '[':
            if (++depth > max_patch_json_depth)
                return false;
            break;
        case '}':
        case ']':
            if (depth == 0 || previous == ',')
                return false;
            --depth;
            break;
        case ' ':
        case '\t':
        case '\r':
        case '\n':
            continue;
        default:
            break;
        }
        previous = ch;
    }
    return !quoted && depth == 0;
}

bool valid_rectangle(const patch_rectangle& r) noexcept {
    constexpr std::int32_t side = 64;
    return r.min_x >= 0 && r.min_x < side && r.min_z >= 0 && r.min_z < side && r.width >= 1 &&
           r.width <= side - r.min_x && r.depth >= 1 && r.depth <= side - r.min_z;
}

std::vector<std::byte> base64(node value, std::size_t expected_bytes, std::string_view field) {
    auto error = [&](refusal_reason reason) {
        return refusal(reason).field_path(field).expected_byte_count(static_cast<std::int64_t>(expected_bytes));
    };
    if (value.kind() != value_kind::string)
        reject(error(schema_value_required));
    const auto text = value.string();
    const auto units = utf16_length(text);
    const auto expected_units = ((expected_bytes + 2) / 3) * 4;
    if (units != expected_units)
        reject(error(schema_array_length_mismatch)
                   .actual_count(static_cast<std::int64_t>(units))
                   .expected_count(static_cast<std::int64_t>(expected_units)));
    std::vector<std::byte> bytes;
    if (!decode_base64(text, bytes) || bytes.size() > expected_bytes)
        reject(error(schema_base64_malformed));
    if (bytes.size() != expected_bytes)
        reject(error(schema_array_length_mismatch).actual_byte_count(static_cast<std::int64_t>(bytes.size())));
    return bytes;
}

template <typename T> T unsigned_le(byte_span bytes) noexcept {
    std::uint64_t value = 0;
    for (std::size_t i = 0; i < sizeof(T); ++i)
        value |= std::to_integer<std::uint64_t>(bytes[i]) << (8 * i);
    return static_cast<T>(value);
}

void unpack(patch_storage& storage, byte_span heights, byte_span cells, byte_span presence) {
    constexpr auto alignment = alignof(std::uint64_t);
    const auto used = presence.size() + cells.size() + heights.size();
    const auto size = (used + alignment - 1) / alignment * alignment;
    auto* bytes = storage.area.allocate(size, alignment);
    std::pmr::monotonic_buffer_resource packed(bytes, size, std::pmr::null_memory_resource());
    const auto word_count = presence.size() / 8;
    const auto cell_count = cells.size() / 8;
    const auto corner_count = heights.size() / 4;
    auto* words = std::pmr::polymorphic_allocator<std::uint64_t>(&packed).allocate(word_count);
    auto* terrain = std::pmr::polymorphic_allocator<surface_cell>(&packed).allocate(cell_count);
    auto* corners = std::pmr::polymorphic_allocator<std::int32_t>(&packed).allocate(corner_count);
    for (std::size_t i = 0; i < word_count; ++i)
        std::construct_at(words + i, unsigned_le<std::uint64_t>(presence.subspan(i * 8, 8)));
    for (std::size_t i = 0; i < cell_count; ++i) {
        const auto b = cells.subspan(i * 8, 8);
        std::construct_at(terrain + i,
                          surface_cell{unsigned_le<std::uint16_t>(b), unsigned_le<std::uint16_t>(b.subspan(2)),
                                       std::to_integer<std::uint8_t>(b[4]), std::to_integer<std::uint8_t>(b[5]),
                                       std::to_integer<std::uint8_t>(b[6]), std::to_integer<std::uint8_t>(b[7])});
    }
    for (std::size_t i = 0; i < corner_count; ++i)
        std::construct_at(corners + i,
                          std::bit_cast<std::int32_t>(unsigned_le<std::uint32_t>(heights.subspan(i * 4, 4))));
    storage.view.heights = {corners, corner_count};
    storage.view.cells = {terrain, cell_count};
    storage.view.presence = {words, word_count};
}

corner_dependency read_dependency(patch_storage& storage, node value) {
    members(value, {"cornerX", "cornerZ", "owner"});
    const auto owner = property(value, "owner");
    members(owner, {"patch", "address"});
    const auto address = property(owner, "address");
    members(address, {"x", "z", "d"});
    return {number<std::int32_t>(property(value, "cornerX")), number<std::int32_t>(property(value, "cornerZ")),
            retain_key(storage, read_key(property(owner, "patch"))), read_address(address)};
}

edge_subdivision read_subdivision(node value) {
    members(value, {"cellX", "cellZ", "edge", "segments"});
    return {number<std::int32_t>(property(value, "cellX")), number<std::int32_t>(property(value, "cellZ")),
            number<std::uint8_t>(property(value, "edge")), number<std::int32_t>(property(value, "segments"))};
}

patch_result read_patch(const fp::FpScope& scope, node root, patch_key_view expected, std::pmr::memory_resource& memory,
                        std::size_t input_size) {
    members(root, {"key", "cellMinX", "cellMinZ", "width", "depth", "heights", "cells", "presence",
                   "cornerDependencies", "edgeSubdivisions", "records"});
    const auto key = read_key(property(root, "key"));
    if (key != expected)
        reject(refusal(surface_patch_key_mismatch).patch(key).expected_patch(expected));
    const auto r = patch_rectangle{
        number<std::int32_t>(property(root, "cellMinX")), number<std::int32_t>(property(root, "cellMinZ")),
        number<std::int32_t>(property(root, "width")), number<std::int32_t>(property(root, "depth"))};
    if (!valid_rectangle(r))
        reject(refusal(bounds_invalid).patch(key).field_path("rectangle").width(r.width).depth(r.depth));

    const auto width = static_cast<std::size_t>(r.width);
    const auto depth = static_cast<std::size_t>(r.depth);
    const auto corners = (width + 1) * (depth + 1);
    const auto cells = width * depth;
    const auto words = (cells + 63) / 64;
    const auto height_bytes = base64(property(root, "heights"), corners * 4, "heights");
    const auto cell_bytes = base64(property(root, "cells"), cells * 8, "cells");
    const auto presence_bytes = base64(property(root, "presence"), words * 8, "presence");
    const auto deps = property(root, "cornerDependencies");
    const auto dep_count = array_count(deps, corners, "cornerDependencies");
    const auto edges = property(root, "edgeSubdivisions");
    const auto edge_count = array_count(edges, cells * 4, "edgeSubdivisions");
    const auto records = property(root, "records");
    static_cast<void>(array_count(records, max_patch_encoded_bytes / 24, "records"));

    auto storage = std::make_unique<patch_storage>(memory, input_size);
    storage->view.key = retain_key(*storage, key);
    storage->view.rectangle = r;
    unpack(*storage, height_bytes, cell_bytes, presence_bytes);
    storage->view.corner_dependencies =
        read_array(*storage, deps, dep_count, [&](node item, std::size_t) { return read_dependency(*storage, item); });
    storage->view.edge_subdivisions =
        read_array(*storage, edges, edge_count, [](node item, std::size_t) { return read_subdivision(item); });

    std::set<std::string_view> ids;
    records.for_each_element([&](std::size_t index, node item) {
        auto record = read_record(*storage, scope, item);
        if (!ids.insert(record.id).second)
            reject(refusal(identity_duplicate)
                       .record_id(record.id)
                       .field_path("id")
                       .index(static_cast<std::int32_t>(index)));
        storage->records.push_back(record);
    });
    auto findings = local_findings(storage->view);
    if (auto first = findings.at(0))
        return patch_error{*first, std::move(findings)};
    return patch_storage::finish(std::move(storage));
}

} // namespace

surface_patch::surface_patch(std::unique_ptr<patch_storage> storage) noexcept : storage_(std::move(storage)) {}
surface_patch::~surface_patch() = default;
surface_patch::surface_patch(surface_patch&&) noexcept = default;
surface_patch& surface_patch::operator=(surface_patch&&) noexcept = default;
const surface_patch_view& surface_patch::data() const noexcept { return storage_->view; }

patch_result decode_surface_patch(std::string_view bytes, patch_key_view expected_key,
                                  std::pmr::memory_resource& storage) noexcept {
    if (const auto limit = check_patch_encoded_size(bytes.size()))
        return patch_error{*limit, {}};
    auto malformed = refusal(refusal_reason::schema_malformed).patch(expected_key);
    if (bytes.empty() || !strict_structure(bytes))
        return patch_error{malformed, {}};
    try {
        patch_result decoded = patch_error{malformed, {}};
        if (json::reader::read(bytes, [&](const fp::FpScope& scope, json::node root) {
                decoded = read_patch(scope, root, expected_key, storage, bytes.size());
            }))
            return decoded;
    } catch (const refusal_failure& failure) {
        return patch_error{failure.error, {}};
    } catch (const std::bad_alloc&) {
        return patch_error{refusal(refusal_reason::out_of_memory), {}};
    } catch (...) {
        return patch_error{malformed, {}};
    }
    return patch_error{malformed, {}};
}

} // namespace khaoz::worlddata::map
