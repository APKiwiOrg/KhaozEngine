#pragma once

#include "map_text.hpp"
#include "membership_demands.hpp"
#include "space_refusal.hpp"

#include <functional>
#include <map>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_relation_failure {
    space_refusal finding;
    std::string detail;
    bool narrow_aperture = false;
};

struct water_aperture {
    record_ref record;
    record_ref from;
    record_ref to;
    std::optional<record_ref> link;
};

struct water_aperture_bottom {
    exact_value height;
    std::vector<record_ref> provenance;
};

using water_aperture_result = std::variant<water_aperture_bottom, water_relation_failure>;
using water_aperture_reader = std::function<water_aperture_result(const water_aperture&)>;

struct water_connectivity_result {
    bool connected = false;
    std::vector<water_relation_failure> invalid;
    std::optional<water_relation_failure> unknown;
    std::vector<patch_key_view> patches;
    std::vector<record_ref> relations;
};

/// Holds one immutable selection of relations and remembers aperture facts on first use.
class water_connectivity {
  public:
    explicit water_connectivity(const map_effective_view& view);
    water_connectivity(const water_connectivity&) = delete;
    water_connectivity& operator=(const water_connectivity&) = delete;
    [[nodiscard]] water_connectivity_result join(std::string_view body, exact_value level,
                                                 std::span<const std::string_view> covered,
                                                 const water_aperture_reader& aperture);

  private:
    using endpoint = std::variant<record_ref, water_relation_failure>;

    struct edge {
        record_ref record;
        std::optional<record_ref> link;
        record_ref from;
        record_ref to;
        const endpoint* a;
        const endpoint* b;
        std::optional<water_aperture_result> facts;
    };

    [[nodiscard]] const endpoint& resolve(const map_effective_view& view, record_ref endpoint);
    void add(const map_effective_view& view, record_ref aperture, record_ref from, record_ref to,
             std::optional<record_ref> link);

    std::map<record_ref, endpoint, record_reference_less> endpoints_;
    std::map<std::string_view, std::vector<std::size_t>, ordinal_less> by_owner_;
    std::vector<std::size_t> unresolved_;
    std::vector<edge> edges_;
};

} // namespace khaoz::worlddata::map
