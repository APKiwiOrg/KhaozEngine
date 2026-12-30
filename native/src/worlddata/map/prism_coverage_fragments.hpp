#pragma once

#include "prism_coverage_geometry.hpp"
#include "prism_coverage_workspace.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <vector>

namespace khaoz::worlddata::map::prism_coverage {

struct fragment_counts {
    std::size_t& steps;
    std::size_t& peak;
};

class uncovered {
  public:
    uncovered(polygon_view source, bounds extent, workspace& memory, fragment_counts counts);
    void subtract(polygon_view parent, const bounds& extent);

    [[nodiscard]] bool any() const noexcept;

  private:
    struct fragment_storage {
        workspace::charge admitted;
        std::vector<std::uint64_t> limbs;
        std::vector<wide_xz> vertices;

        fragment_storage(workspace::charge ownership, polygon_view source, std::size_t count);
    };
    struct fragment {
        polygon_view points;
        bounds extent;
        std::unique_ptr<fragment_storage> storage;
    };
    struct fragment_batch {
        static constexpr std::size_t row_bytes = sizeof(bounds) + sizeof(polygon_view) + sizeof(void*);
        workspace::charge admitted;
        std::vector<fragment> rows;
        std::size_t slots;

        fragment_batch(workspace& memory, std::size_t count);
        void append(fragment row);
    };

    void cut(const fragment& remaining, polygon_view parent, fragment_batch& next);
    [[nodiscard]] fragment own(polygon_view source, arithmetic& math);

    workspace& memory_;
    std::size_t& steps_;
    std::size_t& peak_;
    fragment initial_;
    std::optional<fragment_batch> batch_;
};

} // namespace khaoz::worlddata::map::prism_coverage
