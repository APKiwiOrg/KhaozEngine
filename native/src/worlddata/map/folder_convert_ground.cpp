#include "folder_convert_rows.hpp"

#include "exact_value.hpp"
#include "map_json.hpp"
#include "patch_limits.hpp"
#include "patch_write.hpp"
#include "resident_pages.hpp"
#include "root_surfaces.hpp"

#include "../common/sha256.hpp"
#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <memory>
#include <ranges>
#include <span>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::conversion {
namespace {

struct patch_record {
    std::size_t destination;
    std::size_t original;
    std::string_view row;
    std::string_view id;
};

std::int64_t floor_ratio(std::int64_t slot, root_rational unit, bool reverse, std::string_view name) {
    exact_value metres;
    if (unit.numerator <= 0 || unit.denominator <= 0 ||
        exact_value::rational_product(slot, unit.numerator, int128(unit.denominator), metres, reverse) !=
            exact_status::ok)
        refuse(convert_fault::square_out_of_range, "patch", name);
    return metres.floor();
}

} // namespace

patch_key_view key_from(std::string_view row, std::string& surface) {
    const canonical_object key(row);
    surface = canonical_decoded(key.at("surfaceId"));
    const auto x = canonical_int64(inside(key.at("slotX")));
    const auto z = canonical_int64(inside(key.at("slotZ")));
    if (!x || !z)
        refuse(convert_fault::unreadable_source, "patch", surface);
    return {surface, *x, *z};
}

square_place rows::slot_square(patch_key_view key) const {
    const auto source = frames_.find(key.surface_id);
    if (source == frames_.end())
        refuse_target(convert_fault::missing_target, {"patch", patch_name(key)}, {"Surface", key.surface_id});
    const auto& frame = *source->second;
    const auto unit = frame.cell_unit;
    const bool reverse = frame.row_direction == static_cast<std::int64_t>(row_direction::negative_z);
    if (reverse && key.slot_z == std::numeric_limits<std::int64_t>::max())
        refuse(convert_fault::square_out_of_range, "patch", key.surface_id);
    const auto x = floor_ratio(key.slot_x, unit, false, key.surface_id);
    const auto z = floor_ratio(key.slot_z + (reverse ? 1 : 0), unit, reverse, key.surface_id);
    return square_at(static_cast<double>(x) * square_metres, static_cast<double>(z) * square_metres, "patch",
                     key.surface_id);
}

square_place rows::patch_square(patch_key_view key) const {
    const auto special = floors_.find(key.surface_id);
    return special == floors_.end() ? slot_square(key) : special->second;
}

void rows::add_patch(const surface_patch& patch, const surface_index_entry* index) {
    const auto& data = patch.data();
    const auto key = data.key;
    const auto pointer_count = data.records.size() + data.corner_dependencies.size() + data.edge_subdivisions.size();
    const budget_room order_room(budget, 3 * pointer_count * sizeof(const void*));
    const auto size = [&] {
        try {
            return patch_wire::measure_patch(scope, patch);
        } catch (const refusal_error& error) {
            if (error.detail.reason == refusal_reason::work_capacity_exceeded)
                refuse(convert_fault::over_limit, "patch", key.surface_id);
            unreadable(error.detail, "patch", key.surface_id);
        }
    }();
    const budget_room wire_room(budget, 3 * size + 64);
    auto encoded = encode_surface_patch(patch);
    if (const auto* reason = std::get_if<refusal>(&encoded)) {
        if (reason->reason == refusal_reason::work_capacity_exceeded)
            refuse(convert_fault::over_limit, "patch", key.surface_id);
        unreadable(*reason, "patch", key.surface_id);
    }
    constexpr char domain[] = "kemap/surface-patch/1";
    sha256_stream hash;
    hash.append(std::as_bytes(std::span(domain)));
    hash.append(std::as_bytes(std::span(std::get<std::string>(encoded))));
    const auto sha256 = hash.digest();
    if (index != nullptr) {
        const auto actual = index_entry_of(patch.data());
        if (tiles::digest_hex(sha256) != index->semantic_sha256 || actual.cells != index->cells ||
            actual.min_height_units != index->min_height_units || actual.max_height_units != index->max_height_units ||
            actual.dependencies != index->dependencies || actual.record_ids != index->record_ids)
            refuse(convert_fault::unreadable_source, "patch", key.surface_id);
    }
    for (const auto& record : data.records)
        if (const auto* outline = std::get_if<space_footprint>(&record.value); outline && outline->lattice != key)
            outlines_.add(record, key, transform_of("Record", record.id));
    charge(budget, key.surface_id.size() + 1);
    patches_.push_back({{std::string(key.surface_id), key.slot_x, key.slot_z},
                        keep(std::get<std::string>(std::move(encoded))),
                        sha256});
}

