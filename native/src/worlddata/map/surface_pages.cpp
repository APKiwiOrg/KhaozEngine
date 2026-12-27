#include "surface_page_json.hpp"

#include <algorithm>
#include <new>
#include <set>

namespace khaoz::worlddata::map {
namespace {

using namespace surface_detail;
using reason = refusal_reason;
constexpr auto max_metadata_entries = max_surface_page_bytes / 24;

void require_count(std::size_t size, std::string_view path) {
    if (size == 0)
        reject_surface(invalid(reason::value_outside_range, path).actual_count(0).actual_integer(0).minimum_integer(1));
}

void require_digest(std::string_view digest) {
    if (auto failure = validate_surface_digest(digest))
        reject_surface(*failure);
}

void directory_shape(node root) {
    members(root, "$", {"surfaceId", "covers", "pages"});
    rectangle_members(member(root, "covers"), "$.covers");
    const auto pages = member(root, "pages");
    array(pages, max_surface_page_entries, "$.pages");
    pages.for_each_element([](std::size_t index, node page) {
        const auto path = item_path("$.pages", index);
        members(page, path, {"covers", "sha256", "entryCount"});
        rectangle_members(member(page, "covers"), path + ".covers");
    });
}

void entry_shape(node entry, const std::string& path) {
    members(entry, path,
            {"key", "cells", "minHeightUnits", "maxHeightUnits", "payloadSha256", "semanticSha256", "dependencies",
             "recordIds", "incidentRecords", "spaceIds"});
    for (const auto* name : {"dependencies", "recordIds", "incidentRecords", "spaceIds"})
        array(member(entry, name), max_metadata_entries, path + '.' + name);
    rectangle_members(member(entry, "cells"), path + ".cells");
    key_members(member(entry, "key"), path + ".key");
    member(entry, "dependencies").for_each_element([&](std::size_t index, node key) {
        key_members(key, item_path(path + ".dependencies", index));
    });
    member(entry, "incidentRecords").for_each_element([&](std::size_t index, node incident) {
        const auto base = item_path(path + ".incidentRecords", index);
        members(incident, base, {"id", "anchor"});
        key_members(member(incident, "anchor"), base + ".anchor");
    });
}

void index_shape(node root) {
    members(root, "$", {"surfaceId", "covers", "entries"});
    rectangle_members(member(root, "covers"), "$.covers");
    const auto entries = member(root, "entries");
    array(entries, max_surface_page_entries, "$.entries");
    entries.for_each_element([](std::size_t index, node value) { entry_shape(value, item_path("$.entries", index)); });
}

index_page_ref read_page_ref(node ref, const std::string& path) {
    index_page_ref result{};
    ref.for_each_member([&](std::string_view name, node value) {
        if (name == "covers")
            result.covers = read_rectangle(value, path + ".covers");
        else if (name == "sha256")
            result.sha256 = read_text(value, path + ".sha256");
        else
            result.entry_count = read_integer<std::int32_t>(value, path + ".entryCount");
    });
    return result;
}

surface_incident_record read_incident(node ref, const std::string& path) {
    surface_incident_record result{};
    ref.for_each_member([&](std::string_view name, node value) {
        if (name == "id")
            result.id = read_text(value, path + ".id");
        else
            result.anchor = read_key(value);
    });
    return result;
}

surface_index_entry read_entry(node entry, const std::string& path) {
    surface_index_entry result{};
    entry.for_each_member([&](std::string_view name, node value) {
        const auto field = path + '.' + std::string(name);
        if (name == "key")
            result.key = read_key(value);
        else if (name == "cells")
            result.cells = read_rectangle(value, field);
        else if (name == "minHeightUnits")
            result.min_height_units = read_integer<std::int32_t>(value, field);
        else if (name == "maxHeightUnits")
            result.max_height_units = read_integer<std::int32_t>(value, field);
        else if (name == "payloadSha256")
            result.payload_sha256 = read_text(value, field);
        else if (name == "semanticSha256")
            result.semantic_sha256 = read_text(value, field);
        else if (name == "dependencies")
            result.dependencies = read_list(value, field, [](node key, const std::string&) { return read_key(key); });
        else if (name == "recordIds")
            result.record_ids = read_list(value, field, read_text);
        else if (name == "incidentRecords")
            result.incident_records = read_list(value, field, read_incident);
        else
            result.space_ids = read_list(value, field, read_text);
    });
    return result;
}

template <typename T> struct page {
    std::string surface;
    surface_slot_rect covers{};
    std::vector<T> rows;
};

template <typename T, typename Read> page<T> materialize(node root, std::string_view rows, Read&& read) {
    page<T> result;
    root.for_each_member([&](std::string_view name, node value) {
        if (name == "surfaceId")
            result.surface = read_text(value, "$.surfaceId");
        else if (name == "covers")
            result.covers = read_rectangle(value, "$.covers");
        else
            result.rows = read_list(value, "$." + std::string(rows), read);
    });
    return result;
}

template <typename T>
void require_expected(const page<T>& decoded, std::string_view surface, surface_slot_rect covers) {
    if (decoded.surface != surface)
        reject_surface(
            invalid(reason::authored_value_mismatch, "$.surfaceId").surface_id(std::string_view(decoded.surface)));
    if (decoded.covers != covers)
        reject_surface(invalid(reason::bounds_invalid, "$.covers").surface_id(std::string_view(decoded.surface)));
    if (!covers.valid())
        reject_surface(invalid(reason::bounds_invalid, "$.covers"));
}

void validate_pages(const page<index_page_ref>& decoded) {
    require_count(decoded.rows.size(), "$.pages");
    for (std::size_t index = 0; index < decoded.rows.size(); ++index) {
        const auto& ref = decoded.rows[index];
        const auto path = item_path("$.pages", index);
        const auto i = static_cast<std::int32_t>(index);
        if (!ref.covers.valid())
            reject_surface(invalid(reason::bounds_invalid, path + ".covers"));
        require_digest(ref.sha256);
        if (!decoded.covers.contains(ref.covers))
            reject_surface(invalid(reason::bounds_invalid, path + ".covers").index(i));
        if (ref.entry_count < 1)
            reject_surface(invalid(reason::value_outside_range, path + ".entryCount")
                               .index(i)
                               .actual_integer(ref.entry_count)
                               .minimum_integer(1));
        if (ref.entry_count > max_surface_page_entries)
            reject_surface(invalid(reason::work_capacity_exceeded, path + ".entryCount")
                               .index(i)
                               .actual_count(ref.entry_count)
                               .budget("MaxEntries")
                               .limit(max_surface_page_entries));
        for (std::size_t previous = 0; previous < index; ++previous) {
            if (decoded.rows[previous].covers.overlaps(ref.covers))
                reject_surface(invalid(reason::storage_directory_pages_overlap, path + ".covers")
                                   .index(i)
                                   .other_index(static_cast<std::int32_t>(previous)));
        }
    }
}

class entry_check {
  public:
    entry_check(const surface_index_entry& entry, std::size_t index, std::string_view expected_surface)
        : entry_(entry), index_(static_cast<std::int32_t>(index)), expected_surface_(expected_surface) {}

