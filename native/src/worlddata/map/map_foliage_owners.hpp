#pragma once

#include "refusal_findings.hpp"

#include <optional>

namespace khaoz::worlddata::map {

class effective_product;
namespace foliage {
class block;
}

/// Checks each foliage binding and owner against the completed effective content in authoring order.
[[nodiscard]] std::optional<findings_refusal> effective_foliage_findings(const foliage::block& foliage,
                                                                         const effective_product& product);

} // namespace khaoz::worlddata::map
