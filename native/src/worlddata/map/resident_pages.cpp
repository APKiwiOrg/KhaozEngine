#include "resident_pages.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "refusal_error.hpp"
#include "surface_incidence.hpp"
#include "surface_ranges.hpp"

#include "../tiles/byte_codec.hpp"

#include <algorithm>
#include <limits>
#include <map>
#include <new>
#include <set>
#include <string>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

/// MapSurfacePacking: slots along an index page, and index pages along a directory page.
constexpr std::int64_t index_side = 16;
constexpr std::int64_t directory_side = 16 * index_side;

struct page_place {
    std::int64_t z;
    std::int64_t x;

    auto operator<=>(const page_place&) const noexcept = default;
};

constexpr std::int64_t floor_to(std::int64_t value, std::int64_t side) noexcept {
    return value / side - (value % side < 0 ? 1 : 0);
}

surface_slot_rect covered(page_place place, std::int64_t side) {
    constexpr auto highest = std::numeric_limits<std::int64_t>::max();
    if (place.x >= highest / side || place.z >= highest / side)
        reject(refusal(reason::geometry_not_representable).operation("PackSurfaces").field_path("Covers"));
    return {place.x * side, place.z * side, (place.x + 1) * side, (place.z + 1) * side};
}

struct space_names {
    std::set<std::string_view, ordinal_less>& names;

    void operator()(const prism_domain& prism) const { names.insert({prism.space.id, prism.parent.id}); }
    void operator()(const space_footprint& footprint) const { names.insert(footprint.space.id); }
    void operator()(const cave_portal& portal) const { names.insert({portal.from_space.id, portal.to_space.id}); }
    void operator()(const vertical_link& link) const { names.insert({link.upper_space.id, link.lower_space.id}); }
    void operator()(const auto&) const {}
};

void add_spaces(std::set<std::string_view, ordinal_less>& names, const topology_record& record) {
    if (std::holds_alternative<space_record>(record.value))
        names.insert(record.id);
    std::visit(space_names{names}, record.value);
}

using directory_contents = std::vector<std::shared_ptr<const directory_content>>;

struct resident_entry {
    surface_index_entry entry;
    patch_content_cell::content patch;
};

/// Gives each page its rows in the order of their places.
class page_builder {
  public:
    explicit page_builder(std::string_view surface) : surface_(surface) {}

    void add(resident_entry row) {
        const auto& key = row.entry.key;
        pages_[{floor_to(key.slot_z, index_side), floor_to(key.slot_x, index_side)}].push_back(std::move(row));
    }

    void finish(std::vector<directory_page_ref>& refs, directory_contents& directories) && {
        std::map<page_place, std::pair<std::vector<index_page_ref>, std::vector<std::shared_ptr<index_content>>>> all;
        for (auto& [place, rows] : pages_) {
            const auto covers = covered(place, index_side);
            auto& [pages, contents] =
                all[{floor_to(covers.min_z, directory_side), floor_to(covers.min_x, directory_side)}];
            pages.push_back({covers, {}, static_cast<std::int32_t>(rows.size())});
            contents.push_back(filled_page(std::move(rows)));
        }
        for (auto& [place, page] : all) {
            // A page that never was a file has no hash. The index wants something that looks like one.
            refs.push_back({std::string(surface_), covered(place, directory_side), std::string(64, '0')});
            auto directory = std::make_shared<directory_content>(decoded_directory_page(std::move(page.first)));
            for (std::size_t i = 0; i < page.second.size(); ++i)
                directory->indexes[i]->put(std::move(page.second[i]));
            directories.push_back(std::move(directory));
        }
    }

  private:
    static std::shared_ptr<index_content> filled_page(std::vector<resident_entry> rows) {
        std::vector<surface_index_entry> entries;
        entries.reserve(rows.size());
        for (auto& row : rows)
            entries.push_back(std::move(row.entry));
        auto page = std::make_shared<index_content>(decoded_index_page(std::move(entries)));
        for (std::size_t i = 0; i < rows.size(); ++i)
            page->patches[i].put(std::move(rows[i].patch));
        return page;
    }

    std::string_view surface_;
    std::map<page_place, std::vector<resident_entry>> pages_;
};

