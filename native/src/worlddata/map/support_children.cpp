#include "support_children.hpp"

#include "map_text.hpp"
#include "prefab_reference_edit.hpp"
#include "prefab_slots.hpp"
#include "prefab_walk_record.hpp"

#include <charconv>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;
using prefab_walk_detail::walk;

constexpr prefab_transform identity{{0, 0, 0}, 0, 1};
constexpr std::string_view patch_prefix = "/patches/";
constexpr std::string_view surface_prefix = "/surface";

struct split_resource {
    std::string_view placement_id;
    std::string_view resource_id;
    std::string prefix;
    prefab_slot_table slots;
    prefab_remap_storage& memory;
    std::map<std::string_view, std::string_view, std::less<>> keys{};

    std::string_view compound(std::string_view id) {
        const auto found = keys.lower_bound(id);
        if (found != keys.end() && found->first == id)
            return found->second;
        auto qualified = prefix;
        qualified.append(id);
        const auto retained = memory.scoped(qualified, true);
        keys.emplace_hint(found, id, retained);
        return retained;
    }
};

class split_edit final : public prefab_reference_edit {
  public:
    split_edit(split_resource& resource, std::string base, std::size_t first_patch, bool record_edit)
        : prefab_reference_edit(resource.memory), resource_(resource), base_(std::move(base)),
          first_patch_(first_patch), record_edit_(record_edit) {}

    std::string_view text(prefab_path path, std::string_view kind, std::string_view id) override {
        const auto rendered = path.text();
        const auto resource_path = translate(rendered.view());
        const auto found = resource_.slots.find(resource_path);
        if (found == resource_.slots.end())
            reject(refusal(reason::reference_missing).resource_id(resource_.resource_id)
                       .placement_id(resource_.placement_id).reference_path(std::string_view(resource_path))
                       .child_kind(kind).entity_id(id));
        const bool local = found->second->target.scope == "Local";
        if (local && id != prefab_parent_id)
            return resource_.compound(id);
        return memory.scoped(id, local);
    }

  private:
    std::string translate(std::string_view path) const {
        if (record_edit_) {
            if (path == "/anchor/surfaceId")
                return std::string(patch_prefix) + std::to_string(first_patch_) + "/key/surfaceId";
            return base_ + std::string(path.substr(std::string_view("/value").size()));
        }
        if (path.starts_with("/surface/"))
            return base_ + std::string(path.substr(surface_prefix.size()));
        const auto ordinal = path.substr(patch_prefix.size());
        const auto end = ordinal.find('/');
        const auto digits = ordinal.substr(0, end);
        std::size_t index = 0;
        std::from_chars(digits.data(), digits.data() + digits.size(), index);
        return std::string(patch_prefix) + std::to_string(first_patch_ + index) + std::string(ordinal.substr(end));
    }

    split_resource& resource_;
    std::string base_;
    std::size_t first_patch_;
    bool record_edit_;
};

prefab_child surface_child(split_resource& resource, const prefab_surface& source, std::size_t ordinal,
                           std::span<const surface_patch* const> patches, std::size_t first_patch) {
    split_edit edit(resource, "/surfaces/" + std::to_string(ordinal), first_patch, false);
    const walk visit{{}, &edit};
    prefab_surface_child mapped{walk_surface(visit, prefab_path(surface_prefix), source), {}};
    mapped.patches.reserve(patches.size());
    for (std::size_t i = 0; i < patches.size(); ++i) {
        auto view = patches[i]->data();
        view.records = {};
        mapped.patches.push_back(retain_remapped_patch(walk_patch(visit, prefab_path{}.at("/patches", i), view)));
    }
    const auto id = resource.compound(source.id);
    mapped.surface.id = id;
    prefab_child child{{"Surface", id}, std::move(mapped), identity, {}, "Surface"};
    child.references = remapped_prefab_slots(child, resource.memory, false);
    return child;
}

prefab_child record_child(split_resource& resource, topology_record record, patch_key_view key,
                          std::size_t patch_ordinal, std::size_t record_ordinal) {
    split_edit edit(resource,
                    std::string(patch_prefix) + std::to_string(patch_ordinal) + "/records/" +
                        std::to_string(record_ordinal),
                    patch_ordinal, true);
    const walk visit{{}, &edit};
    const auto anchor = visit.key(prefab_path{}, "/anchor", key);
    auto mapped = visit.record(prefab_path("/value"), record);
    mapped.id = resource.compound(record.id);
    prefab_child child{{"Record", mapped.id}, prefab_record_child{retain_remapped_record(mapped, resource.memory), anchor},
                       identity, {}, "Record"};
    child.references = remapped_prefab_slots(child, resource.memory, false);
    return child;
}

} // namespace

prefab_remap_result split_support_children(std::string_view placement_id, std::string_view resource_id,
                                          const support_payload& support) noexcept {
    try {
        prefab_remap_draft output;
        split_resource resource{placement_id, resource_id, std::string(placement_id) + "/" + std::string(resource_id) + "/",
                                index_prefab_remap_slots(support.references), output.storage()};
        const auto surfaces = stable_row_order(std::span(support.surfaces), [](const auto& left, const auto& right) {
            return ordinal_compare(left.id, right.id);
        });
        const auto patches = stable_row_order(std::span(support.patches), prefab_walk_detail::patch_order);
        auto& children = output.children();
        auto count = surfaces.size();
        if (count > children.max_size())
            return refusal(reason::out_of_memory);
        for (const auto* patch : patches) {
            if (patch->data().records.size() > children.max_size() - count)
                return refusal(reason::out_of_memory);
            count += patch->data().records.size();
        }
        children.reserve(count);
        std::size_t first_patch = 0;
        std::size_t next_patch = 0;
        for (std::size_t i = 0; i < surfaces.size(); ++i) {
            while (next_patch < patches.size() && patches[next_patch]->data().key.surface_id == surfaces[i]->id)
                ++next_patch;
            children.push_back(surface_child(resource, *surfaces[i], i,
                std::span(patches).subspan(first_patch, next_patch - first_patch), first_patch));
            first_patch = next_patch;
        }
        for (std::size_t i = 0; i < patches.size(); ++i) {
            const auto& patch = patches[i]->data();
            const auto records = stable_row_order(patch.records, [](const auto& left, const auto& right) {
                return ordinal_compare(left.id, right.id);
            });
            for (std::size_t k = 0; k < records.size(); ++k)
                children.push_back(record_child(resource, *records[k], patch.key, i, k));
        }
        return std::unique_ptr<const prefab_child_product>(std::move(output.product));
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
