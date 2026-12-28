#pragma once

#include "building_records.hpp"
#include "prefab_input.hpp"

#include <memory>
#include <string>
#include <variant>

namespace khaoz::worlddata::map {

struct payload_source {
    std::string_view bytes;
    std::string_view resource_id;
};

struct opaque_payload {};
enum class payload_claim : std::uint8_t { require, detect };
enum class payload_form : std::uint8_t { retain, omit };

inline constexpr std::string_view payload_schema_member = "resourceSchema";
inline constexpr std::string_view light_schema = "kemap/light-resource";
inline constexpr std::string_view support_schema = "kemap/support-resource";

template <typename Record> class payload_file {
  public:
    [[nodiscard]] const Record& data() const noexcept { return data_; }
    [[nodiscard]] std::string_view canonical() const noexcept { return canonical_; }

  private:
    friend struct payload_reading;
    prefab_wire::texts strings_;
    Record data_{};
    std::string canonical_;
};

template <typename Record>
using payload_result = std::variant<std::unique_ptr<const payload_file<Record>>, opaque_payload, refusal>;

/// Looks only at the leading property name, even if the remainder is invalid JSON.
[[nodiscard]] bool carries_typed_payload(std::string_view bytes) noexcept;
[[nodiscard]] payload_result<prefab_light> read_light_payload(payload_source source,
                                                              payload_claim claim = payload_claim::require,
                                                              const prefab_wire::limits& limits = {},
                                                              payload_form form = payload_form::retain) noexcept;

} // namespace khaoz::worlddata::map
