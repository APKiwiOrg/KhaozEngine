#include "folder_settings.hpp"

#include "folder_digests.hpp"
#include "folder_lines.hpp"
#include "folder_numbers.hpp"
#include "folder_row_form.hpp"
#include "foliage.hpp"
#include "map_json.hpp"
#include "map_text.hpp"
#include "map_tile_content.hpp"
#include "root_surfaces.hpp"

#include "../common/sha256.hpp"
#include "../json/dotnet_number_text.hpp"
#include "../json/json_reader.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr folder_file settings_file{folder_kind::settings};

[[noreturn]] void refuse(folder_fault fault, std::optional<std::int64_t> number = std::nullopt) {
    folder_failure answer{fault, settings_file};
    answer.number = number;
    throw folder_refused(answer);
}

void require(bool good, folder_fault fault = folder_fault::malformed) {
    if (!good)
        refuse(fault);
}

/// Hands the indented form of a line on, part by part.
template <typename Add> void indent(std::string_view line, const Add& add) {
    constexpr std::string_view two_spaces("  ");
    std::size_t depth = 0;
    const auto new_line = [&] {
        add("\n");
        for (std::size_t at = 0; at < depth; ++at)
            add(two_spaces);
    };
    for (std::size_t at = 0; at < line.size(); ++at) {
        const char unit = line[at];
        if (unit == '"') {
            const auto start = at;
            for (++at; at < line.size() && line[at] != '"'; ++at)
                at += line[at] == '\\' ? 1U : 0U;
            add(line.substr(start, at - start + 1));
            continue;
        }
        const bool opens = unit == '{' || unit == '[';
        if (opens && at + 1 < line.size() && (line[at + 1] == '}' || line[at + 1] == ']')) {
            add(line.substr(at++, 2));
            continue;
        }
        if (unit == '}' || unit == ']') {
            --depth;
            new_line();
        }
        add(line.substr(at, 1));
        if (opens)
            ++depth;
        if (opens || unit == ',')
            new_line();
        else if (unit == ':')
            add(" ");
    }
    add("\n");
}

[[noreturn]] void refuse_at(const std::string& document, std::string_view member,
                            folder_fault fault = folder_fault::malformed) {
    std::uint64_t line = 1;
    bool reached = false;
    indent(document, [&](std::string_view part) {
        reached |= part.data() == member.data();
        if (!reached)
            line += static_cast<std::uint64_t>(std::ranges::count(part, '\n'));
    });
    folder_failure failure{fault, settings_file};
    if (reached)
        failure.line = line;
    throw folder_refused(failure);
}

bool settings_single(const fp::FpScope& scope, std::string_view text, float& value) {
    if (json::parse_number(scope, text, value) != json::number_status::parsed || !std::isfinite(value))
        return false;
    std::string canonical;
    json::append_number(scope, canonical, value);
    return text == canonical;
}

bool owner_binding_form(const fp::FpScope& scope, const canonical_object& support) {
    const auto members = support.members();
    if (members.empty() || members.front().name != "kind")
        return false;
    const auto text_id = [&](std::string_view name) {
        return members[1].name == name && members[1].value.starts_with('"') &&
               !blank(canonical_decoded(members[1].value));
    };
    if (members.front().value == R"("Surface")")
        return members.size() == 2 && text_id("surfaceId");
    if (members.front().value != R"("Space")" || members.size() != 5 || !text_id("spaceId"))
        return false;
    constexpr std::array names{"referenceY", "searchBelow", "searchAbove"};
    for (std::size_t index = 0; index < names.size(); ++index) {
        const auto& member = members[index + 2];
        float number{};
        if (member.name != names[index] || !settings_single(scope, member.value, number) || (index != 0 && number < 0))
            return false;
    }
    return true;
}

