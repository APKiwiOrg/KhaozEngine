#include "folder_writing.hpp"

#include "folder_reach_forms.hpp"

#include "folder_digests.hpp"
#include "folder_ground_weight.hpp"
#include "folder_lines.hpp"
#include "folder_refusal.hpp"
#include "patch_limits.hpp"
#include "root_surfaces.hpp"

#include "../common/sha256.hpp"
#include "../json/dotnet_number_text.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <initializer_list>
#include <memory>
#include <optional>
#include <span>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

/// The text of one file. It grows row by row and never over the limit of the file. The budget is charged before the
/// text grows, and keeps the charge for a text that is finished.
class file_writer {
  public:
    file_writer(const folder_file& file, std::string_view map_id, folder_budget& budget)
        : file_(file), gap_(folder_gap(file.kind)), budget_(budget) {
        const auto head = folder_head(file, map_id);
        grow(head.size());
        text_.append(head);
    }
    file_writer(const file_writer&) = delete;
    file_writer& operator=(const file_writer&) = delete;
    ~file_writer() { budget_.release(charged_ + row_charged_); }

    /// One more member at the end of the head.
    void add_to_head(std::string_view name, std::string_view value) {
        // Two quotes, the colon and the comma.
        grow(name.size() + value.size() + 4);
        text_.pop_back();
        text_.append(",\"").append(name).append("\":").append(value).append("}");
    }
    /// Adds a row given in parts, after it has met the limit.
    void add(std::initializer_list<std::string_view> parts) {
        auto size = text_.size() + 2 * gap_.size() + folder_end_line.size();
        for (const auto part : parts)
            size += part.size();
        if (size > folder_limit(file_.kind))
            throw folder_refused({folder_fault::over_limit, file_, std::nullopt, size});
        grow(size - text_.size());
        text_.append(gap_);
        for (const auto part : parts)
            text_.append(part);
    }
    /// Adds a row under the name of its list, which can have a limit for each row.
    void add_named(std::string_view name, std::string_view row, std::size_t limit = std::string_view::npos) {
        if (row.size() > limit)
            throw folder_refused({folder_fault::over_limit, file_, std::nullopt, row.size()});
        add({"{\"", name, "\":", row, "}"});
    }
    /// The bytes of the finished file when all these rows follow under the name of their list.
    [[nodiscard]] std::uint64_t size_with(std::string_view name,
                                          std::span<const std::string_view> rows) const noexcept {
        // Two quotes, the colon and the braces.
        const auto around = gap_.size() + name.size() + 5;
        std::uint64_t size = text_.size() + gap_.size() + folder_end_line.size() + around * rows.size();
        for (const auto row : rows)
            size += row.size();
        return size;
    }
    /// Charges what a row with these names takes while it is built beside the file, and gives this room.
    [[nodiscard]] std::size_t row_room(std::initializer_list<std::string_view> names) {
        // Everything else in a row is short.
        std::size_t room = 512;
        for (const auto name : names)
            room += name.size();
        if (room > row_charged_) {
            if (!budget_.charge(room - row_charged_))
                throw folder_refused({folder_fault::over_budget, file_});
            row_charged_ = room;
        }
        return room;
    }
    [[nodiscard]] std::string finish() {
        grow(gap_.size() + folder_end_line.size());
        text_.append(gap_).append(folder_end_line);
        charged_ = 0;
        return std::move(text_);
    }

  private:
    void grow(std::size_t bytes) {
        const auto wanted = text_.size() + bytes;
        if (wanted <= text_.capacity())
            return;
        const auto room = std::max(wanted, 2 * text_.capacity());
        if (!budget_.charge(room))
            throw folder_refused({folder_fault::over_budget, file_});
        text_.reserve(room);
        budget_.release(charged_);
        charged_ = room;
    }

    folder_file file_;
    std::string_view gap_;
    folder_budget& budget_;
    std::uint64_t charged_ = 0;
    std::uint64_t row_charged_ = 0;
    std::string text_;
};

std::string file_text(const file_ref& file);

/// One row of a page, value by value.
class row_text {
  public:
    explicit row_text(char open) : text_(1, open) {}
    /// A row with names out of the map.
    row_text(file_writer& file, std::initializer_list<std::string_view> names) {
        text_.reserve(file.row_room(names));
        text_.push_back('[');
    }

    row_text& name(std::string_view name) {
        comma();
        text_.append("\"").append(name).append("\":");
        named_ = true;
        return *this;
    }
    row_text& raw(std::string_view value) {
        comma();
        text_.append(value);
        return *this;
    }
    row_text& whole(std::int64_t value) { return raw(std::to_string(value)); }
    row_text& quoted(std::string_view plain) { return raw(std::string("\"").append(plain).append("\"")); }
    row_text& place(square_place place) { return whole(place.x).whole(place.z); }
    template <std::size_t Size> row_text& hash(const std::array<std::byte, Size>& digest) {
        return quoted(hex_text(digest));
    }
    row_text& file(const file_ref& file) { return raw(file_text(file)); }
    [[nodiscard]] std::string close(char end) {
        text_.push_back(end);
        return std::move(text_);
    }

