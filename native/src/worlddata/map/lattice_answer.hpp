#pragma once

#include "answer_errors.hpp"
#include "ground_lattice.hpp"
#include "refusal_error.hpp"

namespace khaoz::worlddata::map {

template <typename T, typename Failure> T lattice_value(lattice_result<T> result, Failure fail) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    if (const auto* status = std::get_if<exact_status>(&result))
        fail(*status);
    if (auto* value = std::get_if<T>(&result))
        return std::move(*value);
    reject(refusal(refusal_reason::geometry_not_representable));
}

template <typename T> T lattice_value(lattice_result<T> result) {
    return lattice_value(std::move(result), [](exact_status status) { require(status); });
}

} // namespace khaoz::worlddata::map
