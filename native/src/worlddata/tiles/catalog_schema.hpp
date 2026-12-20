#pragma once

#include "../common/base64.hpp"
#include "manifest_input.hpp"

#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::tiles {

struct source_name {
    std::string_view value;
};

struct schema_finding {
    std::string instance_location;
    std::string keyword;
    std::optional<std::string> property_name;
};

struct schema_report {
    refusal_detail refusal;
    std::vector<std::string> fields;
    std::vector<schema_finding> findings;
};

[[nodiscard]] khaoz_status validate_catalog_schema(const fp::FpScope& scope, byte_span bytes, const source_name& source,
                                                   schema_report& result);

} // namespace khaoz::worlddata::tiles
