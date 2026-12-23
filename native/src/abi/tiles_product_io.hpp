#pragma once

#include "tiles_outputs.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/manifest_input.hpp"
#include "worlddata/tiles/product_read.hpp"

#include <array>
#include <cstring>
#include <memory>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {

struct span_validation {
    static constexpr std::size_t max_records = 32;

    bool valid = false;
    std::uint32_t clearable = 0;

    [[nodiscard]] bool clears(std::size_t record) const noexcept {
        return record < max_records && ((clearable >> record) & 1U) != 0;
    }
};

/// Settles every overlap before the first write. Inputs may share storage with each other and with nothing else.
[[nodiscard]] inline span_validation validate_product_spans(std::span<const output_range> inputs,
                                                            std::span<const output_range> destinations,
                                                            std::span<const output_range> records) noexcept {
    const auto usable = [](output_range range) { return range.valid; };
    const auto shared = [](std::span<const output_range> ranges, output_range target) {
        return std::ranges::any_of(ranges, [&](output_range range) { return range.intersects(target); });
    };
    span_validation result{std::ranges::all_of(inputs, usable) && std::ranges::all_of(destinations, usable), 0};
    for (std::size_t i = 0; i < destinations.size(); ++i)
        if (shared(inputs, destinations[i]) || shared(destinations.subspan(i + 1), destinations[i]))
            result.valid = false;
    for (std::size_t i = 0; i < records.size(); ++i) {
        const auto record = records[i];
        if (i < span_validation::max_records && record.valid && record.bytes != 0 && !shared(inputs, record) &&
            !shared(destinations, record) && !shared(records.first(i), record) &&
            !shared(records.subspan(i + 1), record))
            result.clearable |= std::uint32_t{1} << i;
        else
            result.valid = false;
    }
    return result;
}

/// Clears each record that shares no storage. False means the call returns KHAOZ_ERROR_INVALID_ARGUMENT.
template <class... Records>
[[nodiscard]] bool clear_product_records(std::span<const output_range> inputs,
                                         std::span<const output_range> destinations, Records*... records) noexcept {
    static_assert(sizeof...(Records) > 0 && sizeof...(Records) <= span_validation::max_records);
    const std::array ranges{output_range(records)...};
    const auto checked = validate_product_spans(inputs, destinations, ranges);
    std::size_t index = 0;
    const auto clear = [&](auto* record) {
        if (checked.clears(index++))
            *record = {};
    };
    (clear(records), ...);
    return checked.valid;
}

struct product_counts {
    std::uint32_t& written;
    std::uint32_t& required;
};

/// One result array with the caller's buffer and its two counts.
struct product_array {
    const void* rows;
    std::size_t count, row_bytes;
    void* destination;
    std::uint32_t capacity;
    product_counts counts;

    template <class T>
        requires std::is_trivially_copyable_v<T>
    product_array(std::type_identity_t<std::span<const T>> source, T* buffer, std::uint32_t slots,
                  product_counts outputs) noexcept
        : rows(source.data()), count(source.size()), row_bytes(sizeof(T)), destination(buffer), capacity(slots),
          counts(outputs) {}
};

/// One result array that does not exist yet.
struct product_size {
    std::uint64_t count;
    std::uint32_t capacity;
    product_counts counts;
};

/// Reports every required count, or none when one needs more than 32 bits. KHAOZ_OK means that all arrays have room.
template <class Array> [[nodiscard]] khaoz_status size_product(std::initializer_list<Array> arrays) noexcept {
    if (std::ranges::any_of(arrays, [](const Array& array) { return array.count > UINT32_MAX; }))
        return KHAOZ_ERROR_UNSUPPORTED;
    bool fits = true;
    for (const auto& array : arrays) {
        array.counts.written = 0;
        array.counts.required = static_cast<std::uint32_t>(array.count);
        fits = fits && array.count <= array.capacity;
    }
    return fits ? KHAOZ_OK : KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
}

/// Reports every required count, then fills all arrays or none.
[[nodiscard]] inline khaoz_status copy_product(std::initializer_list<product_array> arrays) noexcept {
    if (const auto status = size_product(arrays); status != KHAOZ_OK)
        return status;
    for (const auto& array : arrays) {
        if (array.count != 0)
            std::memcpy(array.destination, array.rows, array.count * array.row_bytes);
        array.counts.written = array.counts.required;
    }
    return KHAOZ_OK;
}