  private:
    void comma() {
        if (text_.size() > 1 && !named_)
            text_.push_back(',');
        named_ = false;
    }

    std::string text_;
    bool named_ = false;
};

std::string_view kind_name(thing_kind kind) noexcept { return thing_kind_names[static_cast<std::size_t>(kind)]; }

std::string file_text(const file_ref& file) {
    return row_text('[').hash(file.sha256).whole(static_cast<std::int64_t>(file.bytes)).close(']');
}

row_text numbered(std::string_view name, const numbered_file& row) {
    row_text text('{');
    text.name(name).whole(row.n).name("file").file(row.file);
    return text;
}

} // namespace

file_ref file_ref_of(std::string_view text) { return {sha256(std::as_bytes(std::span(text))), text.size()}; }

std::string write_things(square_place square, std::string_view map_id, std::int32_t mark, const square_rows& rows,
                         folder_budget& budget) {
    file_writer file({folder_kind::things, square}, map_id, budget);
    if (mark != 0)
        file.add_to_head("mark", std::to_string(mark));
    for (std::size_t list = 0; list < thing_list_names.size(); ++list)
        for (const auto row : rows.things[list])
            file.add_named(thing_list_names[list], row,
                           list == static_cast<std::size_t>(thing_list::water) ? max_water_row_bytes
                                                                               : std::string_view::npos);
    return file.finish();
}

std::string write_ground(square_place square, std::string_view map_id, std::span<const std::string_view> patches,
                         folder_budget& budget, std::span<const std::string_view> floors) {
    const folder_file name{folder_kind::ground, square};
    file_writer file(name, map_id, budget);
    if (const auto bytes = file.size_with("patch", patches); bytes > folder_limit(name.kind)) {
        constexpr std::uint64_t room_for_a_floor = 512;
        const budget_room room(budget, room_for_a_floor * (patches.size() + floors.size()));
        folder_failure failure{folder_fault::over_limit, name, std::nullopt, bytes};
        failure.heaviest =
            std::make_shared<const heaviest_floor>(find_heaviest_floor({.patches = patches, .floors = floors}));
        throw folder_refused(std::move(failure));
    }
    for (const auto patch : patches)
        file.add_named("patch", patch, max_patch_encoded_bytes);
    return file.finish();
}

std::string write_plants(square_place region, std::string_view map_id, const settings_layer& layer,
                         std::span<const plant_row> chunks, folder_budget& budget) {
    file_writer file({folder_kind::plants, region, layer.number}, map_id, budget);
    file.add_to_head("id", layer.id);
    for (const auto& chunk : chunks)
        file.add({R"({"chunk":{"x":)", std::to_string(chunk.x), R"(,"z":)", std::to_string(chunk.z), R"(,"density":")",
                  chunk.density, R"("}})"});
    return file.finish();
}

std::string write_start(const start_page& page, folder_budget& budget) {
    file_writer file({folder_kind::world}, page.map_id, budget);
    file.add_named("settings", file_text(page.settings));
    if (page.models)
        file.add_named("models", file_text(*page.models));
    file.add_named("idBuckets", std::to_string(page.id_buckets));
    for (const auto& region : page.regions) {
        row_text row('{');
        row.name("x").whole(region.place.x).name("z").whole(region.place.z);
        if (region.digest)
            row.name("digest").hash(*region.digest);
        for (const auto& [name, part] : {std::pair{"region", &region.region},
                                         {"reach", &region.reach},
                                         {"places", &region.places},
                                         {"numbers", &region.numbers}})
            if (const auto& named = *part)
                row.name(name).file(*named);
        file.add_named("region", row.close('}'));
    }
    for (const auto& ids : page.ids)
        file.add_named("ids", numbered("n", ids).close('}'));
    for (const auto& numbers : page.numbers)
        file.add_named("numbers", numbered("n", numbers).close('}'));
    return file.finish();
}

std::string write_region(square_place region, std::string_view map_id, const region_page& page, folder_budget& budget) {
    file_writer file({folder_kind::region, region}, map_id, budget);
    for (const auto& square : page.squares) {
        row_text row('{');
        row.name("x").whole(square.place.x).name("z").whole(square.place.z);
        if (square.things)
            row.name("things").file(*square.things);
        if (square.ground)
            row.name("ground").file(*square.ground);
        row_text digests('{');
        bool any = false;
        for (std::size_t kind = 0; kind < square.digests.size(); ++kind)
            if (const auto& digest = square.digests[kind]) {
                digests.name(square_kind_names[kind]).hash(*digest);
                any = true;
            }
        if (any)
            row.name("digests").raw(digests.close('}'));
        if (const auto& reach = square.reach)
            row.name("reach").hash(*reach);
        file.add_named("square", row.close('}'));
    }
    for (const auto& plants : page.plants)
        file.add_named("plants", numbered("layer", plants).close('}'));
    return file.finish();
}

