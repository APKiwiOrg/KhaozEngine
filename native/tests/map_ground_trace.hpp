#pragma once

#include "worlddata/map/ground_query.hpp"

#include <array>
#include <concepts>
#include <map>
#include <optional>
#include <string>
#include <vector>

namespace map_ground_tests {

namespace map = khaoz::worlddata::map;

/// The generator of the managed driver, operand by operand.
class random_source {
  public:
    random_source(std::uint64_t seed, int index) noexcept;
    std::uint64_t next() noexcept;
    int below(int count) noexcept { return static_cast<int>(next() % static_cast<std::uint64_t>(count)); }
    bool chance(int of) noexcept { return below(of) == 0; }

  private:
    std::uint64_t state_;
};

enum class theme : std::uint8_t { mixed, legacy, divided, sizes, large, far_away, heights, masks, refusals };

/// The surface and the request of one case, beside the payload of its patch.
struct ground_input {
    std::string id = "ground";
    int cell_top = 1, cell_bottom = 1, height_top = 1, height_bottom = 100;
    int rows = 0, datum = 0, role = 0, policy = 0, priority = 0;
    std::int64_t slot_x = 0, slot_z = 0;
    map::cell_mask mask = map::cell_mask::all();
    std::uint32_t max_faces = map::max_faces_per_patch;
    bool logical = false;

    [[nodiscard]] map::ground_surface surface() const noexcept;
};

struct edge_input {
    int x, z, edge, segments;
};

struct ground_case {
    ground_input input;
    int min_x = 0, min_z = 0, width = 1, depth = 1;
    std::vector<std::int32_t> heights;
    std::vector<std::uint8_t> cells;
    std::vector<std::uint64_t> presence;
    std::vector<edge_input> edges;

    [[nodiscard]] std::string wire() const;
};

[[nodiscard]] ground_case make_case(theme of, int index);

/// Little endian result words, as the managed driver writes them.
class words {
  public:
    void add(std::integral auto value) { word(static_cast<std::uint64_t>(value)); }
    void add(map::exact_value value) {
        add(value.numerator());
        add(value.denominator());
    }
    void add(float value);
    void add(map::float3 value) {
        add(value.x);
        add(value.y);
        add(value.z);
    }
    void add(const map::fallback_cell& cell);
    void text(std::string_view value);
    void clear() noexcept { bytes_.clear(); }
    [[nodiscard]] std::string digest() const;

  private:
    void word(std::uint64_t bits);

    std::vector<std::byte> bytes_;
};

/// The digests of one group and the count of its kinds: refusal numbers, or places for points.
class group {
  public:
    void add(const std::string& digest, std::optional<map::refusal_reason> refused = std::nullopt);
    void tally(int kind) { ++kinds_[kind]; }
    [[nodiscard]] int count() const noexcept { return count_; }
    [[nodiscard]] std::string row(std::string_view name, long long items) const;

  private:
    std::string digests_;
    std::map<int, int> kinds_;
    int count_ = 0;
};

[[nodiscard]] std::string hex(std::string_view bytes);
[[nodiscard]] std::string refused(const map::refusal& error);

/// A decoded patch with the shape or the refusal that its surface and request give.
struct compiled_case {
    ground_input input;
    map::surface_patch patch;
    map::ground_shape_result result;

    [[nodiscard]] const map::ground_shape* shape() const noexcept { return std::get_if<map::ground_shape>(&result); }
    [[nodiscard]] const map::refusal* error() const noexcept { return std::get_if<map::refusal>(&result); }
};

[[nodiscard]] compiled_case compile_case(const ground_input& input, std::string_view wire);
/// Writes the shape and the counts that go with it. Returns the number of faces.
std::size_t write_shape(const compiled_case& of, words& into);
[[nodiscard]] std::string evaluate(const compiled_case& of, words& into);
[[nodiscard]] std::string shared_vertex();

/// Writes the answers of seeded points against one shape and tallies their places. Returns how many had a place.
long long run_points(const compiled_case& of, int count, random_source random, words& into, group& places);

[[nodiscard]] std::string frames_row(int count, words& into);
[[nodiscard]] std::string legacy_row(int count, words& into);
[[nodiscard]] std::string tables_row(int count, words& into);

} // namespace map_ground_tests