std::unique_ptr<const std::string> one_line(const folder_bytes& file) {
    auto rest = file.text();
    auto line = std::make_unique<const std::string>(canonical_line(rest));
    require(canonical_json(*line) && line->starts_with('{'));
    indent(*line, [&](std::string_view part) {
        require(rest.starts_with(part));
        rest.remove_prefix(part.size());
    });
    require(rest.empty());
    return line;
}

void charge(folder_budget& budget, std::uint64_t bytes) {
    if (!budget.charge(bytes))
        refuse(folder_fault::over_budget);
}

canonical_object object_of(std::string_view value) {
    require(value.starts_with('{'));
    return canonical_object(value);
}

/// Checks the names of the members and their order. Those behind a slash may be left out.
canonical_object object_with(std::string_view value, std::span<const std::string_view> names) {
    auto object = object_of(value);
    const auto members = std::as_const(object).members();
    auto at = members.begin();
    for (auto name : names) {
        const bool optional = name.starts_with('/');
        if (optional)
            name.remove_prefix(1);
        if (at != members.end() && at->name == name)
            ++at;
        else
            require(optional);
    }
    require(at == members.end());
    return object;
}

/// The elements of a list, with room for one more value of this size beside each of them.
std::vector<std::string_view> list_of(std::string_view value, std::size_t beside, folder_budget& budget) {
    require(value.starts_with('['));
    const auto count = canonical_cells(value, {});
    charge(budget, count * (sizeof(std::string_view) + beside));
    return canonical_items(value, count);
}

/// The exact bytes of a text that a row must have.
std::string_view text_member(const canonical_object& row, std::string_view name) {
    const auto value = row.find(name).value_or(std::string_view());
    require(value.starts_with('"'));
    return value;
}

std::int64_t whole_member(const canonical_object& row, std::string_view name) {
    const auto value = row.find(name);
    const auto number = value ? canonical_int64(*value) : std::nullopt;
    require(number.has_value());
    return number.value_or(0);
}

digest256 hash_medium(std::string_view medium) {
    constexpr std::string_view name("kemap/water-medium/1\0", 21);
    sha256_stream hash;
    hash.append(std::as_bytes(std::span(name)));
    hash.append(std::as_bytes(std::span(medium)));
    return hash.digest();
}

} // namespace

std::string indented_form(std::string_view line) {
    std::string text;
    indent(line, [&](std::string_view part) { text.append(part); });
    return text;
}

std::string indented_form(std::string_view line, folder_budget& budget) {
    constexpr folder_file name{folder_kind::settings};
    std::size_t size = 0;
    indent(line, [&](std::string_view part) { size += part.size(); });
    if (size > folder_limit(name.kind))
        throw folder_refused({folder_fault::over_limit, name, std::nullopt, size});
    budget_scope kept(budget);
    charge(budget, size + 1);
    std::string text;
    text.reserve(size);
    indent(line, [&](std::string_view part) { text.append(part); });
    kept.keep(size + 1);
    return text;
}

folder_settings::folder_settings(const folder_bytes& file, std::string_view map_id, folder_budget& budget) {
    // The members of one object, with the room that a growing list leaves behind, and two digests in hex.
    constexpr std::uint64_t fixed_room = 2 * canonical_member_limit * sizeof(canonical_member) + 256;
    // The writer of a digest holds up to 64 KiB before it hashes, or one value of the settings. It grows by doubling,
    // beside the old text, so a value takes three times its size.
    constexpr std::uint64_t digest_room = std::uint64_t{160} * 1024;
    const auto line = file.bytes.size() + 1;
    charge(budget, sizeof(std::string) + line + fixed_room);
    const auto working = 3 * line + digest_room;
    charge(budget, working);
    line_ = one_line(file);
    read_members(map_id, budget);
    const fp::FpScope scope;
    digest_ = settings_digest(scope, members_);
    walk_digest_ = walk_settings_digest(scope, members_);
    for (const auto row : surfaces_)
        surface_digests_.push_back({text_member(object_of(row), "id"), surface_settings_digest(scope, row)});
    finish(surface_digests_);
    // This check builds texts out of the line again, so the room stays charged until it is done.
    if (!row_form::settings(members_, budget))
        refuse(folder_fault::malformed);
    budget.release(working);
}

