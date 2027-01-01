#pragma once

#include "folder_paint_reach.hpp"

#include "folder_digests.hpp"
#include "normal_form.hpp"
#include "resource_transforms.hpp"

#include <cstdint>
#include <functional>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

/// Where the record of a room finds what stands in other squares. The keys are exact bytes of rows.
struct thing_sources {
    /// The transform of a moved floor, or nothing for a floor that nothing moves.
    std::function<std::optional<std::string_view>(std::string_view floor)> floor_transform;
    /// The digest of a chain by its reference with id and anchor. Many strips can name one chain, so keep it.
    std::function<std::string(std::string_view reference)> chain;
};

/// What a building or the model of an object follows outside of itself.
struct outside_things {
    /// Each floor under the points of its records and of these chains that a pose has moved, with this pose.
    std::vector<std::pair<std::string_view, effective_transform>> floors;
    /// The digests of the chains that its strips and portals name, in the ordinal order of their names.
    std::vector<std::string> chains;
    std::vector<paint_dependency> paint{};
};

/// The digests of the things of one square, which another square keeps when they reach into it.
class thing_digests {
  public:
    /// The rows outlive the object.
    thing_digests(const fp::FpScope& scope, const square_rows& square);

    [[nodiscard]] std::string placement(std::string_view row, const outside_things& outside = {}) const;
    [[nodiscard]] std::string instance(std::string_view row, const outside_things& outside = {}) const;
    [[nodiscard]] std::string light(std::string_view row) const;
    [[nodiscard]] std::string water(std::string_view row) const;
    [[nodiscard]] std::string patch(std::string_view row, const std::optional<paint_dependency>& paint = {}) const;
    [[nodiscard]] std::string record(std::string_view row, const thing_sources& sources) const;
    /// The pose of an owner of this square, both names as the exact bytes of a row.
    [[nodiscard]] std::optional<std::string_view> transform(std::string_view kind, std::string_view id) const;

  private:
    void write_transform(form_writer& out, std::string_view kind, std::string_view id) const;

    const fp::FpScope& scope_;
    std::map<std::pair<std::string_view, std::string_view>, std::string_view> transforms_;
    std::multimap<std::string_view, canonical_object> supports_;
    std::map<std::string_view, std::string_view> floors_;
};

/// One thing of another square that reaches into this one, its texts as the exact bytes of its page row.
struct reach_row {
    std::string_view kind;
    std::string_view id;
    std::string_view anchor;
    square_place owner;
    std::string_view digest;
};

/// Nothing when only lights reach in, because no path depends on them.
[[nodiscard]] std::optional<std::string> reach_digest(const fp::FpScope& scope, std::span<const reach_row> rows);

} // namespace khaoz::worlddata::map
