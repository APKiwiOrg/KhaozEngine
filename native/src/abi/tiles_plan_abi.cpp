#include "tiles_plan.hpp"

#include "abi_guard.hpp"
#include "common/fp_scope.hpp"
#include "tiles_handles.hpp"
#include "tiles_product_io.hpp"
#include "worlddata/tiles/clearance_plan.hpp"
#include "worlddata/tiles/clearance_solid.hpp"

#include <array>
#include <cstdint>
#include <memory>
#include <utility>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

static_assert(samples_product == KHAOZ_TILES_CLEARANCE_SAMPLES && solid_product == KHAOZ_TILES_CLEARANCE_SOLID);

clearance_plan_handle_table<const clearance_plan> clearance_plans;

/// The schedule as the export copies it. Counts past 32 bits are refused before anything is copied.
struct schedule_records {
    std::vector<khaoz_tiles_clearance_input> rows;
    std::vector<std::uint8_t> text;
};

schedule_records records_of(const clearance_plan& plan) {
    schedule_records records;
    for (const auto& resource : plan.resources) {
        auto& row = records.rows.emplace_back();
        row.ordinal = static_cast<std::uint32_t>(records.rows.size() - 1);
        row.demand = resource.products;
        row.mesh_ref.offset_bytes = static_cast<std::uint32_t>(records.text.size());
        row.mesh_ref.length_bytes = static_cast<std::uint32_t>(resource.reference.size() * 2);
        row.mesh_ref.present = 1;
        for (const char16_t unit : resource.reference) {
            records.text.push_back(static_cast<std::uint8_t>(unit & 0xffU));
            records.text.push_back(static_cast<std::uint8_t>(unit >> 8U));
        }
    }
    return records;
}
} // namespace

khaoz_status khaoz::worlddata::tiles::acquire_clearance_plan(khaoz_worldstore_token token,
                                                             std::shared_ptr<const clearance_plan>& retained) {
    return clearance_plans.acquire(token, retained);
}

khaoz_status KHAOZ_CALL khaoz_tiles_prepare_clearance(khaoz_worldstore_token lease,
                                                      const khaoz_tiles_read_context* context,
                                                      khaoz_worldstore_token* plan,
                                                      khaoz_tiles_product_outcome* outcome,
                                                      khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(context)};
        if (!clear_product_records(inputs, {}, plan, outcome, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        const auto evaluate = [&](const std::shared_ptr<const version>& owner,
                                  product_outcome& failure) -> std::shared_ptr<const clearance_plan> {
            auto planned = plan_clearance(scope, owner, failure);
            return planned ? std::make_shared<const clearance_plan>(*std::move(planned)) : nullptr;
        };
        const auto deliver = [&](const std::shared_ptr<const clearance_plan>& planned) {
            return planned ? clearance_plans.insert(planned, *plan) : KHAOZ_ERROR_UNSUPPORTED;
        };
        return read_product({lease, context, product_need::clearance}, *outcome, *refusal, evaluate, deliver);
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_read_clearance_inputs(khaoz_worldstore_token plan,
                                                          const khaoz_tiles_clearance_input_buffers* buffers,
                                                          khaoz_tiles_clearance_input_counts* counts,
                                                          khaoz_tiles_refusal* refusal) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&]() -> khaoz_status {
        const std::array inputs{output_range(buffers)};
        std::array<output_range, 2> destinations;
        if (inputs.front().valid)
            destinations = {output_range(buffers->rows, buffers->row_capacity),
                            output_range(buffers->text, buffers->text_capacity)};
        if (!clear_product_records(inputs, destinations, counts, refusal))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        std::shared_ptr<const clearance_plan> retained;
        if (const auto status = acquire_clearance_plan(plan, retained); status != KHAOZ_OK)
            return status;
        const auto [rows, text] = records_of(*retained);
        return copy_product(
            {{rows, buffers->rows, buffers->row_capacity, {counts->rows_written, counts->rows_required}},
             {text, buffers->text, buffers->text_capacity, {counts->text_written, counts->text_required}}});
    });
}

khaoz_status KHAOZ_CALL khaoz_tiles_release_clearance_plan(khaoz_worldstore_token plan) {
    const khaoz::fp::FpScope scope;
    return khaoz::abi::guard([&] { return clearance_plans.erase(plan); });
}