void folder_settings::read_members(std::string_view map_id, folder_budget& budget) {
    canonical_walk head(*line_);
    const auto version = head.maybe("formatVersion");
    require(version.has_value());
    if (version != "10")
        refuse(folder_fault::other_version);
    if (head.maybe("id") != map_id)
        refuse(folder_fault::other_map);
    constexpr std::array<std::string_view, 17> names{
        "formatVersion",   "id",           "/displayName",           "squareMetres",      "regionSquares",
        "/tileSize",       "bounds",       "/playableBounds",        "supportRecipe",     "surfaces",
        "/water",          "nativeAssets", "numericIdHighWaterMark", "/resolverIdentity", "/prefabs",
        "/buildingIntent", "/foliage"};
    members_ = object_with(*line_, names);
    const auto& members = members_;
    if (members.at("squareMetres") != "64" || members.at("regionSquares") != "8")
        refuse(folder_fault::other_version);
    if (const auto size = members.find("tileSize")) {
        const fp::FpScope scope;
        constexpr auto sculpt_span = static_cast<float>(sculpt_tile_side) * 0.5F;
        if (!settings_single(scope, *size, tile_size_) || tile_size_ == folder_default_tile_size)
            refuse_at(*line_, *size);
        if (tile_size_ < sculpt_span)
            refuse_at(*line_, *size, folder_fault::out_of_range);
    }
    surfaces_ = list_of(members.at("surfaces"), sizeof(named_digest), budget);
    surface_digests_.reserve(surfaces_.size());
    require(members.at("nativeAssets").starts_with('['));

    const auto number = canonical_int64(canonical_inside(members.at("numericIdHighWaterMark")));
    require(number && *number >= 0);
    old_mark_ = number.value_or(0);
    if (old_mark_ >= first_square_number)
        refuse(folder_fault::number_refused, old_mark_);
    if (const auto water = members.find("water"))
        read_media(*water, budget);
    if (const auto foliage = members.find("foliage"))
        read_layers(*foliage, budget);
}

void folder_settings::read_media(std::string_view water, folder_budget& budget) {
    const auto media = object_with(water, std::array<std::string_view, 1>{"media"}).at("media");
    const auto rows = list_of(media, sizeof(named_digest), budget);
    medium_digests_.reserve(rows.size());
    for (const auto medium : rows)
        medium_digests_.push_back({text_member(object_of(medium), "key"), hash_medium(medium)});
    finish(medium_digests_);
}

void folder_settings::read_settings_owners(std::string_view owner_rows, std::span<const std::string_view> floors,
                                           folder_budget& budget) const {
    if (!owner_rows.starts_with('['))
        refuse_at(*line_, owner_rows);
    const auto count = canonical_cells(owner_rows, {});
    if (count == 0 || count > static_cast<std::size_t>(foliage::max_owners))
        refuse_at(*line_, owner_rows);
    const budget_room list_room(budget, count * sizeof(std::string_view));
    const auto rows = canonical_items(owner_rows, count);
    const fp::FpScope scope;
    std::string_view previous;
    for (const auto row : rows) {
        if (!row.starts_with('{'))
            refuse_at(*line_, row);
        const budget_room room(budget, row_form::typed_bytes(row.size()));
        const canonical_object fields(row);
        const auto pair = fields.members();
        if (pair.size() != 2 || pair[0].name != "owner" || pair[1].name != "support" ||
            !pair[0].value.starts_with('{') || !pair[1].value.starts_with('{'))
            refuse_at(*line_, row);
        const canonical_object owner(pair[0].value);
        const auto parts = owner.members();
        if (parts.size() != 3 || parts[0].name != "scope" || parts[0].value != R"("World")" ||
            parts[1].name != "kind" || parts[1].value != R"("Surface")" || parts[2].name != "id" ||
            !parts[2].value.starts_with('"'))
            refuse_at(*line_, row);
        const auto id = parts[2].value;
        if (!std::ranges::binary_search(floors, id) || (!previous.empty() && canonical_order(previous, id) >= 0) ||
            !owner_binding_form(scope, canonical_object(pair[1].value)))
            refuse_at(*line_, row);
        previous = id;
    }
}

