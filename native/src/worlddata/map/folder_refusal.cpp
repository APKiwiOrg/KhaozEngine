#include "folder_refusal.hpp"

#include "answer_errors.hpp"
#include "canonical_text.hpp"
#include "refusal_error.hpp"
#include "root_digest.hpp"
#include "scene_capture_checks.hpp"

#include <memory>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {

namespace {

folder_fault fault_of(const refusal& refused) noexcept {
    switch (refused.reason) {
    case refusal_reason::out_of_memory:
        return folder_fault::out_of_memory;
    case refusal_reason::reference_missing:
    case refusal_reason::prefab_effective_light_owner_missing:
        return folder_fault::missing_target;
    default:
        return folder_fault::malformed;
    }
}

} // namespace

bool ran_out_of_memory(const std::error_code& failure) noexcept { return failure == std::errc::not_enough_memory; }

folder_failure caught_failure(const folder_file& file) noexcept {
    const auto because = [&](folder_fault fault) { return folder_failure{fault, file}; };
    try {
        throw;
    } catch (const folder_refused& refused) {
        return refused.detail;
    } catch (const plant_fanout_exceeded& exceeded) {
        auto failure = because(folder_fault::plant_fanout);
        failure.fanout = exceeded.fanout;
        return failure;
    } catch (const plant_rule_work_exceeded& exceeded) {
        auto failure = because(folder_fault::plant_rule_work);
        failure.rule_work = exceeded.work;
        return failure;
    } catch (const json::read_error&) {
        return because(folder_fault::malformed);
    } catch (const budget_exceeded&) {
        return because(folder_fault::over_budget);
    } catch (const std::bad_alloc&) {
        return because(folder_fault::out_of_memory);
    } catch (const std::length_error&) {
        return because(folder_fault::out_of_memory);
    } catch (const std::system_error& failed) {
        return because(ran_out_of_memory(failed.code()) ? folder_fault::out_of_memory : folder_fault::unreadable);
    } catch (const refusal_error& refused) {
        return because(fault_of(refused.detail));
    } catch (const digest_refusal_error& refused) {
        return because(fault_of(refused.detail));
    } catch (const not_exact&) {
        return because(folder_fault::out_of_range);
    } catch (const limit_reached& refused) {
        return because(fault_of(refused.detail) == folder_fault::out_of_memory ? folder_fault::out_of_memory
                                                                               : folder_fault::out_of_range);
    } catch (const scene_refused& refused) {
        if (const auto& detail = refused.detail; detail && fault_of(*detail) == folder_fault::out_of_memory)
            return because(folder_fault::out_of_memory);
        return because(folder_fault::out_of_range);
    } catch (...) {
        // What a system says about a path that it cannot use has a type of its own on each of them.
        return because(folder_fault::unreadable);
    }
}

void refuse_row(const row_place& place, folder_fault fault, std::optional<std::int64_t> number) {
    folder_failure failure{fault, place.file};
    failure.line = place.line();
    failure.number = number;
    throw folder_refused(std::move(failure));
}

void refuse_missing(const row_place& place, failure_names names) {
    folder_failure failure{folder_fault::missing_target, place.file};
    failure.line = place.line();
    failure.names = std::make_shared<const failure_names>(std::move(names));
    throw folder_refused(std::move(failure));
}

void refuse_caught(const row_place& place) {
    auto failure = caught_failure(place.file);
    const bool of_the_row = failure.fault == folder_fault::malformed || failure.fault == folder_fault::out_of_range ||
                            failure.fault == folder_fault::missing_target;
    if (of_the_row && !failure.line)
        failure.line = place.line();
    throw folder_refused(std::move(failure));
}

void refuse_caught(const row_place& place, std::string_view list, std::string_view row) {
    try {
        throw;
    } catch (const refusal_error& refused) {
        const auto& detail = refused.detail;
        const auto kind = detail.subject_kind().view();
        const bool prefab = kind == "prefab";
        if (detail.reason == refusal_reason::reference_missing && (prefab || kind == "asset")) {
            failure_names names{{list, canonical_decoded(canonical_object(row).at("id"))}};
            // A refusal cuts a long name, and its first part would be another name.
            if (const auto& model = prefab ? detail.resource_id() : detail.asset_id(); !model.truncated())
                names.target = named_thing{prefab ? "prefab" : "asset", std::string(model.view())};
            refuse_missing(place, std::move(names));
        }
    } catch (...) {
        refuse_caught(place);
    }
    refuse_caught(place);
}

} // namespace khaoz::worlddata::map