std::vector<ground_surface> ground_of(const map_picture& picture) {
    std::vector<ground_surface> surfaces;
    surfaces.reserve(picture.surfaces.size());
    for (const auto& surface : picture.surfaces)
        surfaces.push_back(surface.ground);
    return surfaces;
}

std::shared_ptr<const resident_pages> pages_of(const map_picture& picture) {
    const auto& root = *picture.root;
    const resident_records records(root.patches(), ground_of(picture));
    const auto incidents = incident_rows(records);
    const auto entry_of = [&](std::size_t place) {
        const auto* patch = records.patches()[place];
        auto entry = index_entry_of(records, place, incidents[place]);
        const auto& digest = root.patch_digests()[static_cast<std::size_t>(patch - root.patches().data())];
        if (const auto* refused = std::get_if<refusal>(&digest))
            reject(*refused);
        entry.semantic_sha256 = tiles::digest_hex(*std::get_if<digest256>(&digest));
        entry.loaded = true;
        return resident_entry{std::move(entry), patch_content_cell::content(picture.root, patch)};
    };

    directory_contents directories;
    std::vector<directory_page_ref> refs;
    for (std::size_t first = 0; first < records.patches().size();) {
        const auto surface = records.patches()[first]->data().key.surface_id;
        page_builder pages(surface);
        for (; first < records.patches().size() && records.patches()[first]->data().key.surface_id == surface; ++first)
            pages.add(entry_of(first));
        std::move(pages).finish(refs, directories);
    }
    std::vector<std::string_view> names;
    names.reserve(picture.surfaces.size());
    for (const auto& surface : picture.surfaces)
        names.push_back(surface.ground.id);
    auto index = surface_storage_index::make(std::move(refs), names);
    if (const auto* refused = std::get_if<refusal>(&index))
        reject(*refused);
    return std::make_shared<const resident_pages>(
        resident_pages{std::move(*std::get_if<surface_storage_index>(&index)), std::move(directories)});
}

} // namespace

surface_index_entry index_entry_of(const surface_patch_view& patch) {
    surface_index_entry entry{};
    const auto key_of = [](patch_key_view key) {
        return surface_page_key{std::string(key.surface_id), key.slot_x, key.slot_z};
    };
    entry.key = key_of(patch.key);
    require(patch_cells(patch, entry.cells));
    const auto [low, high] = std::ranges::minmax(patch.heights);
    entry.min_height_units = low;
    entry.max_height_units = high;
    entry.dependencies.reserve(patch.corner_dependencies.size());
    for (const auto& dependency : patch.corner_dependencies)
        entry.dependencies.push_back(key_of(dependency.owner));
    std::ranges::sort(entry.dependencies, surface_detail::key_less{});
    const auto twice = std::ranges::unique(entry.dependencies);
    entry.dependencies.erase(twice.begin(), twice.end());
    entry.record_ids.reserve(patch.records.size());
    for (const auto& record : patch.records)
        entry.record_ids.emplace_back(record.id);
    std::ranges::sort(entry.record_ids, ordinal_less{});
    return entry;
}

surface_index_entry index_entry_of(const resident_records& records, std::size_t place,
                                   std::span<const std::uint32_t> touching) {
    auto entry = index_entry_of(records.patches()[place]->data());
    const auto rows = records.rows();
    std::set<std::string_view, ordinal_less> spaces;
    for (const auto& row : records.rows_of(place))
        add_spaces(spaces, *row.record);
    entry.incident_records.reserve(touching.size());
    for (const auto row : touching) {
        const auto anchor = records.patches()[rows[row].patch]->data().key;
        entry.incident_records.push_back(
            {std::string(rows[row].record->id), {std::string(anchor.surface_id), anchor.slot_x, anchor.slot_z}});
        add_spaces(spaces, *rows[row].record);
    }
    entry.space_ids.assign(spaces.begin(), spaces.end());
    return entry;
}

std::variant<std::shared_ptr<const resident_pages>, refusal> resident_pages_of(const map_picture& picture) noexcept {
    using answer = std::variant<std::shared_ptr<const resident_pages>, refusal>;
    try {
        if (!picture.resident)
            return std::shared_ptr<const resident_pages>();
        return picture.resident->get([&]() -> answer { return pages_of(picture); });
    } catch (const refusal_error& error) {
        return error.detail;
    } catch (const not_exact&) {
        return refusal(reason::geometry_not_representable);
    } catch (...) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