void folder_settings::read_layers(std::string_view foliage, folder_budget& budget) {
    const auto set = object_with(foliage, std::array<std::string_view, 2>{"payloadVersion", "layers"});
    const auto rows = list_of(set.at("layers"), 2 * sizeof(settings_layer), budget);
    layers_.reserve(rows.size());
    const fp::FpScope scope;
    std::optional<budget_room> floor_room;
    std::vector<std::string_view> floor_ids;
    for (const auto row : rows) {
        const auto layer = object_of(row);
        const auto n = whole_member(layer, "number");
        require(n >= 1 && n <= 65535, folder_fault::out_of_range);
        if (const auto owners = layer.find("ownerSupports")) {
            const auto members = layer.members();
            const auto first = std::ranges::find(members, "ownerSupports", &canonical_member::name);
            if (first == members.begin() || (first - 1)->name != "clearanceRules")
                refuse_at(*line_, *owners);
            const auto duplicate =
                std::ranges::find(first + 1, members.end(), "ownerSupports", &canonical_member::name);
            if (duplicate != members.end())
                refuse_at(*line_, duplicate->value);
            if (!floor_room) {
                floor_room.emplace(budget, surfaces_.size() * sizeof(std::string_view) + row_form::typed_bytes(128));
                floor_ids.reserve(surfaces_.size());
                for (const auto floor : surfaces_)
                    floor_ids.push_back(canonical_object(floor).at("id"));
                std::ranges::sort(floor_ids);
            }
            read_settings_owners(*owners, floor_ids, budget);
        }
        const auto metres = [&](std::string_view name) {
            float value = 0;
            const auto text = layer.find(name).value_or(std::string_view());
            require(json::parse_number(scope, text, value) == json::number_status::parsed);
            return value;
        };
        layers_.push_back({static_cast<std::int32_t>(n), text_member(layer, "id"), row, metres("originX"),
                           metres("originZ"), metres("cellSize")});
    }
    auto sorted = layers_;
    const auto twice = [&](const auto part) {
        std::ranges::sort(sorted, {}, part);
        return std::ranges::adjacent_find(sorted, {}, part) != sorted.end();
    };
    require(!twice(&settings_layer::number) && !twice(&settings_layer::id), folder_fault::number_refused);
}

void folder_settings::finish(digests& rows) {
    std::ranges::sort(rows, {}, &named_digest::name);
    require(std::ranges::adjacent_find(rows, {}, &named_digest::name) == rows.end(), folder_fault::number_refused);
}

const digest256* folder_settings::find(const digests& rows, std::string_view name) noexcept {
    const auto found = std::ranges::lower_bound(rows, name, {}, &named_digest::name);
    return found != rows.end() && found->name == name ? &found->digest : nullptr;
}

const digest256* folder_settings::surface_digest(std::string_view id) const noexcept {
    return find(surface_digests_, id);
}

const digest256* folder_settings::medium_digest(std::string_view key) const noexcept {
    return find(medium_digests_, key);
}

std::uint64_t folder_settings::retained_bytes() const noexcept {
    const auto text = [](const std::string& value) { return value.capacity() + 1; };
    return sizeof(std::string) + text(*line_) + members_.retained_bytes() + text(digest_) + text(walk_digest_) +
           surfaces_.capacity() * sizeof(std::string_view) + layers_.capacity() * sizeof(settings_layer) +
           (surface_digests_.capacity() + medium_digests_.capacity()) * sizeof(named_digest);
}

} // namespace khaoz::worlddata::map
