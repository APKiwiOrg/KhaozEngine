#pragma once

#include "folder_answers.hpp"
#include "folder_budget.hpp"

#include "../json/token_reader.hpp"

#include <cstddef>
#include <cstdint>
#include <exception>
#include <optional>
#include <string_view>
#include <system_error>
#include <utility>

namespace khaoz::worlddata::map {

/// Carries an answer out of the reading of one file.
struct folder_refused final : std::exception {
    explicit folder_refused(folder_failure answer) noexcept : detail(std::move(answer)) {}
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

/// A row of a piece, which stands on every second line behind the head.
struct row_place {
    folder_file file;
    std::size_t row;

    [[nodiscard]] std::uint64_t line() const noexcept { return 3 + 2 * std::uint64_t{row}; }
};

[[noreturn]] void refuse_row(const row_place& place, folder_fault fault,
                             std::optional<std::int64_t> number = std::nullopt);
/// Refuses a row that names something which does not exist.
[[noreturn]] void refuse_missing(const row_place& place, failure_names names);
/// Throws the answer about a row for the exception that is being handled.
[[noreturn]] void refuse_caught(const row_place& place);

/// The same for the row of an object or of a building, and it names the model that the row wants in vain. A name that
/// is too long for a refusal stays out.
[[noreturn]] void refuse_caught(const row_place& place, std::string_view list, std::string_view row);

/// Runs the work on one row, so that every answer about its content names the row.
template <typename Work> decltype(auto) at_row(const row_place& place, const Work& work) {
    try {
        return work();
    } catch (...) {
        refuse_caught(place);
    }
}

/// The same for work that takes the models of an object or of a building.
template <typename Work>
decltype(auto) with_models(const row_place& place, std::string_view list, std::string_view row, const Work& work) {
    try {
        return work();
    } catch (...) {
        refuse_caught(place, list, row);
    }
}

} // namespace khaoz::worlddata::map
