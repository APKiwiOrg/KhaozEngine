#include "folder_digests.hpp"

#include "folder_hash.hpp"
#include "folder_shapes.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <functional>
#include <initializer_list>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

/// Writes the lists of one kind and keeps whether any of them has a row.
class kind_lists {
  public:
    explicit kind_lists(form_writer& out) noexcept : out_(out) {}

    [[nodiscard]] bool any() const noexcept { return any_; }
    [[nodiscard]] form_writer& out() const noexcept { return out_; }

    void list(const std::function<void()>& rows) { out_.array(rows); }
    void whole(const std::vector<std::string_view>& rows) {
        each(rows, [&](std::string_view row) { out_.encoded(row); });
    }
    template <typename Write> void each(const std::vector<std::string_view>& rows, Write write) {
        out_.array([&] {
            for (const auto row : rows) {
                any_ = true;
                write(row);
            }
        });
    }
    /// Writes the values of these members as one list for each row.
    void members(const std::vector<std::string_view>& rows, std::initializer_list<std::string_view> names) {
        each(rows, [&](std::string_view row) {
            const canonical_object object(row);
            out_.array([&] {
                for (const auto name : names)
                    if (const auto value = object.find(name))
                        out_.encoded(*value);
                    else
                        out_.null();
            });
        });
    }
    void row() noexcept { any_ = true; }

  private:
    form_writer& out_;
    bool any_ = false;
};

using patches = std::vector<canonical_object>;

bool standing(const canonical_object& instance) noexcept { return !instance.is_true("removed"); }

void write_poses(kind_lists& into, const square_rows& square, std::initializer_list<std::string_view> kinds) {
    into.list([&] {
        for (const auto row : square.of(thing_list::transform)) {
            const canonical_object transform(row);
            if (std::ranges::find(kinds, transform.at("kind")) == kinds.end())
                continue;
            into.row();
            write_pose_row(into.out(), transform);
        }
    });
}

void write_attachments(kind_lists& into, const square_rows& square, std::string_view kind) {
    into.list([&] {
        for (const auto row : square.of(thing_list::attachment)) {
            const canonical_object attachment(row);
            if (attachment.at("kind") != kind)
                continue;
            into.row();
            write_attachment_row(into.out(), attachment);
        }
    });
}

template <typename Write> void write_standing(kind_lists& into, const square_rows& square, Write write) {
    into.list([&] {
        for (const auto row : square.of(thing_list::instance)) {
            const canonical_object instance(row);
            if (!standing(instance))
                continue;
            into.row();
            write(instance);
        }
    });
}

bool paints(const canonical_object& patch, const paint_floors& paint) {
    return paint.contains(canonical_object(patch.at("key")).at("surfaceId"));
}

void write_ground(kind_lists& into, const patches& rows, const paint_floors& paint) {
    into.list([&] {
        for (const auto& patch : rows) {
            if (paints(patch, paint))
                continue;
            into.row();
            write_ground_row(into.out(), patch);
        }
    });
}

void write_solid(kind_lists& into, const square_rows& square) {
    into.each(square.of(thing_list::placement), [&](std::string_view row) { write_placement_shape(into.out(), row); });
    write_standing(into, square, [&](const canonical_object& row) { write_instance_shape(into.out(), row); });
    write_attachments(into, square, "\"Support\"");
    write_poses(into, square, {"\"Placement\""});
}

void write_water(kind_lists& into, const square_rows& square) {
    into.each(square.of(thing_list::water), [&](std::string_view row) { write_water_shape(into.out(), row); });
    write_poses(into, square, {"\"WaterBody\"", "\"WaterMedium\""});
}

