#include "map_random_pages.hpp"

#include "worlddata/map/folder_plant_geometry.hpp"
#include "worlddata/map/folder_writing.hpp"
#include "worlddata/map/normal_form.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/scene_dependencies.hpp"
#include "worlddata/map/scene_generation.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <limits>
#include <new>
#include <set>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace map_random {
namespace {

using namespace khaoz::worlddata::map;

struct owner_kind {
    thing_kind page;
    std::string_view captured;
};

constexpr std::array page_owners{
    owner_kind{thing_kind::instance, "Prefab"},    owner_kind{thing_kind::placement, "Placement"},
    owner_kind{thing_kind::light, "Light"},        owner_kind{thing_kind::marker, "Marker"},
    owner_kind{thing_kind::roof_link, "RoofLink"}, owner_kind{thing_kind::roof_group, "RoofGroup"},
    owner_kind{thing_kind::surface, "Surface"},    owner_kind{thing_kind::water, "WaterBody"}};

std::string page_patch_id(std::string_view surface, std::string_view slot_x, std::string_view slot_z) {
    return canonical_decoded(surface) + "/" + canonical_decoded(slot_x) + "/" + canonical_decoded(slot_z);
}

bool intersects(const reach_entry& row, scene_box box) {
    return static_cast<double>(row.box[0]) <= box.max_x * 100 && static_cast<double>(row.box[1]) <= box.max_z * 100 &&
           static_cast<double>(row.box[2]) >= box.min_x * 100 && static_cast<double>(row.box[3]) >= box.min_z * 100;
}

bool physical(scene_dependency_key key) { return key.kind == "Record" || key.kind == "Surface" || key.kind == "Patch"; }

struct record_needs {
    std::vector<scene_dependency_key> keys;
    bool exhausted = false;

    static void receive(void* context, scene_dependency_key dependency) noexcept {
        auto& needs = *static_cast<record_needs*>(context);
        if (needs.exhausted || dependency.kind != "Record")
            return;
        try {
            needs.keys.push_back(dependency);
        } catch (const std::bad_alloc&) {
            needs.exhausted = true;
        } catch (const std::length_error&) {
            needs.exhausted = true;
        }
    }
};

} // namespace

void pages::index_pieces(std::span<const written_file> files) {
    for (const auto& file : files) {
        const auto kind = file.name.kind;
        if (kind != folder_kind::things && kind != folder_kind::ground)
            continue;
        folder_lines(file.text, file.name, start_.map_id).for_each([&](std::string_view text, std::uint64_t) {
            const canonical_object row(text);
            if (kind == folder_kind::ground) {
                const canonical_object patch(canonical_object(row.at("patch")).at("key"));
                const auto id = patch.at("surfaceId");
                patches_.emplace(page_patch_id(id, patch.at("slotX"), patch.at("slotZ")),
                                 authored_row{file.name.place, thing_kind::surface, id});
                return;
            }
            if (const auto mask = row.find("plantMask")) {
                const auto id = canonical_decoded(canonical_object(*mask).at("id"));
                mask_homes_.emplace(id, file.name.place);
                return;
            }
            for (const auto entry : page_owners) {
                if (const auto payload = row.find(thing_kind_names[static_cast<std::size_t>(entry.page)])) {
                    const auto id = canonical_object(*payload).at("id");
                    objects_.emplace(edit_subject_key(entry.captured, canonical_decoded(id)),
                                     authored_row{file.name.place, entry.page, id});
                    return;
                }
            }
        });
    }
}

class pages::seat_selection {
  public:
    seat_selection(const pages& source, const scene_generation& captured, form_writer& out)
        : source_(source), captured_(captured), out_(out) {}

