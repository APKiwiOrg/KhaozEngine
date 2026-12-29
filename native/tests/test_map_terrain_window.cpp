#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_mesh_trace.hpp"
#include "worlddata/map/terrain_window.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <memory_resource>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;
using map_terrain_mesh_trace::mesh_digest;

template <typename T> T accepted(std::variant<T, refusal> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        FAIL(static_cast<unsigned>(error->reason) << " " << error->operation().view());
    return std::get<T>(std::move(result));
}

surface_patch make_patch(std::int64_t slot, int x, std::string_view heights, std::string_view cells,
                         std::string_view id = "ground") {
    const patch_key_view key{id, slot, 0};
    std::ostringstream bytes;
    bytes << R"({"key":{"surfaceId":")" << id << R"(","slotX":")" << slot << R"(","slotZ":"0"},"cellMinX":)" << x
          << R"(,"cellMinZ":0,"width":1,"depth":1,"heights":")" << heights << R"(","cells":")" << cells
          << R"(","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
    auto result = decode_surface_patch(bytes.str(), key);
    REQUIRE(std::holds_alternative<surface_patch>(result));
    return std::get<surface_patch>(std::move(result));
}

class window_fixture {
  public:
    explicit window_fixture(int kind)
        : first_(make_patch(0, 63, kind == 3 ? "lgAAAH0AAACWAAAAfQAAAA==" : flat, feather)),
          second_(make_patch(1, 0, flat, kind == 2 ? "DAAAAAAAAAE=" : feather)),
          third_(make_patch(3, 0, flat, "CgAAAAAAAAE=")),
          reads_{{first_.data().key, surface_patch_status::present, &first_, kind == 3 ? "slope" : "left"},
                 {second_.data().key, surface_patch_status::present, &second_, kind == 2 ? "hard" : "right"},
                 {third_.data().key, surface_patch_status::present, &third_, "far"}} {
        if (kind != 1)
            reads_.pop_back();
        surfaces_.push_back({{"ground", imported_metre_centimetre}, {}, {}});
        if (kind == 5) {
            paint_.reserve(3);
            add_paint("paint-a", 2, "DAAAAAAAAAE=");
            add_paint("paint-low", 0, "CgAAAAAAAAE=");
            add_paint("paint-z", 2, "CwAAAAAAAAE=");
        }
    }

    [[nodiscard]] map_effective_view view(std::string_view closure = {}) const noexcept {
        map_effective_view view{};
        view.surfaces = surfaces_;
        view.reads = reads_;
        view.witness.complete = true;
        view.scope_digest = closure;
        return view;
    }

  private:
    static constexpr auto flat = "fQAAAH0AAAB9AAAAfQAAAA==";
    static constexpr auto feather = "CgALAAAAEAE=";
    void add_paint(std::string_view id, std::int32_t priority, std::string_view cells) {
        auto& patch = paint_.emplace_back(make_patch(0, 63, flat, cells, id));
        const auto role = static_cast<std::uint8_t>(surface_role::paint_override);
        surfaces_.push_back({{id, imported_metre_centimetre, role, 0, priority}, {}, {}, "ground"});
        reads_.push_back({patch.data().key, surface_patch_status::present, &patch, id});
    }
    surface_patch first_;
    surface_patch second_;
    surface_patch third_;
    std::vector<space_patch_read> reads_;
    std::vector<effective_surface> surfaces_;
    std::vector<surface_patch> paint_;
};

std::string describe(const terrain_window_mesh& window) {
    std::ostringstream out;
    bool next = false;
    for (const auto& part : window.parts) {
        if (next)
            out << ';';
        next = true;
        const auto patch = part.sheet.patch;
        REQUIRE(patch.has_value());
        out << "patch/" << patch->slot_x << '/' << patch->slot_z << "/set/0:" << part.face_count << ':';
        out << mesh_digest(std::span{window.mesh.vertices}.subspan(part.vertex_first, part.vertex_count),
                           std::span{window.mesh.indices}.subspan(part.vertex_first, part.vertex_count),
                           std::span{window.mesh.triangles}.subspan(part.face_first, part.face_count));
        out << ':';
        for (double bound : part.bounds)
            out << std::hex << std::setw(16) << std::setfill('0') << std::bit_cast<std::uint64_t>(bound);
        out << std::dec;
    }
    return out.str();
}

