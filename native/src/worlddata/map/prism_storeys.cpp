#include "prism_storeys.hpp"

#include "map_write.hpp"
#include "prefab_document_values.hpp"

#include <map>

namespace khaoz::worlddata::map::prefab_document {
namespace {

class storey_index {
  public:
    storey_index(const building_intent_records* intent, const prefab_set_records* set) {
        if (intent != nullptr)
            for (const auto& storey : intent->storeys)
                storeys_.try_emplace(storey.id, &storey);
        if (set != nullptr)
            for (const auto& transfer : set->transfers) {
                const auto& binding = transfer.binding;
                if (binding.child.kind == "Record") {
                    const auto [position, inserted] = record_transfers_.try_emplace(binding.world_id, &transfer);
                    if (!inserted)
                        position->second = nullptr;
                } else if (binding.child.kind == "Storey" && !transfer.retired && !binding.removed) {
                    storey_transfers_.emplace(transfer.instance_id, binding.world_id);
                }
            }
    }

    void check(std::string_view id, const prism_domain& prism) const {
        const auto found = prism.storey_id ? storeys_.find(*prism.storey_id) : storeys_.end();
        if (found == storeys_.end()) {
            auto error = refusal(reason::reference_missing)
                             .record_id(id)
                             .space_id(prism.space.id)
                             .subject_kind("storey")
                             .field_path("StoreyId");
            if (prism.storey_id)
                error.entity_id(*prism.storey_id);
            reject(error);
        }

        const auto& storey = *found->second;
        const bool bad_prism = !prism.instance_id || !prism.instance_id->empty();
        if (bad_prism || storey.instance_id) {
            auto error = refusal(reason::authored_ownership_mismatch)
                             .record_id(id)
                             .space_id(prism.space.id)
                             .entity_id(storey.id)
                             .subject_kind("storey")
                             .field_path(bad_prism ? "InstanceId" : "Storey.InstanceId");
            if (prism.instance_id)
                error.instance_id(*prism.instance_id);
            const auto actual = bad_prism ? prism.instance_id : storey.instance_id;
            if (actual)
                error.actual_text(*actual);
            reject(error);
        }
        const auto binding = record_transfers_.find(id);
        if (binding == record_transfers_.end())
            return;
        const auto* transfer = binding->second;
        if (transfer == nullptr)
            reject(refusal(reason::prefab_state_unreadable));
        if (transfer->retired || transfer->binding.removed ||
            !storey_transfers_.contains({transfer->instance_id, storey.id}))
            reject(refusal(reason::space_storey_transfer_missing)
                       .record_id(id)
                       .instance_id(transfer->instance_id)
                       .entity_id(storey.id)
                       .field_path("Transfers"));
    }

  private:
    std::map<std::string_view, const prefab_storey*> storeys_;
    std::map<std::string_view, const prefab_binding_transfer*> record_transfers_;
    std::set<std::pair<std::string_view, std::string_view>> storey_transfers_;
};

} // namespace

static void check_patch_storeys(const surface_patch& patch, std::optional<storey_index>& index,
                                const building_intent_records* intent, const prefab_set_records* set) {
    for (const auto& row : patch.data().records)
        if (const auto* prism = std::get_if<prism_domain>(&row.value)) {
            if (!index)
                index.emplace(intent, set);
            index->check(row.id, *prism);
        }
}

void check_prism_storeys(std::span<const surface_patch> patches, const building_intent_records* intent,
                         const prefab_set_records* set) {
    const auto order = stable_row_order(
        patches, [](const auto& left, const auto& right) { return key_compare(left.data().key, right.data().key); });
    std::optional<storey_index> index;
    for (const auto* patch : order)
        check_patch_storeys(*patch, index, intent, set);
}

void check_prism_storeys(std::span<const effective_authored_patch> patches, const building_intent_records* intent,
                         const prefab_set_records* set) {
    std::optional<storey_index> index;
    for (const auto& patch : patches)
        check_patch_storeys(*patch.patch, index, intent, set);
}

} // namespace khaoz::worlddata::map::prefab_document