void rows::classify_surfaces() {
    struct floor_row {
        std::string_view text;
        std::string_view id;
        std::string_view quoted_id;
    };
    std::pmr::vector<floor_row> deferred(&memory);
    const auto assign = [&](const floor_row& row, square_place square) {
        floors_.emplace(row.id, square);
        add_home(R"("Surface")", row.quoted_id, square);
        put(thing_list::surface, omit(row.text, std::array<std::string_view, 1>{"semanticSha256"}), square);
    };

    for (const auto surface : items(root_member("surfaces"))) {
        const canonical_object fields(surface);
        const auto quoted_id = fields.at("id");
        const auto frame = frames_.find(canonical_decoded(quoted_id));
        if (frame == frames_.end())
            refuse(convert_fault::unreadable_source, "surface", quoted_id);
        const floor_row row{surface, frame->first, quoted_id};
        if (const auto transform = pose("Surface", row.id)) {
            assign(row, square_at(transform->x, transform->z, "surface", row.id));
        } else if (fields.find("indoorSpan")) {
            const auto first = std::ranges::lower_bound(patches_, row.id, ordinal_less{}, [](const patch_row& patch) {
                return std::string_view(patch.key.surface_id);
            });
            if (first != patches_.end() && first->key.surface_id == row.id)
                assign(row, slot_square(first->key.view()));
            else
                deferred.push_back(row);
        }
    }

    for (const auto& row : deferred) {
        const canonical_object indoor(field(row.text, "indoorSpan"));
        const auto parent = indoor.find("parentSpace");
        if (!parent || *parent == "null")
            refuse(convert_fault::missing_target, "surface", row.id);
        const canonical_object room(*parent);
        const auto anchor = room.find("anchor");
        auto found = patches_.end();
        if (anchor && *anchor != "null") {
            std::string surface;
            const auto key = key_from(*anchor, surface);
            found = std::ranges::lower_bound(patches_, key, surface_detail::key_less{},
                                             [](const patch_row& patch) { return patch.key.view(); });
            if (found != patches_.end() && found->key.view() != key)
                found = patches_.end();
        }
        if (found == patches_.end())
            refuse_target(convert_fault::missing_target, {"surface", row.id}, {"Record", room.at("id")});
        assign(row, patch_square(found->key.view()));
    }
}