void write_rooms(kind_lists& into, const square_rows& square, const patches& rows) {
    auto& out = into.out();
    into.list([&] {
        for (const auto& patch : rows) {
            const auto records = patch.at("records");
            if (records == "[]")
                continue;
            into.row();
            out.array([&] {
                write_patch_key(out, patch);
                out.array([&] {
                    for (const auto record : canonical_elements(records))
                        write_record_shape(out, record);
                });
            });
        }
    });
    into.members(square.of(thing_list::storey), {"id", "instanceId"});
    into.whole(square.of(thing_list::surface));
    write_poses(into, square, {"\"Surface\"", "\"Record\""});
}

void write_looks(kind_lists& into, const square_rows& square, const patches& rows) {
    auto& out = into.out();
    into.members(square.of(thing_list::placement), {"id", "kind", "tags"});
    write_standing(into, square, [&](const canonical_object& instance) {
        out.array([&] {
            for (const auto* name : {"id", "resourceSha256", "overrides"})
                out.encoded(instance.at(name));
        });
    });
    into.list([&] {
        for (const auto& patch : rows)
            for (const auto row : canonical_elements(patch.at("records"))) {
                const canonical_object record(row);
                if (record.at("type") != "\"strip\"")
                    continue;
                into.row();
                out.array([&] {
                    write_patch_key(out, patch);
                    out.encoded(record.at("id"));
                    out.encoded(record.at("materialId"));
                });
            }
    });
    into.members(square.of(thing_list::water), {"id", "renderMaterial"});
    for (const auto list : {thing_list::roof, thing_list::roof_link, thing_list::roof_group})
        into.whole(square.of(list));
}

void write_plants(kind_lists& into, const square_rows& square) {
    auto& out = into.out();
    into.list([&] {
        for (const auto& chunk : square.chunks) {
            into.row();
            out.array([&] {
                out.integer(chunk.layer);
                out.integer(chunk.x);
                out.integer(chunk.z);
                out.text(hex_text(chunk.density));
            });
        }
    });
    into.whole(square.of(thing_list::plant_owner));
    into.whole(square.of(thing_list::plant_mask));
}

void write_paint(kind_lists& into, const patches& rows, const paint_floors& paint) {
    into.list([&] {
        for (const auto& patch : rows) {
            into.row();
            write_paint_row(into.out(), patch, paints(patch, paint));
        }
    });
}

void write_lights(kind_lists& into, const square_rows& square) {
    into.whole(square.of(thing_list::light));
    write_attachments(into, square, "\"Light\"");
    write_poses(into, square, {"\"Light\""});
}

void write_game(kind_lists& into, const square_rows& square) {
    auto& out = into.out();
    into.members(square.of(thing_list::placement), {"id", "kind", "tags", "numericId"});
    into.each(square.of(thing_list::instance), [&](std::string_view row) {
        const canonical_object instance(row);
        out.array([&] {
            out.encoded(instance.at("id"));
            out.boolean(!standing(instance));
            out.boolean(instance.is_true("unpacked"));
            out.encoded(canonical_object(instance.at("bindings")).at("entries"));
        });
    });
    for (const auto list :
         {thing_list::transfer, thing_list::marker, thing_list::spawn, thing_list::player_spawn, thing_list::area})
        into.whole(square.of(list));
    into.members(square.of(thing_list::storey), {"id", "name"});
    write_poses(into, square, {"\"Marker\""});
}

template <typename Body> std::string full_digest(const fp::FpScope& scope, std::string_view name, const Body& body) {
    return hex_text(hash_named_list(scope, name, body));
}

void write_placed(form_writer& out, std::span<const placed_digest> rows) {
    out.array([&] {
        for (const auto& row : rows)
            out.array([&] {
                out.integer(row.place.x);
                out.integer(row.place.z);
                out.text(row.digest);
            });
    });
}

} // namespace

std::string short_hex(const digest256& digest) { return hex_text(digest).substr(0, 32); }

paint_floors paint_floors_of(std::span<const std::string_view> surfaces) {
    paint_floors paint;
    for (const auto row : surfaces) {
        const canonical_object surface(row);
        if (surface.at("role") == "\"PaintOverride\"")
            paint.insert(surface.at("id"));
    }
    return paint;
}

