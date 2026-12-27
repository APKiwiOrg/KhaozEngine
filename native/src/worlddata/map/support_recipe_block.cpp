#include "map_root.hpp"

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

    [[nodiscard]] std::int64_t value() const noexcept { return value_; }
    void write(form_writer& out) const override { write_string_enum(out, value_, support_recipe); }

  private:
    std::int64_t value_;
};

} // namespace

std::unique_ptr<const root_block> read_support_recipe(const json_value& value, std::string_view path) {
    const auto read = read_string_enum(value, support_recipe);
    if (!read)
        reject(refusal(refusal_reason::schema_malformed).field_path(path));
    return std::make_unique<support_recipe_block>(*read);
}

std::optional<std::int64_t> map_root::support_recipe() const noexcept {
    const auto found = blocks_.find("supportRecipe");
    if (found == blocks_.end())
        return std::nullopt;
    return static_cast<const support_recipe_block&>(*found->second).value();
}

} // namespace khaoz::worlddata::map