void rows::add_patch_rows() {
    std::pmr::vector<patch_record> records(&memory);
    std::pmr::vector<std::size_t> counts(patches_.size(), &memory);
    for (std::size_t at = 0; at < patches_.size(); ++at) {
        const auto& patch = patches_[at];
        const auto square = patch_square(patch.key.view());
        for (const auto text : items(field(patch.text, "records"))) {
            const canonical_object record(text);
            const auto id = record.at("id"), type = record.at("type");
            auto destination = at;
            if (type == R"("footprint")") {
                std::string surface;
                const auto lattice = key_from(record.at("lattice"), surface);
                const auto found = std::ranges::lower_bound(patches_, lattice, surface_detail::key_less{},
                                                            [](const patch_row& input) { return input.key.view(); });
                if (found == patches_.end() || surface_detail::key_less{}(lattice, found->key.view()))
                    refuse_target(convert_fault::missing_outline_patch, {"footprint", id},
                                  {"patch", patch_name(lattice)}, square);
                destination = static_cast<std::size_t>(found - patches_.begin());
                if (destination != at) {
                    charge(budget, 3 * sizeof(footprint_move) + id.size() + patch.key.surface_id.size() +
                                       found->key.surface_id.size() + 3);
                    moved_footprints.push_back({canonical_decoded(id), patch.key, found->key});
                }
            }
            if (type == R"("prism")")
                storeys_.try_emplace(record.at("storeyId"), square);
            add_home(R"("Record")", id, patch_square(patches_[destination].key.view()));
            records.push_back({destination, at, text, id});
            ++counts[at];
        }
    }

    std::ranges::sort(records, [](const patch_record& a, const patch_record& b) {
        if (a.destination != b.destination)
            return a.destination < b.destination;
        return canonical_order(a.id, b.id) < 0;
    });
    auto remaining = std::span<const patch_record>(records);
    for (std::size_t at = 0; at < patches_.size(); ++at) {
        const auto first_other = std::ranges::upper_bound(remaining, at, {}, &patch_record::destination);
        const auto assigned = remaining.first(static_cast<std::size_t>(first_other - remaining.begin()));
        remaining = remaining.subspan(assigned.size());
        const auto& patch = patches_[at];
        auto text = patch.text;
        if (assigned.size() != counts[at] ||
            std::ranges::any_of(assigned, [&](const auto& row) { return row.original != at; })) {
            const auto old = field(text, "records");
            const auto start = static_cast<std::size_t>(old.data() - text.data());
            std::size_t next_size = text.size() - old.size() + 2;
            for (const auto& record : assigned)
                next_size += record.row.size() + 1;
            if (!assigned.empty())
                --next_size;
            if (next_size > max_patch_encoded_bytes)
                refuse(convert_fault::over_limit, "patch", patch.key.surface_id, patch_square(patch.key.view()));
            const budget_room rewrite(budget, next_size + 32);
            std::string updated;
            updated.reserve(next_size);
            updated.append(text.substr(0, start)).append("[");
            for (const auto& record : assigned) {
                if (updated.size() > start + 1)
                    updated.append(",");
                updated.append(record.row);
            }
            updated.append("]").append(text.substr(start + old.size()));
            text = keep(std::move(updated));
        }
        ground.push_back({patch_square(patch.key.view()), text, at});
    }
    std::ranges::sort(ground, {}, [](const patch_piece_row& patch) {
        return std::tuple(patch.square.z, patch.square.x, patch.patch_order);
    });
}

void rows::order_patches() {
    const auto key_of = [](const patch_row& patch) { return patch.key.view(); };
    const surface_detail::key_less before;
    std::ranges::sort(patches_, before, key_of);
    const auto duplicate = std::ranges::adjacent_find(
        patches_, [&](const patch_row& a, const patch_row& b) { return !before(a.key.view(), b.key.view()); });
    if (duplicate != patches_.end())
        refuse(convert_fault::duplicate_name, "patch", duplicate->key.surface_id);
}

std::shared_ptr<const std::vector<changed_floor>> rows::changed_floors() const {
    std::vector<changed_floor> changed;
    for (const auto& surface : root.surfaces()) {
        const auto& id = surface.id;
        const auto named = id ? std::string_view(*id) : std::string_view();
        const auto mine = std::ranges::equal_range(patches_, named, ordinal_less{}, [](const patch_row& patch) {
            return std::string_view(patch.key.surface_id);
        });
        // The list and its text, which writes an odd name with six bytes for each of its own.
        const budget_room room(budget, 1024 + 6 * mine.size() * (sizeof(patch_digest) + 192 + 6 * named.size()));
        std::vector<patch_digest> patches;
        patches.reserve(mine.size());
        for (const auto& patch : mine)
            patches.push_back({patch.key.view(), patch.sha256});
        const auto actual = surface_digest(surface, patch_list_text(std::move(patches), scope), scope);
        const auto& stated = surface.semantic_sha256;
        if (actual && stated == actual)
            continue;
        charge(budget, 3 * (sizeof(changed_floor) + named.size() + 128));
        changed.push_back({std::string(named), stated.value_or(""), actual.value_or("")});
    }
    return changed.empty() ? nullptr : std::make_shared<const std::vector<changed_floor>>(std::move(changed));
}

void rows::route_patches() {
    classify_surfaces();
    add_patch_rows();
}

} // namespace khaoz::worlddata::map::conversion