square_digests digest_square_kinds(const fp::FpScope& scope, const square_rows& square, const paint_floors& paint) {
    const patches rows(square.patches.begin(), square.patches.end());
    square_digests digests;
    for (std::size_t at = 0; at < digests.size(); ++at) {
        const auto name = std::string("kemap/").append(square_kind_names[at]).append("/1");
        bool any = false;
        const auto digest = hash_named_list(scope, name, [&](form_writer& out) {
            kind_lists into(out);
            switch (static_cast<square_kind>(at)) {
            case square_kind::ground:
                write_ground(into, rows, paint);
                break;
            case square_kind::solid:
                write_solid(into, square);
                break;
            case square_kind::water:
                write_water(into, square);
                break;
            case square_kind::rooms:
                write_rooms(into, square, rows);
                break;
            case square_kind::looks:
                write_looks(into, square, rows);
                break;
            case square_kind::plants:
                write_plants(into, square);
                break;
            case square_kind::paint:
                write_paint(into, rows, paint);
                break;
            case square_kind::lights:
                write_lights(into, square);
                break;
            case square_kind::game:
                write_game(into, square);
                break;
            }
            any = into.any();
        });
        if (any)
            digests[at] = short_hex(digest);
    }
    return digests;
}

std::string square_digest(const fp::FpScope& scope, square_place place, const square_digests& kinds) {
    return full_digest(scope, "kemap/square/1", [&](form_writer& out) {
        out.integer(place.x);
        out.integer(place.z);
        out.array([&] {
            for (std::size_t at = 0; at < kinds.size(); ++at)
                if (const auto& digest = kinds[at])
                    out.array([&] {
                        out.text(square_kind_names[at]);
                        out.text(*digest);
                    });
        });
    });
}

std::string region_digest(const fp::FpScope& scope, square_place region, std::span<const placed_digest> squares) {
    return full_digest(scope, "kemap/region/1", [&](form_writer& out) {
        out.integer(region.x);
        out.integer(region.z);
        write_placed(out, squares);
    });
}

std::string world_digest(const fp::FpScope& scope, std::string_view settings, std::span<const placed_digest> regions) {
    return full_digest(scope, "kemap/world/1", [&](form_writer& out) {
        out.text(settings);
        write_placed(out, regions);
    });
}

std::string foliage_authored_digest(const fp::FpScope& scope, std::string_view settings,
                                    std::span<const placed_digest> squares) {
    return full_digest(scope, "kemap/foliage-authored/2", [&](form_writer& out) {
        out.text(settings);
        write_placed(out, squares);
    });
}

std::string settings_digest(const fp::FpScope& scope, const canonical_object& settings) {
    constexpr std::array<std::string_view, 5> left_out{"formatVersion", "displayName", "squareMetres", "regionSquares",
                                                       "numericIdHighWaterMark"};
    return full_digest(scope, "kemap/settings/1", [&](form_writer& out) {
        std::vector<form_writer::member> members;
        for (const auto& member : settings.members())
            if (!names_contain(left_out, member.name))
                members.push_back({member.name, [&out, &member] { out.encoded(member.value); }});
        out.object(std::move(members));
    });
}

std::string walk_settings_digest(const fp::FpScope& scope, const canonical_object& settings) {
    return full_digest(scope, "kemap/walk-settings/1", [&](form_writer& out) {
        out.encoded(settings.at("supportRecipe"));
        if (const auto resolver = settings.find("resolverIdentity"))
            out.encoded(*resolver);
        else
            out.null();
    });
}

digest256 surface_settings_digest(const fp::FpScope& scope, std::string_view surface) {
    return hash_named_list(scope, "kemap/surface-settings/1", [&](form_writer& out) { out.encoded(surface); });
}

} // namespace khaoz::worlddata::map
