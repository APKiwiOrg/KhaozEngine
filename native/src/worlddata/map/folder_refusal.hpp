#pragma once

#include "folder_answers.hpp"
#include "folder_budget.hpp"

#include "../json/token_reader.hpp"

#include <exception>
#include <system_error>

namespace khaoz::worlddata::map {

/// Carries an answer out of the reading of one file.
struct folder_refused final : std::exception {
    explicit folder_refused(folder_failure answer) noexcept : detail(answer) {}
    folder_failure detail;
};

/// Whether a system has told that it found no memory, which it says in its own way in the place of std::bad_alloc.
[[nodiscard]] bool ran_out_of_memory(const std::error_code& failure) noexcept;
/// The answer about a file for the exception that is being handled.
[[nodiscard]] folder_failure caught_failure(const folder_file& file) noexcept;

/// Runs the work on one file and turns everything that it throws into an answer about that file.
template <typename Work> auto folder_guarded(const folder_file& file, const Work& work) noexcept -> decltype(work()) {
    try {
        return work();
    } catch (...) {
        return caught_failure(file);
    }
}

} // namespace khaoz::worlddata::map
