#pragma once

#include <algorithm>
#include <cstddef>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// The name of a member without its quotes, and its value as the exact bytes of the line.
struct canonical_member {
    std::string_view name;
    std::string_view value;
};

/// The members of one object in a line whose canonical form is already checked.
class canonical_object {
  public:
    explicit canonical_object(std::string_view text);

    /// Nothing where the line leaves the member out.
    [[nodiscard]] std::optional<std::string_view> find(std::string_view name) const noexcept;
    /// A member that an earlier check has found to be there.
    [[nodiscard]] std::string_view at(std::string_view name) const;
    [[nodiscard]] bool is_true(std::string_view name) const noexcept { return find(name) == "true"; }
    [[nodiscard]] std::span<const canonical_member> members() const& noexcept { return members_; }
    std::span<const canonical_member> members() const&& = delete;

  private:
    std::vector<canonical_member> members_;
};

[[nodiscard]] inline bool names_contain(std::span<const std::string_view> names, std::string_view name) noexcept {
    return std::ranges::find(names, name) != names.end();
}

/// The exact bytes of each element of a canonical list.
[[nodiscard]] std::vector<std::string_view> canonical_items(std::string_view text);
/// The bytes between the quotes of a canonical text, escapes included. Two equal texts have equal bytes.
[[nodiscard]] std::string_view canonical_inside(std::string_view quoted);
[[nodiscard]] std::string canonical_decoded(std::string_view quoted);
/// The one line form of an indented canonical value.
[[nodiscard]] std::string canonical_line(std::string_view indented);

} // namespace khaoz::worlddata::map