    void write(place square, std::span<const place> loaded) {
        const auto x = static_cast<double>(square.x) * square_metres;
        const auto z = static_cast<double>(square.z) * square_metres;
        constexpr double inset = 1.0 / 4096;
        // Initial physical coverage uses the cells in the requested square (scene_demand.cpp, D125–132).
        discover({x, -512, z, x + square_metres - inset, 512, z + square_metres - inset},
                 [](const scene_resource& candidate) { return candidate.key.kind == "Patch"; });
        for (const auto& [name, row] : source_.objects_)
            if (std::ranges::find(loaded, row.home) != loaded.end())
                add_owner(name);
        std::size_t next_owner = 0, next_patch = 0;
        while (next_owner < pending_.size() || next_patch < pending_patches_.size()) {
            if (next_owner < pending_.size())
                follow(pending_[next_owner++]);
            if (next_patch < pending_patches_.size())
                follow_patch(pending_patches_[next_patch++]);
        }
        out_.array([&] {
            for (const auto& proof : setting_floors_)
                out_.text(proof);
            for (const auto home : proofs_) {
                out_.integer(home.x);
                out_.integer(home.z);
                if (const auto* entry = source_.entry(home)) {
                    for (const auto& digest : entry->digests) {
                        if (digest)
                            out_.text(hex_text(*digest));
                        else
                            out_.null();
                    }
                }
            }
        });
    }

  private:
    std::optional<std::string_view> captured_owner(scene_dependency_key key) const {
        const auto row = captured_.contents().rows.find(key);
        return row == captured_.contents().rows.end() ? std::nullopt : row->second.owner;
    }

    const authored_row* article(scene_dependency_key key) const {
        if (const auto name = captured_owner(key)) {
            const auto owner = source_.objects_.find(*name);
            return owner == source_.objects_.end() ? nullptr : &owner->second;
        }
        if (key.kind == "Record") {
            const auto record = captured_.native().records.find(key.id);
            if (record == captured_.native().records.end())
                return nullptr;
            const auto patch = source_.patches_.find(scene_patch_id(record->second));
            return patch == source_.patches_.end() ? nullptr : &patch->second;
        }
        if (key.kind == "Patch") {
            const auto patch = source_.patches_.find(key.id);
            return patch == source_.patches_.end() ? nullptr : &patch->second;
        }
        const auto item = source_.objects_.find(edit_subject_key(key.kind, key.id));
        return item == source_.objects_.end() ? nullptr : &item->second;
    }

    void add_owner(std::string_view name) {
        if (captured_.contents().owners.contains(name) && chosen_.insert(name).second)
            pending_.push_back(name);
    }

    void take_patch(patch_key_view key) {
        const auto id = scene_patch_id(key);
        const auto patch = source_.patches_.find(id);
        if (patch != source_.patches_.end() && chosen_patches_.insert(id).second) {
            proofs_.insert(patch->second.home);
            if (const auto* settings = source_.settings_->surface_digest(patch->second.quoted_id))
                setting_floors_.insert(hex_text(*settings));
            pending_patches_.push_back(key);
        }
    }

    void take_record(std::string_view id) {
        const auto native = captured_.native().records.find(id);
        if (native != captured_.native().records.end())
            take_patch(native->second);
    }

    void take(scene_dependency_key key, const authored_row& row) {
        proofs_.insert(row.home);
        if (const auto name = captured_owner(key))
            add_owner(*name);
        else if (key.kind == "Record")
            take_record(key.id);
        else if (key.kind == "Patch") {
            const auto metadata = captured_.native().patches.find(key.id);
            if (metadata != captured_.native().patches.end())
                take_patch(metadata->second->key.view());
        }
    }

    void follow_patch(patch_key_view key) {
        const auto metadata = captured_.native().patches.find(scene_patch_id(key));
        if (metadata == captured_.native().patches.end())
            return;
        for (const auto& owner : metadata->second->dependencies)
            take_patch(owner.view());
        const auto authored = captured_.lease().picture().root->patches();
        const auto found =
            std::ranges::find_if(authored, [&](const surface_patch& patch) { return patch.data().key == key; });
        if (found == authored.end())
            return;

        // A named native record takes its entire anchor patch (scene_demand.cpp, D223–252).
        record_needs needs;
        for (const auto& record : found->data().records)
            scene_record_dependencies(record, {&needs, record_needs::receive});
        if (needs.exhausted)
            throw std::bad_alloc();
        for (const auto dependency : needs.keys)
            take_record(dependency.id);
    }

    bool reaches(const authored_row& row, scene_dependency_key resource, const reach_entry& incoming) const {
        if (incoming.owner != row.home)
            return false;
        if (resource.kind == "Patch" && incoming.patch) {
            const auto anchor = canonical_items(incoming.anchor);
            return anchor.size() == 3 && page_patch_id(anchor[0], anchor[1], anchor[2]) == resource.id;
        }
        if (resource.kind == "Record" && incoming.kind == thing_kind::record)
            return canonical_decoded(incoming.id) == resource.id;
        return !incoming.patch && incoming.kind == row.kind && incoming.id == row.quoted_id;
    }