    void validate(surface_slot_rect covers, const surface_page_key* previous) const {
        const auto& key = entry_.key;
        if (key.surface_id != expected_surface_)
            reject_surface(fault(reason::authored_ownership_mismatch, ".key.surfaceId"));
        if (!covers.contains(key.slot_x, key.slot_z))
            reject_surface(fault(reason::bounds_invalid, ".key"));
        if (previous && !key_less{}(*previous, key))
            reject_surface(fault(reason::order_invalid, ".key"));
        require_digest(entry_.payload_sha256);
        require_digest(entry_.semantic_sha256);

        const auto& bounds = entry_.cells;
        if (!bounds.valid() || slot(bounds.min_x) != key.slot_x || slot(bounds.max_x - 1) != key.slot_x ||
            slot(bounds.min_z) != key.slot_z || slot(bounds.max_z - 1) != key.slot_z)
            reject_surface(fault(reason::bounds_invalid, ".cells"));
        if (entry_.min_height_units > entry_.max_height_units)
            reject_surface(fault(reason::bounds_invalid, ".maxHeightUnits"));

        metadata();
    }

  private:
    static std::int64_t slot(std::int64_t coordinate) noexcept { return coordinate / 64 - (coordinate % 64 < 0); }

    refusal fault(reason code, std::string_view field) const {
        return invalid(code, item_path("$.entries", static_cast<std::size_t>(index_)) + std::string(field))
            .index(index_)
            .surface_id(expected_surface_)
            .patch(entry_.key.view());
    }