std::size_t first_palette_refusal(const terrain_window_input& window, std::size_t maximum) {
    std::size_t cursor = 0;
    for (std::size_t face = 0; face < window.canonical.rows.size(); ++face) {
        std::array<bool, 65536> seen{};
        std::size_t layers = 0;
        const auto add = [&](auto id) {
            if (id != 0 && !seen[id]) {
                seen[id] = true;
                ++layers;
            }
        };
        while (cursor < window.coverage.size() && window.coverage[cursor].canonical == face) {
            const auto coverage = window.coverage[cursor++].partition.material;
            add(terrain_base_material(coverage));
            if (terrain_needs_feather(coverage))
                add(coverage.overlay);
        }
        if (layers > maximum)
            return face;
    }
    return window.canonical.rows.size();
}

} // namespace

TEST_CASE("terrain windows match managed partitions, palette preflight and submitted parts" *
          doctest::test_suite("map_terrain_window")) {
    std::ifstream fixture("fixtures/map/terrain-window.tsv");
    REQUIRE(fixture.good());
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        CAPTURE(line);
        const auto row = columns<8>(line, '\t');
        int kind = 0;
        REQUIRE(parse_integer(row[0], kind));
        const window_fixture data(kind);
        const auto view = data.view();
        terrain_allowance limits{};
        if (row[2] == "OK")
            REQUIRE(parse_integer(row[6], limits.bytes));
        const auto input = accepted(prepare_terrain_window(view, {}, limits));
        if (row[2] == "CapacityExceeded") {
            CHECK(first_palette_refusal(input, 1) == 0);
        } else {
            REQUIRE(row[2] == "OK");
            CHECK(std::to_string(input.canonical.rows.size()) == row[3]);
            CHECK(std::to_string(input.coverage.size()) == row[4]);
            const auto output = accepted(mesh_terrain_window(input, limits));
            CHECK(std::to_string(output.prepared_faces) == row[5]);
            CHECK(output.peak_bytes <= limits.bytes);
            CHECK(describe(output) == row[7]);
        }
    }
    CHECK(count == 12);
}

TEST_CASE("terrain stamps reuse an overlapping part and reflect dependent edits" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture original(0), larger(1), updated_neighbour(2), updated_local(3);
    const auto prepare = [](auto view) {
        const auto input = accepted(prepare_terrain_window(view, {}, {}));
        return accepted(mesh_terrain_window(input, {}));
    };
    const auto first = prepare(original.view("generation-A"));
    const auto full = prepare(larger.view("generation-B"));
    const auto nearby = prepare(updated_neighbour.view());
    const auto edited = prepare(updated_local.view());
    REQUIRE(first.parts.size() == 2);
    REQUIRE(full.parts.size() == 3);
    REQUIRE(nearby.parts.size() == 2);
    REQUIRE(edited.parts.size() == 2);
    for (std::size_t i = 0; i < first.parts.size(); ++i) {
        CHECK(first.parts[i].content_stamp == full.parts[i].content_stamp);
        CHECK(first.parts[i].dependency_stamp == full.parts[i].dependency_stamp);
    }
    CHECK(first.parts[0].content_stamp != nearby.parts[0].content_stamp);
    CHECK(first.parts[0].dependency_stamp != nearby.parts[0].dependency_stamp);
    CHECK(first.parts[0].content_stamp != edited.parts[0].content_stamp);
    CHECK(first.parts[0].dependency_stamp != edited.parts[0].dependency_stamp);
}
