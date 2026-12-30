#include "folder_refusal.hpp"

#include "refusal_error.hpp"
#include "root_digest.hpp"

#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {

bool ran_out_of_memory(const std::error_code& failure) noexcept { return failure == std::errc::not_enough_memory; }

folder_failure caught_failure(const folder_file& file) noexcept {
    const auto because = [&](folder_fault fault) { return folder_failure{fault, file}; };
    const auto because_of = [&](const refusal& refused) {
        return because(refused.reason == refusal_reason::out_of_memory ? folder_fault::out_of_memory
                                                                       : folder_fault::malformed);
    };
    try {
        throw;
    } catch (const folder_refused& refused) {
        return refused.detail;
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
        return because_of(refused.detail);
    } catch (const digest_refusal_error& refused) {
        return because_of(refused.detail);
    } catch (...) {
        // What a system says about a path that it cannot use has a type of its own on each of them.
        return because(folder_fault::unreadable);
    }
}

} // namespace khaoz::worlddata::map