    template <typename T, typename Less>
    void unique(const std::vector<T>& values, std::string_view field, Less less) const {
        if (values.size() < 2)
            return;
        auto order = [&](const T* a, const T* b) { return less(*a, *b); };
        std::set<const T*, decltype(order)> distinct(order);
        for (const auto& value : values)
            distinct.insert(&value);
        if (distinct.size() != values.size())
            reject_surface(fault(reason::identity_duplicate, field)
                               .actual_count(static_cast<std::int64_t>(values.size()))
                               .expected_count(static_cast<std::int64_t>(distinct.size())));
    }

    void metadata() const {
        if (std::ranges::any_of(entry_.dependencies, [](const auto& key) { return whitespace(key.surface_id); }))
            reject_surface(fault(reason::schema_value_required, ".dependencies"));
        if (std::ranges::any_of(entry_.record_ids, whitespace))
            reject_surface(fault(reason::schema_value_required, ".recordIds"));
        if (std::ranges::any_of(entry_.space_ids, whitespace))
            reject_surface(fault(reason::schema_value_required, ".spaceIds"));
        if (std::ranges::any_of(entry_.incident_records, [](const auto& ref) {
                return whitespace(ref.id) || whitespace(ref.anchor.surface_id);
            }))
            reject_surface(fault(reason::schema_value_required, ".incidentRecords"));

        unique(entry_.dependencies, ".dependencies", key_less{});
        unique(entry_.record_ids, ".recordIds", std::less<>{});
        unique(entry_.incident_records, ".incidentRecords", [](const auto& a, const auto& b) {
            return a.id == b.id ? key_less{}(a.anchor, b.anchor) : a.id < b.id;
        });
        unique(entry_.space_ids, ".spaceIds", std::less<>{});
    }

    const surface_index_entry& entry_;
    std::int32_t index_;
    std::string_view expected_surface_;
};

template <typename Rows, typename Read> surface_result<Rows> decode(std::string_view bytes, Read&& read) noexcept {
    try {
        std::vector<typename Rows::value_type> result;
        read_page(bytes, [&](node root) { result = read(root); });
        return Rows(std::move(result));
    } catch (const surface_refusal_error& failure) {
        return failure.detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const json::invalid_text&) {
        return refusal(reason::schema_malformed);
    } catch (...) {
        return refusal(reason::document_read_failed);
    }
}

} // namespace

surface_result<decoded_directory_page> decode_surface_directory(std::string_view bytes,
                                                                const directory_page_ref& expected) noexcept {
    return decode<decoded_directory_page>(bytes, [&](node root) {
        directory_shape(root);
        auto decoded = materialize<index_page_ref>(root, "pages", read_page_ref);
        require_expected(decoded, expected.surface_id, expected.covers);
        validate_pages(decoded);
        return std::move(decoded.rows);
    });
}

surface_result<decoded_index_page> decode_surface_index(std::string_view bytes, const index_page_ref& expected,
                                                        std::string_view surface) noexcept {
    return decode<decoded_index_page>(bytes, [&](node root) {
        index_shape(root);
        auto decoded = materialize<surface_index_entry>(root, "entries", read_entry);
        if (decoded.surface == surface && decoded.covers == expected.covers &&
            !std::cmp_equal(decoded.rows.size(), expected.entry_count))
            reject_surface(invalid(reason::schema_array_length_mismatch, "$.entries")
                               .surface_id(std::string_view(decoded.surface))
                               .actual_count(static_cast<std::int64_t>(decoded.rows.size()))
                               .expected_count(expected.entry_count));
        require_expected(decoded, surface, expected.covers);
        require_count(decoded.rows.size(), "$.entries");
        for (std::size_t i = 0; i < decoded.rows.size(); ++i)
            entry_check(decoded.rows[i], i, surface)
                .validate(decoded.covers, i == 0 ? nullptr : &decoded.rows[i - 1].key);
        return std::move(decoded.rows);
    });
}

} // namespace khaoz::worlddata::map