[[nodiscard]] inline khaoz_tiles_product_outcome outcome_record(const product_outcome& outcome) noexcept {
    khaoz_tiles_product_outcome record{};
    record.kind = static_cast<std::uint8_t>(outcome.kind);
    record.parameter = static_cast<std::uint8_t>(outcome.parameter);
    record.field = static_cast<std::uint8_t>(outcome.field);
    if (outcome.region) {
        record.presence |= KHAOZ_TILES_OUTCOME_HAS_KEY;
        record.rx = outcome.region->rx;
        record.rz = outcome.region->rz;
    }
    if (outcome.plane) {
        record.presence |= KHAOZ_TILES_OUTCOME_HAS_PLANE;
        record.plane = *outcome.plane;
    }
    if (outcome.index) {
        record.presence |= KHAOZ_TILES_OUTCOME_HAS_INDEX;
        record.index = *outcome.index;
    }
    return record;
}

/// Only an uncovered field owns detail. The other reasons carry their identifiers in the refusal itself.
[[nodiscard]] inline khaoz_status refuse_product(const product_check& check, khaoz_tiles_refusal& refusal) {
    refusal_detail error;
    error.admission_reason = check.reason;
    if (check.region) {
        error.rx = check.region->rx;
        error.rz = check.region->rz;
    }
    error.plane = check.plane;
    if (check.reason == KHAOZ_TILES_UNCOVERED_FIELD)
        error.field.emplace(check.field);
    return input_result(KHAOZ_ERROR_INVALID_ARGUMENT, error, refusal);
}

/// KHAOZ_OK with an empty owner is a refusal, and the call must stop there.
[[nodiscard]] inline khaoz_status acquire_product(khaoz_worldstore_token lease, const khaoz_tiles_read_context* context,
                                                  product_need need, std::shared_ptr<const version>& owner,
                                                  khaoz_tiles_refusal& refusal) {
    owner.reset();
    refusal = {};
    if (const auto status = check_descriptor(context); status != KHAOZ_OK)
        return status;
    std::shared_ptr<const version> snapshot;
    if (const auto status = acquire_leased_version(lease, snapshot); status != KHAOZ_OK)
        return status;
    const auto check = admit_product(*snapshot, *context, need);
    if (check.reason)
        return refuse_product(check, refusal);
    owner = std::move(snapshot);
    return KHAOZ_OK;
}

struct product_request {
    khaoz_worldstore_token lease;
    const khaoz_tiles_read_context* context;
    product_need need;
};

/// Evaluates on an admitted owner of any document family. A reached failure is recorded and skips delivery.
template <class Evaluate, class Deliver>
[[nodiscard]] khaoz_status deliver_product(const std::shared_ptr<const version>& owner,
                                           khaoz_tiles_product_outcome& outcome, Evaluate evaluate, Deliver deliver) {
    product_outcome failure;
    const auto product = evaluate(owner, failure);
    if (failure.failed()) {
        outcome = outcome_record(failure);
        return KHAOZ_OK;
    }
    return deliver(product);
}

/// Admits a world lease, then delivers its product. A refusal skips evaluation.
template <class Evaluate, class Deliver>
[[nodiscard]] khaoz_status read_product(const product_request& request, khaoz_tiles_product_outcome& outcome,
                                        khaoz_tiles_refusal& refusal, Evaluate evaluate, Deliver deliver) {
    std::shared_ptr<const version> owner;
    if (const auto status = acquire_product(request.lease, request.context, request.need, owner, refusal);
        status != KHAOZ_OK || !owner)
        return status;
    return deliver_product(owner, outcome, std::move(evaluate), std::move(deliver));
}

/// Admits a world lease and measures its product. Only KHAOZ_OK from `fit` builds the product and delivers it.
template <class Measure, class Fit, class Build, class Deliver>
[[nodiscard]] khaoz_status read_measured_product(const product_request& request, khaoz_tiles_product_outcome& outcome,
                                                 khaoz_tiles_refusal& refusal, Measure measure, Fit fit, Build build,
                                                 Deliver deliver) {
    std::shared_ptr<const version> owner;
    if (const auto status = acquire_product(request.lease, request.context, request.need, owner, refusal);
        status != KHAOZ_OK || !owner)
        return status;
    return deliver_product(owner, outcome, std::move(measure), [&](const auto& sizes) {
        const khaoz_status status = fit(sizes);
        return status == KHAOZ_OK ? deliver_product(owner, outcome, std::move(build), std::move(deliver)) : status;
    });
}

} // namespace khaoz::worlddata::tiles
