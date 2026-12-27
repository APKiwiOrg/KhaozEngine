#pragma once

#include "limits.hpp"
#include "refusal.hpp"
#include "worlddata/json/json_reader.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <optional>
#include <span>
#include <string>
#include <string_view>

// One typed value of the JSON text. Each refuses at the entry that holds it, and no value is converted to another type.
namespace khaoz::render::gltf {

using json_node = khaoz::worlddata::json::node;
using khaoz::worlddata::json::value_kind;

// The member of an object with this name. The reader has already refused a name that stands twice.
[[nodiscard]] std::optional<json_node> member(json_node object, std::string_view name);
// The same for a member the entry cannot do without, naming the kind it should have held.
[[nodiscard]] json_node required_member(json_node object, std::string_view name, value_kind expected, subject at);

void require_object(json_node value, subject at);
// Calls for each element of an array, which the format does not allow to be empty.
void for_each_entry(json_node array, subject at, const std::function<void(std::uint32_t, json_node)>& visit);

// Digits alone, without sign, fraction or exponent, up to 4294967295.
[[nodiscard]] std::uint32_t to_u32(json_node value, subject at);
[[nodiscard]] bool to_bool(json_node value, subject at);
[[nodiscard]] std::string_view to_text(json_node value, subject at);
// A name or another string that is kept, at most limits::string_bytes long.
[[nodiscard]] std::string to_label(json_node value, subject at);

// Numbers are parsed once from their text, and only finite values pass.
class number_reader {
  public:
    explicit number_reader(const khaoz::fp::FpScope& fp) noexcept : fp_(fp) {}

    [[nodiscard]] float to_float(json_node value, subject at) const;
    [[nodiscard]] double to_double(json_node value, subject at) const;
    // For the values the loader of today reads as double and narrows, which rounds twice.
    [[nodiscard]] float to_narrowed(json_node value, subject at) const;
    // The same for a double already parsed.
    [[nodiscard]] static float narrow(double value, subject at);
    void to_floats(json_node array, std::span<float> into, subject at) const;

  private:
    const khaoz::fp::FpScope& fp_;
};

} // namespace khaoz::render::gltf