    void hit(scene_dependency_key key, scene_box box) {
        const auto* row = article(key);
        if (row == nullptr)
            return;
        const auto squares = plant_squares({box.min_x, box.min_z, box.max_x, box.max_z});
        if (squares.contains(row->home)) {
            take(key, *row);
            return;
        }
        for (auto z = squares.first.z; z <= squares.last.z; ++z)
            for (auto x = squares.first.x; x <= squares.last.x; ++x)
                if (const auto* page = source_.reach({x, z}))
                    for (const auto& entry : page->things_of({x, z}))
                        if (reaches(*row, key, entry) && intersects(entry, box)) {
                            take(key, *row);
                        }
    }

    template <typename Filter> void discover(scene_box box, const Filter& accepts) {
        const scene_row_filter filter{&accepts, [](const void* context, const scene_resource& row) noexcept {
                                          return (*static_cast<const Filter*>(context))(row);
                                      }};
        std::uint64_t visits = 0;
        for (const auto key : captured_.spatial().query(box, filter, captured_.metadata().size(), visits))
            hit(key, box);
    }

    void follow(std::string_view owner_name) {
        const auto& owner = captured_.contents().owners.find(owner_name)->second;
        const auto own_row = source_.objects_.find(owner_name);
        const auto* page = own_row == source_.objects_.end() ? nullptr : source_.reach(own_row->second.home);
        // An acquired attachment takes its floor patches and named anchors (scene_demand.cpp, D318–324).
        for (const auto& attachment : owner.attachments) {
            if (attachment.retired)
                continue;
            for (const auto& child : attachment.children) {
                if (child.anchor)
                    take_patch(*child.anchor);
                if (child.local_child.kind == "Surface") {
                    const auto rows = captured_.native().by_surface.find(child.world_id);
                    if (rows != captured_.native().by_surface.end())
                        for (const auto* entry : rows->second)
                            take_patch(entry->key.view());
                }
            }
        }
        for (const auto name : owner.resources) {
            const auto& row = captured_.contents().rows.find(name)->second;
            for (const auto dependency : row.dependencies) {
                if (const auto* target = article(dependency); target && own_row != source_.objects_.end()) {
                    const auto home = own_row->second.home;
                    const auto same_square = target->home == home;
                    const auto referred =
                        page && std::ranges::any_of(page->names_of(home), [&](const name_entry& ref) {
                            return ref.owner == target->home && canonical_decoded(ref.id) == dependency.id;
                        });
                    if (same_square || referred)
                        take(dependency, *target);
                }
                if (const auto& area = row.bounds; area && name.kind == "Surface" && dependency.kind == "Surface" &&
                                                   captured_.lease().surface(dependency.id))
                    discover(*area, [&](const scene_resource& candidate) {
                        if (candidate.key.kind != "Patch")
                            return false;
                        const auto hit = captured_.native().patches.find(candidate.key.id);
                        return hit != captured_.native().patches.end() && hit->second->key.surface_id == dependency.id;
                    });
            }
        }
        const auto seat = [&](double x, double z) {
            constexpr auto infinity = std::numeric_limits<double>::infinity();
            discover({x - 2, -infinity, z - 2, x + 2, infinity, z + 2},
                     [](const scene_resource& candidate) { return physical(candidate.key); });
        };
        for (const auto& [x, z] : owner.placement_seats)
            seat(x, z);
        for (const auto& marker : owner.marker_seats) {
            constexpr effective_transform identity{0, 0, 0, 0, 1};
            const auto point = scene_point(marker.position, marker.pose.value_or(identity));
            if (const auto* sample = std::get_if<scene_box>(&point))
                seat(sample->min_x, sample->min_z);
        }
    }

    const pages& source_;
    const scene_generation& captured_;
    form_writer& out_;
    std::set<std::string_view> chosen_;
    std::vector<std::string_view> pending_;
    std::set<std::string> chosen_patches_;
    std::vector<patch_key_view> pending_patches_;
    std::set<place, square_order> proofs_;
    std::set<std::string> setting_floors_;
};

void pages::write_seats(form_writer& out, const scene_generation& captured, place square,
                        std::span<const place> loaded) const {
    seat_selection(*this, captured, out).write(square, loaded);
}

} // namespace map_random
