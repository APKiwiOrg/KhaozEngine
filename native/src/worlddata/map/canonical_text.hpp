#pragma once

#include <algorithm>
#include <cstddef>
#include <iterator>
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

/// More members than any type of a map has.
inline constexpr std::size_t canonical_member_limit = 64;

/// The members of one object in a line whose canonical form is already checked. An object with more members than the
/// limit is refused, because one of them has to be unknown.
class canonical_object {
  public:
    canonical_object() = default;
    explicit canonical_object(std::string_view text);

    /// Nothing where the line leaves the member out.
    [[nodiscard]] std::optional<std::string_view> find(std::string_view name) const noexcept;
    /// A member that an earlier check has found to be there.
    [[nodiscard]] std::string_view at(std::string_view name) const;
    [[nodiscard]] bool is_true(std::string_view name) const noexcept { return find(name) == "true"; }
    [[nodiscard]] std::span<const canonical_member> members() const& noexcept { return members_; }
    std::span<const canonical_member> members() const&& = delete;
    [[nodiscard]] std::size_t retained_bytes() const noexcept { return members_.capacity() * sizeof(canonical_member); }

  private:
    std::vector<canonical_member> members_;
};

[[nodiscard]] inline bool names_contain(std::span<const std::string_view> names, std::string_view name) noexcept {
    return std::ranges::find(names, name) != names.end();
}

/// Steps through the members of one object in the order of the line, and takes no memory for them.
class canonical_walk {
  public:
    explicit canonical_walk(std::string_view text);

    /// The value of the next member when it has this name. Another member stays the next one.
    [[nodiscard]] std::optional<std::string_view> maybe(std::string_view name);
    [[nodiscard]] bool done() const noexcept { return !next_; }

  private:
    void step();

    std::string_view rest_;
    std::optional<canonical_member> next_;
};

/// Steps through the exact bytes of the elements of a canonical list, and takes no memory for them.
class canonical_elements {
  public:
    class iterator {
      public:
        explicit iterator(std::string_view list) : list_(list) { find_end(); }

        [[nodiscard]] std::string_view operator*() const { return list_.substr(at_, end_ - at_); }
        iterator& operator++() {
            at_ = end_ + 1;
            find_end();
            return *this;
        }
        [[nodiscard]] bool operator==(std::default_sentinel_t) const noexcept { return at_ + 1 >= list_.size(); }

      private:
        void find_end();

        std::string_view list_;
        std::size_t at_ = 1;
        std::size_t end_ = 1;
    };

    explicit canonical_elements(std::string_view list) : list_(list) {}
    [[nodiscard]] iterator begin() const { return iterator(list_); }
    [[nodiscard]] static std::default_sentinel_t end() noexcept { return std::default_sentinel; }

  private:
    std::string_view list_;
};

/// The exact bytes of each element of a canonical list. A caller that has counted them gives the room.
[[nodiscard]] std::vector<std::string_view> canonical_items(std::string_view text, std::size_t room = 0);
/// Fills the cells with the first elements of a canonical list and gives the number of all.
std::size_t canonical_cells(std::string_view text, std::span<std::string_view> cells);
/// The bytes between the quotes of a canonical text, escapes included. Two equal texts have equal bytes.
[[nodiscard]] std::string_view canonical_inside(std::string_view quoted);
[[nodiscard]] std::string canonical_decoded(std::string_view quoted);
/// What a canonical text says, in UTF-16.
[[nodiscard]] std::u16string canonical_units(std::string_view quoted);
/// The order of two canonical texts by the UTF-16 units of what they say, as StringComparer.Ordinal has it.
[[nodiscard]] int canonical_order(std::string_view a, std::string_view b);
/// The one line form of an indented canonical value.
[[nodiscard]] std::string canonical_line(std::string_view indented);

} // namespace khaoz::worlddata::map
