#include "root_block.hpp"

#include "string_enum.hpp"

#include <array>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array<enum_name, 2> names{{{"LegacyXzCallbackV1", 1}, {"AuthoredBindingsV2", 2}}};
constexpr enum_type support_recipe{names, std::numeric_limits<std::int32_t>::min(),
                                   std::numeric_limits<std::int32_t>::max()};

class support_recipe_block final : public root_block {
  public:
    explicit support_recipe_block(std::int64_t value) noexcept : value_(value) {}

    void write(form_writer& out) const override { write_string_enum(out, value_, support_recipe); }

  private:
    std::int64_t value_;
};

} // namespace

std::unique_ptr<const root_block> read_support_recipe(const json_value& value) {
    const auto read = read_string_enum(value, support_recipe);
    if (!read)
        surface_detail::reject_surface(refusal(refusal_reason::schema_malformed).field_path("$.supportRecipe"));
    return std::make_unique<support_recipe_block>(*read);
}

} // namespace khaoz::worlddata::map