std::string write_reach(square_place region, std::string_view map_id, std::span<const reach_entry> things,
                        std::span<const name_entry> names, folder_budget& budget) {
    return write_reach(region, map_id, things, names, {}, {}, budget);
}

std::string write_reach(square_place region, std::string_view map_id, std::span<const reach_entry> things,
                        std::span<const name_entry> names, std::span<const plant_entry> plants,
                        std::span<const back_entry> backs, folder_budget& budget) {
    file_writer file({folder_kind::reach, region}, map_id, budget);
    const fp::FpScope scope;
    const auto next = [&] {
        std::optional<square_place> square;
        const auto consider = [&](const auto& list) {
            if (!list.empty() && (!square || place_order(list.front().square, *square) < 0))
                square = list.front().square;
        };
        consider(things);
        consider(names);
        consider(plants);
        consider(backs);
        return square;
    };
    while (const auto square = next()) {
        const auto write_square = [&](auto& rows, const auto& write) {
            for (; !rows.empty() && rows.front().square == *square; rows = rows.subspan(1))
                write(rows.front());
        };
        write_square(things, [&](const reach_entry& thing) {
            row_text row(file, {thing.id, thing.anchor});
            row.quoted("in").place(thing.square).quoted(thing.patch ? "patch" : kind_name(thing.kind)).raw(thing.id);
            row.raw(thing.anchor).place(thing.owner);
            for (const auto edge : thing.box)
                row.whole(edge);
            row.hash(thing.digest);
            if (thing.turned)
                row.quoted("turned");
            file.add({row.close(']')});
        });
        write_square(names, [&](const name_entry& name) {
            file.add({row_text(file, {name.id})
                          .quoted("ref")
                          .place(name.square)
                          .quoted(kind_name(name.kind))
                          .raw(name.id)
                          .place(name.owner)
                          .close(']')});
        });
        write_square(plants, [&](const plant_entry& row) {
            const auto size = row.id.size() + row.mask_id.value_or("").size() + 256;
            const budget_room room(budget, 2 * size);
            std::string text;
            text.reserve(size);
            append_plant_reach(scope, text, row);
            file.add({text});
        });
        write_square(backs, [&](const back_entry& row) {
            const auto size = row.target_id.size() + row.source_id.size() + 128;
            const budget_room room(budget, 2 * size);
            std::string text;
            text.reserve(size);
            append_back_reach(scope, text, row);
            file.add({text});
        });
    }
    return file.finish();
}

std::string write_places(square_place region, std::string_view map_id, std::span<const place_entry> places,
                         folder_budget& budget) {
    file_writer file({folder_kind::places, region}, map_id, budget);
    const fp::FpScope scope;
    // A spawn has binary32 coordinates and everything else has binary64.
    const auto number = [&](std::optional<double> value, bool narrow) {
        std::string text;
        if (!value)
            text = "null";
        else if (narrow)
            json::append_number(scope, text, static_cast<float>(*value));
        else
            json::append_number(scope, text, *value);
        return text;
    };
    for (const auto& place : places) {
        row_text row(file, {place.id, place.name, place.role, place.archetype.value_or("null")});
        row.quoted(place_kind_names[static_cast<std::size_t>(place.kind)]).raw(place.id).raw(place.name);
        row.raw(place.role).raw(place.archetype.value_or("null")).raw(place.enabled ? "true" : "false");
        const bool narrow = place.kind == place_kind::spawn || place.kind == place_kind::player_spawn;
        if (const auto& at = place.at)
            row.raw(number(at->x, narrow)).raw(number(at->y, narrow)).raw(number(at->z, narrow));
        else
            row.raw("null").raw("null").raw("null");
        file.add({row.place(place.square).close(']')});
    }
    return file.finish();
}

std::string write_ids(std::int64_t n, std::string_view map_id, std::span<const id_entry> ids, folder_budget& budget) {
    file_writer file({folder_kind::ids, {}, n}, map_id, budget);
    for (const auto& id : ids) {
        row_text row(file, {id.id});
        row.raw(id.id).quoted(kind_name(id.kind)).place(id.square);
        file.add({(id.kept ? row.quoted("kept") : row).close(']')});
    }
    return file.finish();
}

std::string write_numbers(const folder_file& name, std::string_view map_id, std::span<const number_entry> numbers,
                          folder_budget& budget) {
    file_writer file(name, map_id, budget);
    for (const auto& number : numbers) {
        row_text row(file, {number.id});
        row.quoted(std::to_string(number.number)).quoted(kind_name(number.kind)).raw(number.id).place(number.square);
        file.add({(number.kept ? row.quoted("kept") : row).close(']')});
    }
    return file.finish();
}

std::string write_models(std::string_view map_id, std::span<const model_entry> models, folder_budget& budget) {
    file_writer file({folder_kind::models}, map_id, budget);
    for (const auto& model : models)
        file.add({row_text(file, {model.id})
                      .quoted(model.prefab ? "prefab" : "asset")
                      .raw(model.id)
                      .hash(model.boxes)
                      .hash(model.solid)
                      .close(']')});
    return file.finish();
}

} // namespace khaoz::worlddata::map
