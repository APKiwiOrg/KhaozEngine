#include "numeric_ownership.hpp"

#include "map_root.hpp"
#include "map_write.hpp"
#include "prefab_binding_order.hpp"
#include "prefab_set.hpp"
#include "typed_value.hpp"

#include <algorithm>
#include <cstddef>
#include <new>
#include <set>
#include <stdexcept>
#include <string>
#include <string_view>
#include <tuple>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

auto transfer_fields(std::string_view instance, const prefab_binding& binding) noexcept {
    return std::tuple_cat(std::tuple(instance), prefab_binding_fields(binding));
}

struct number_slot {
    std::string_view id;
    std::string_view subject;
    std::string_view path;
    std::size_t index;
    std::optional<std::size_t> binding_index;
    std::string_view suffix;
    bool placement = false;

    [[nodiscard]] std::string field_path() const {
        std::string result(path);
        result.append("[").append(std::to_string(index)).append("]").append(suffix);
        if (binding_index)
            result.append("[").append(std::to_string(*binding_index)).append("]");
        result.append(".numericId");
        return result;
    }
};

class number_check {
  public:
    number_check(std::int64_t high_water_mark, bool require_high_water)
        : mark_(high_water_mark), maximum_(high_water_mark), require_mark_(require_high_water) {
        if (mark_ < 0) {
            refusal error(refusal_reason::value_outside_range);
            error.field_path("$.numericIdHighWaterMark")
                .actual_integer(mark_)
                .high_water_mark(mark_)
                .minimum_integer(0);
            append(std::move(error));
        }
    }

    void add(std::int64_t id, const number_slot& slot) {
        const bool duplicate = !seen_.insert(id).second;
        const bool above = require_mark_ && id > mark_;
        if (id <= 0 || duplicate || above) {
            const auto path = slot.field_path();
            if (id <= 0) {
                auto error = finding(refusal_reason::value_outside_range, id, slot, path);
                error.actual_integer(id).minimum_integer(1);
                append(std::move(error));
            }
            if (duplicate)
                append(finding(refusal_reason::identity_duplicate, id, slot, path));
            if (above)
                append(finding(refusal_reason::numeric_id_high_water_exceeded, id, slot, path));
        }
        maximum_ = std::max(maximum_, id);
    }

    numeric_ownership_result complete() && {
        if (findings_.empty())
            return numeric_ownership{maximum_, {}};
        refusal first = findings_.front();
        if (first.reason == refusal_reason::out_of_memory)
            return first;
        return numeric_ownership{maximum_, findings_refusal{std::move(first), std::move(findings_)}};
    }

  private:
    void append(refusal error) {
        if (error.reason == refusal_reason::out_of_memory)
            throw std::bad_alloc{};
        findings_.push_back(std::move(error));
    }

    refusal finding(refusal_reason reason, std::int64_t id, const number_slot& slot,
                    std::string_view path) const noexcept {
        refusal error(reason);
        error.entity_id(slot.id).subject_kind(slot.subject).numeric_id(id).high_water_mark(mark_).field_path(path);
        if (slot.placement)
            error.placement_id(slot.id);
        return error;
    }

    std::int64_t mark_;
    std::int64_t maximum_;
    bool require_mark_;
    std::set<std::int64_t> seen_;
    std::vector<refusal> findings_;
};

void reservations(number_check& check, const prefab_set_records& set) {
    const auto transfers = stable_row_order(std::span(set.transfers), [](const auto& a, const auto& b) {
        const auto left = transfer_fields(a.instance_id, a.binding);
        const auto right = transfer_fields(b.instance_id, b.binding);
        return left < right ? -1 : right < left ? 1 : 0;
    });
    const auto transferred = [&](const prefab_instance& instance, const prefab_binding& binding) {
        if (!instance.removed || !instance.unpacked || binding.removed)
            return false;
        return std::ranges::binary_search(
            transfers, transfer_fields(instance.id, binding), std::ranges::less{},
            [](const auto* transfer) { return transfer_fields(transfer->instance_id, transfer->binding); });
    };
    for (std::size_t i = 0; i < set.instances.size(); ++i) {
        const auto& instance = set.instances[i];
        for (std::size_t j = 0; j < instance.bindings.entries.size(); ++j) {
            const auto& binding = instance.bindings.entries[j];
            if (binding.numeric_id && !transferred(instance, binding))
                check.add(*binding.numeric_id,
                          {binding.world_id, "prefab binding", "$.prefabs.instances", i, j, ".bindings.entries"});
        }
    }
    for (std::size_t index = 0; index < set.transfers.size(); ++index) {
        const auto& transfer = set.transfers[index];
        if (transfer.retired && transfer.binding.numeric_id)
            check.add(*transfer.binding.numeric_id,
                      {transfer.binding.world_id, "retired transfer", "$.prefabs.transfers", index, {}, ".binding"});
    }
}

} // namespace

numeric_ownership_result validate_numeric_ownership(const prefab_set_records* set, std::int64_t high_water_mark,
                                                    std::span<const prefab_identity_placement> placements,
                                                    bool require_high_water) noexcept {
    try {
        number_check check(high_water_mark, require_high_water);
        if (set)
            reservations(check, *set);
        for (std::size_t index = 0; index < placements.size(); ++index) {
            const auto& placement = placements[index];
            if (placement.numeric_id)
                check.add(*placement.numeric_id, {placement.id, "placement", "$.placements", index, {}, {}, true});
        }
        return std::move(check).complete();
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

numeric_ownership_result validate_numeric_ownership(const map_root& root,
                                                    std::span<const prefab_identity_placement> placements,
                                                    bool require_high_water) noexcept {
    try {
        const auto mark = root.member("numericIdHighWaterMark");
        const auto* prefabs = root.prefabs();
        return validate_numeric_ownership(prefabs ? &prefabs->data() : nullptr, mark ? numeric_id_of(*mark, true) : 0,
                                          placements, require_high_water);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
