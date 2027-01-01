#include "folder_row_form.hpp"

#include "building_intent.hpp"
#include "foliage.hpp"
#include "json_value.hpp"
#include "map_json.hpp"
#include "prefab_set.hpp"
#include "refusal_error.hpp"
#include "resource_transforms.hpp"
#include "root_block.hpp"
#include "root_digest.hpp"
#include "root_table.hpp"
#include "surface_patch.hpp"
#include "typed_value.hpp"
#include "water_block.hpp"

#include "../files/folder_os.hpp"
#include "../json/json_reader.hpp"
#include "../json/token_reader.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <initializer_list>
#include <iterator>
#include <new>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

/// Runs one comparison. A value that the types of format 9 refuse is another form, and only lack of memory is not.
template <typename Work> bool accepted(const Work& work) {
    try {
        return work();
    } catch (const refusal_error& refused) {
        if (refused.detail.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc();
    } catch (const digest_refusal_error& refused) {
        if (refused.detail.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc();
    } catch (const json::read_error&) {
        return false;
    } catch (const json::invalid_text&) {
        return false;
    }
    return false;
}

template <typename Write> bool written_as(std::string_view text, const fp::FpScope& scope, const Write& write) {
    std::string again;
    again.reserve(text.size());
    form_writer out(scope, again, member_order::written);
    write(out);
    return out.finite() && again == text;
}

/// The most memory that reading and writing a value takes for each byte of its text. The worst text is a list of single
/// digits in the place of rows, because each digit gets the room of a row.
constexpr std::uint64_t text_multiple = 64;
/// What even the smallest value takes.
constexpr std::uint64_t fixed_room = 32'768;

std::unique_ptr<const root_block> read_block(root_block_reader read, std::string_view text) {
    json::token_reader reader(text);
    const json_spans spans(reader);
    return read(json_value::document(text, &spans), "$");
}

root_block_reader reader_of(thing_list list) noexcept {
    switch (list) {
    case thing_list::instance:
    case thing_list::transfer:
    case thing_list::attachment:
        return read_prefab_set;
    case thing_list::transform:
        return read_resource_transforms;
    case thing_list::water:
        return read_water;
    case thing_list::plant_owner:
    case thing_list::plant_mask:
        return read_foliage;
    default:
        return read_building_intent;
    }
}

bool same_block(root_block_reader read, std::string_view text, folder_budget& budget) {
    const budget_room room(budget, row_form::typed_bytes(text.size()));
    return accepted([&] {
        const auto block = read_block(read, text);
        const fp::FpScope scope;
        return written_as(text, scope, [&](form_writer& out) { block->write(out); });
    });
}

bool same_object(std::uint16_t type, std::string_view text, folder_budget& budget) {
    const budget_room room(budget, row_form::typed_bytes(text.size()));
    return accepted([&] {
        const auto value = json_value::document(text);
        const fp::FpScope scope;
        value_reading reading{scope, {}};
        check_object(type, value, reading);
        return written_as(text, scope, [&](form_writer& out) { write_object(type, value, out, reading); });
    });
}

/// A surface row of either place. The digest over all its patches belongs to format 9 only.
bool same_surface(std::string_view text, folder_budget& budget) {
    return !canonical_object(text).find("semanticSha256") && same_object(type_named("MapSurfaceRef"), text, budget);
}

/// An object without some of its members, open at its end for more. It takes no more memory than its text.
std::string open_object(std::string_view row, std::span<const std::string_view> left_out = {}) {
    const canonical_object object(row);
    std::string text;
    text.reserve(row.size());
    text.push_back('{');
    for (const auto& member : object.members())
        if (!names_contain(left_out, member.name))
            text.append(text.size() == 1 ? "\"" : ",\"").append(member.name).append("\":").append(member.value);
    return text;
}

/// The parts one after the other, in a text that never takes more memory than they need.
std::string glued(std::initializer_list<std::string_view> parts) {
    std::size_t size = 0;
    for (const auto part : parts)
        size += part.size();
    std::string text;
    text.reserve(size);
    for (const auto part : parts)
        text.append(part);
    return text;
}

/// Whether a check holds for each element of a list.
template <typename Check> bool all_in_list(std::string_view list, const Check& check) {
    for (const auto item : canonical_elements(list))
        if (!check(item))
            return false;
    return true;
}

std::string joined(std::span<const std::string_view> rows) {
    std::string text;
    for (const auto row : rows)
        text.append(text.empty() ? "" : ",").append(row);
    return text;
}

/// The patch in a row, or nothing when the row has no key that says which one it is.
std::optional<surface_patch> decoded_patch(std::string_view row) {
    const auto text = canonical_walk(row).maybe("key");
    if (!text)
        return std::nullopt;
    const canonical_object key(*text);
    const auto slot = [&](std::string_view name) { return canonical_int64(canonical_inside(key.at(name))); };
    const auto x = slot("slotX"), z = slot("slotZ");
    if (!x || !z)
        return std::nullopt;
    const auto surface = canonical_decoded(key.at("surfaceId"));
    auto decoded = decode_surface_patch(row, {surface, *x, *z});
    if (const auto* failure = std::get_if<patch_error>(&decoded))
        reject(failure->first);
    return std::get<surface_patch>(std::move(decoded));
}

bool is_plant_row(thing_list list) noexcept {
    return list == thing_list::plant_owner || list == thing_list::plant_mask;
}

/// The number of the layer that stands first in a plant row.
std::optional<std::int64_t> layer_of(std::string_view row) {
    const auto text = canonical_walk(row).maybe("layer");
    return text ? canonical_int64(*text) : std::nullopt;
}

/// The row without its first member, which only the folder has.
std::string without_first(std::string_view row, std::string_view name) {
    const auto first = canonical_walk(row).maybe(name);
    // The bracket, two quotes, the colon and the comma.
    const auto size = first ? name.size() + first->size() + 5 : row.size();
    return size < row.size() ? std::string("{").append(row.substr(size)) : std::string();
}

/// Whether a path stays below the folder that the caller gives, on every system.
bool safe_path(std::string_view quoted) {
    const auto path = canonical_units(quoted);
    std::u16string_view rest(path);
    while (true) {
        const auto end = rest.find(u'/');
        if (!files::valid_name(rest.substr(0, end)))
            return false;
        if (end == std::u16string_view::npos)
            return true;
        rest.remove_prefix(end + 1);
    }
}

/// The members of a layer that only the folder has.
constexpr std::array<std::string_view, 3> own_layer_members{"number", "firstX", "firstZ"};

/// Whether each of them stands once and in its place.
bool layer_members_in_place(const canonical_object& layer) {
    const auto members = layer.members();
    const auto first =
        static_cast<std::size_t>(std::ranges::find(members, "firstX", &canonical_member::name) - members.begin());
    if (members.empty() || members.front().name != "number" || first + 2 >= members.size() ||
        members[first + 1].name != "firstZ" || members[first + 2].name != "width" ||
        std::ranges::count_if(members, [](const canonical_member& member) {
            return names_contain(own_layer_members, member.name);
        }) != std::ssize(own_layer_members))
        return false;
    return std::ranges::all_of(std::array{members[first].value, members[first + 1].value}, [](std::string_view text) {
        const auto sample = canonical_int64(text);
        return sample && *sample >= -foliage::max_extent && *sample <= foliage::max_extent;
    });
}

} // namespace

row_form::row_form(const canonical_object& settings) {
    if (const auto prefabs = settings.find("prefabs"))
        prefabs_ = open_object(*prefabs);
    if (const auto intent = settings.find("buildingIntent"))
        intent_ = open_object(*intent);
    if (const auto foliage = settings.find("foliage")) {
        foliage_ = open_object(*foliage, std::array<std::string_view, 1>{"layers"});
        const canonical_object set(*foliage);
        const auto count = canonical_cells(set.at("layers"), {});
        layers_.reserve(count);
        constexpr std::array<std::string_view, 4> removed{"number", "firstX", "firstZ", "ownerSupports"};
        for (const auto row : canonical_items(set.at("layers"), count)) {
            const canonical_object layer(row);
            auto text = open_object(row, removed);
            constexpr std::string_view rules = R"("clearanceRules":)";
            const auto at = text.find(rules) + rules.size();
            layers_.push_back({canonical_int64(layer.at("number")).value_or(0), std::move(text), at,
                               layer.at("clearanceRules").size(), layer.find("ownerSupports").value_or("[]")});
        }
    }
}

std::uint64_t row_form::retained_bytes() const noexcept {
    auto bytes =
        prefabs_.capacity() + intent_.capacity() + foliage_.capacity() + 3 + layers_.capacity() * sizeof(layer_text);
    for (const auto& layer : layers_)
        bytes += layer.text.capacity() + 1;
    return bytes;
}

row_form::envelope row_form::around_plants(thing_list list, const layer_text& layer, bool with_rules) const {
    const bool mask = list == thing_list::plant_mask;
    const std::string_view text = layer.text;
    return {std::string(foliage_)
                .append(R"(,"layers":[)")
                .append(text.substr(0, layer.rules))
                .append(with_rules ? text.substr(layer.rules, layer.rules_size) : "[]")
                .append(text.substr(layer.rules + layer.rules_size))
                .append(R"(,"exceptionMasks":[)")
                .append(mask ? "" : R"(],"ownerSupports":[)"),
            std::string(mask ? R"(],"ownerSupports":[)" : "") + R"(],"chunks":[]}]})"};
}

row_form::envelope row_form::envelope_of(thing_list list, std::string_view first) const {
    const auto block = [](const std::string& start, std::string_view before, std::string_view after) {
        // A map without the block has no version for its rows, so they cannot be read.
        return start.empty() ? envelope{} : envelope{start + std::string(before), std::string(after)};
    };
    switch (list) {
    case thing_list::instance:
        return block(prefabs_, R"(,"instances":[)", R"(],"transfers":[]})");
    case thing_list::transfer:
        return block(prefabs_, R"(,"instances":[],"transfers":[)", "]}");
    case thing_list::attachment:
        return block(prefabs_, R"(,"instances":[],"transfers":[],"attachments":[)", "]}");
    case thing_list::roof_link:
        return block(intent_, R"(,"roofLinks":[)", R"(],"roofGroups":[],"lights":[],"markers":[]})");
    case thing_list::roof_group:
        return block(intent_, R"(,"roofLinks":[],"roofGroups":[)", R"(],"lights":[],"markers":[]})");
    case thing_list::light:
        return block(intent_, R"(,"roofLinks":[],"roofGroups":[],"lights":[)", R"(],"markers":[]})");
    case thing_list::marker:
        return block(intent_, R"(,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[)", "]}");
    case thing_list::roof:
        return block(intent_, R"(,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"roofs":[)", "]}");
    case thing_list::storey:
        return block(intent_, R"(,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[],"storeys":[)", "]}");
    case thing_list::transform:
        return {"[", "]"};
    case thing_list::water:
        return {R"({"media":[],"bodies":[)", "]}"};
    case thing_list::plant_owner:
    case thing_list::plant_mask: {
        const auto layer = std::ranges::find(layers_, layer_of(first), &layer_text::number);
        return layer != layers_.end() ? around_plants(list, *layer, true) : envelope{};
    }
    default:
        return {};
    }
}

std::uint64_t row_form::block_room(thing_list list, std::span<const std::string_view> rows) const {
    // The names of the lists around the rows, and what map.json says there.
    std::uint64_t size = 256;
    if (!is_plant_row(list))
        size += std::max(prefabs_.size(), intent_.size());
    else if (const auto layer = std::ranges::find(layers_, layer_of(rows.front()), &layer_text::number);
             layer != layers_.end())
        size += foliage_.size() + layer->text.size();
    for (const auto row : rows)
        size += row.size() + 1;
    // The rows are joined once more, and both texts grow by doubling beside the old one.
    return 6 * size;
}

std::string row_form::block_text(thing_list list, std::span<const std::string_view> rows) const {
    const auto around = envelope_of(list, rows.front());
    if (around.before.empty())
        return {};
    auto text = around.before;
    if (is_plant_row(list)) {
        for (const auto row : rows)
            text.append(row.data() == rows.front().data() ? "" : ",").append(without_first(row, "layer"));
    } else {
        text.append(joined(rows));
    }
    return text.append(around.after);
}

std::unique_ptr<const root_block> row_form::read(thing_list list, std::span<const std::string_view> rows) const {
    return read_block(reader_of(list), block_text(list, rows));
}

std::vector<row_form::plant_rows> row_form::read_plants(thing_list list, std::span<const std::string_view> rows) const {
    std::vector<plant_rows> read;
    // The rows stand by layer.
    for (std::size_t first = 0; first < rows.size();) {
        const auto number = layer_of(rows[first]);
        const auto layer = std::ranges::find(layers_, number, &layer_text::number);
        if (layer == layers_.end())
            reject(refusal(refusal_reason::reference_missing).operation("FoliageLayer"));
        const auto around = around_plants(list, *layer, false);
        auto text = around.before;
        auto end = first;
        for (; end < rows.size() && layer_of(rows[end]) == number; ++end)
            text.append(end == first ? "" : ",").append(without_first(rows[end], "layer"));
        read.push_back({layer->number, read_block(reader_of(list), text.append(around.after))});
        first = end;
    }
    return read;
}

std::uint64_t row_form::plant_bytes(std::span<const std::string_view> rows) const {
    std::uint64_t text = 0;
    std::optional<std::int64_t> last;
    for (const auto row : rows) {
        text += row.size() + 1;
        if (const auto number = layer_of(row); number != last) {
            last = number;
            const auto layer = std::ranges::find(layers_, number, &layer_text::number);
            text += foliage_.size() + 64 + (layer != layers_.end() ? layer->text.size() - layer->rules_size : 0);
        }
    }
    return typed_bytes(text);
}

bool row_form::same(thing_list list, std::span<const std::string_view> rows, folder_budget& budget) const {
    switch (list) {
    case thing_list::placement:
        return same_object(type_named("MapPlacement"), rows.front(), budget);
    case thing_list::spawn:
        return same_object(type_named("MapSpawn"), rows.front(), budget);
    case thing_list::player_spawn:
        return same_object(type_named("MapPlayerSpawn"), rows.front(), budget);
    case thing_list::area: {
        const budget_room room(budget, rows.front().size() + 1);
        return same_object(type_named("MapRegion"), without_first(rows.front(), "order"), budget);
    }
    case thing_list::surface:
        return same_surface(rows.front(), budget);
    default:
        break;
    }
    std::string text;
    {
        const budget_room room(budget, block_room(list, rows));
        text = block_text(list, rows);
    }
    const budget_room room(budget, text.capacity() + 1);
    return !text.empty() && same_block(reader_of(list), text, budget);
}

std::optional<std::size_t> row_form::first_wrong(thing_list list, std::span<const std::string_view> rows,
                                                 folder_budget& budget) const {
    // Rows that a block holds are read together, because each block costs more than a small row. A part stays small, so
    // the memory that it needs does not grow with the piece.
    constexpr std::size_t part_bytes = 65'536;
    const bool alone = list == thing_list::placement || list == thing_list::spawn || list == thing_list::player_spawn ||
                       list == thing_list::area || list == thing_list::surface;
    for (std::size_t start = 0; start < rows.size();) {
        const auto layer = is_plant_row(list) ? layer_of(rows[start]) : std::nullopt;
        std::size_t end = start + 1;
        for (auto bytes = rows[start].size(); !alone && end < rows.size(); ++end) {
            bytes += rows[end].size();
            if (bytes > part_bytes || (is_plant_row(list) && layer_of(rows[end]) != layer))
                break;
        }
        if (!same(list, rows.subspan(start, end - start), budget)) {
            for (; start + 1 < end && same(list, rows.subspan(start, 1), budget); ++start) {
            }
            return start;
        }
        start = end;
    }
    return std::nullopt;
}

bool row_form::patch(std::string_view row, folder_budget& budget) {
    const budget_room room(budget, typed_bytes(row.size()));
    return accepted([&] {
        const auto decoded = decoded_patch(row);
        if (!decoded)
            return false;
        const auto encoded = encode_surface_patch(*decoded);
        if (const auto* failure = std::get_if<refusal>(&encoded))
            reject(*failure);
        return std::get<std::string>(encoded) == row;
    });
}

surface_patch row_form::read_patch(std::string_view row) {
    auto decoded = decoded_patch(row);
    if (!decoded)
        throw json::read_error{};
    return *std::move(decoded);
}

std::uint64_t row_form::typed_bytes(std::size_t text) noexcept { return text * text_multiple + fixed_room; }

bool row_form::settings(const canonical_object& settings, folder_budget& budget) {
    const auto bounds = type_named("MapBounds");
    if (!same_object(bounds, settings.at("bounds"), budget))
        return false;
    if (const auto playable = settings.find("playableBounds"); playable && !same_object(bounds, *playable, budget))
        return false;
    if (!same_block(read_support_recipe, settings.at("supportRecipe"), budget))
        return false;
    // A floor with a span of its own stands in a square.
    if (!all_in_list(settings.at("surfaces"), [&](std::string_view row) {
            return !canonical_object(row).find("indoorSpan") && same_surface(row, budget);
        }))
        return false;
    if (!all_in_list(settings.at("nativeAssets"), [&](std::string_view row) {
            return same_object(type_named("MapAssetRef"), row, budget) && safe_path(canonical_object(row).at("path"));
        }))
        return false;
    if (const auto resolver = settings.find("resolverIdentity");
        resolver && !same_object(type_named("MapResolverIdentityDoc"), *resolver, budget))
        return false;
    if (const auto water = settings.find("water"))
        if (!same_block(read_water, glued({water->substr(0, water->size() - 1), R"(,"bodies":[]})"}), budget))
            return false;
    if (settings.find("prefabs") || settings.find("buildingIntent") || settings.find("foliage")) {
        const row_form form(settings);
        if (settings.find("prefabs") &&
            !same_block(read_prefab_set, glued({form.prefabs_, R"(,"instances":[],"transfers":[]})"}), budget))
            return false;
        if (settings.find("buildingIntent") &&
            !same_block(read_building_intent,
                        glued({form.intent_, R"(,"roofLinks":[],"roofGroups":[],"lights":[],"markers":[]})"}), budget))
            return false;
        if (const auto foliage = settings.find("foliage");
            foliage && !all_in_list(canonical_object(*foliage).at("layers"),
                                    [](std::string_view row) { return layer_members_in_place(canonical_object(row)); }))
            return false;
        for (const auto& layer : form.layers_) {
            const auto size = form.foliage_.size() + layer.text.size() + layer.owner_supports.size() + 64;
            const budget_room text_room(budget, 2 * size);
            std::string layer_form;
            layer_form.reserve(size);
            layer_form.append(form.foliage_)
                .append(R"(,"layers":[)")
                .append(layer.text)
                .append(R"(,"exceptionMasks":[],"ownerSupports":)")
                .append(layer.owner_supports)
                .append(R"(,"chunks":[]}]})");
            if (!same_block(read_foliage, layer_form, budget))
                return false;
        }
    }
    return true;
}

} // namespace khaoz::worlddata::map
