#pragma once

#include "folder_answers.hpp"
#include "folder_budget.hpp"

#include "../json/token_reader.hpp"

#include <exception>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {

/// Carries an answer out of the reading of one file.
struct folder_refused final : std::exception {
    explicit folder_refused(folder_failure answer) noexcept : detail(answer) {}
    folder_failure detail;
};

/// Runs the work on one file and turns everything that it throws into an answer about that file.
template <typename Work> auto folder_guarded(const folder_file& file, const Work& work) noexcept -> decltype(work()) {
    try {
        return work();
    } catch (const folder_refused& refused) {
        return refused.detail;
    } catch (const json::read_error&) {
        return folder_failure{folder_fault::malformed, file};
    } catch (const budget_exceeded&) {
        return folder_failure{folder_fault::over_budget, file};
    } catch (const std::bad_alloc&) {
        return folder_failure{folder_fault::out_of_memory, file};
    } catch (const std::length_error&) {
        return folder_failure{folder_fault::out_of_memory, file};
    } catch (...) {
        // What a system says about a path that it cannot use has a type of its own on each of them.
        return folder_failure{folder_fault::unreadable, file};
    }
}

} // namespace khaoz::worlddata::map
