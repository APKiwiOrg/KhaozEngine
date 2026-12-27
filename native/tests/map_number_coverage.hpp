#pragma once

#include <array>
#include <set>
#include <string>
#include <string_view>
#include <utility>

namespace map_number_tests {

inline std::set<std::pair<std::string, std::string>> required_groups() {
    using namespace std::string_view_literals;
    constexpr std::array operations{
        "make"sv,           "add"sv,          "subtract"sv,       "multiply"sv, "divide"sv,        "compare"sv,
        "negate"sv,         "floor"sv,        "ceiling"sv,        "single"sv,   "coord-single"sv,  "coord-add"sv,
        "coord-subtract"sv, "coord-divide"sv, "coord-rational"sv, "world"sv,    "to-single"sv,     "to-double"sv,
        "point"sv,          "xz-order"sv,     "portable"sv,       "sign"sv,     "try-value"sv,     "value-double"sv,
        "orientation"sv,    "edge"sv,         "plane"sv,          "wide-add"sv, "wide-multiply"sv, "wide-inspect"sv,
    };
    constexpr std::array classes{"lattice"sv, "binary32"sv, "grid"sv, "full"sv, "borders"sv};
    std::set<std::pair<std::string, std::string>> result{
        {"wide-capacity", "borders"},
        {"single", "raw-bits"},
        {"coord-single", "raw-bits"},
    };
    for (auto op : operations)
        for (auto kind : classes)
            result.emplace(op, kind);
    return result;
}

inline bool must_overflow(std::string_view op, std::string_view kind) {
    const bool full_or_border = kind == "full" || kind == "borders";
    const bool derived_wide = full_or_border || kind == "binary32";
    if (op == "make" || op == "try-value")
        return true;
    if (op == "add" || op == "subtract" || op == "divide" || op == "coord-add" || op == "coord-subtract" ||
        op == "coord-divide")
        return derived_wide;
    if (op == "multiply" || op == "coord-rational")
        return derived_wide || kind == "grid";
    if (op == "world")
        return full_or_border;
    if (op == "single" || op == "coord-single")
        return kind == "borders" || kind == "raw-bits";
    return op == "negate" && kind == "borders";
}

} // namespace map_number_tests
