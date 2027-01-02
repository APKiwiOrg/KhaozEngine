#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "map_terrain_mesh_trace.hpp"
#include "worlddata/json/json_writer.hpp"
#include "worlddata/map/terrain_byte_sizes.hpp"
#include "worlddata/map/terrain_window.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <iterator>
#include <memory_resource>
#include <ostream>
#include <set>
#include <sstream>
#include <string>
#include <string_view>
#include <type_traits>
#include <utility>
#include <variant>
#include <vector>

namespace {
using namespace map_prefab_inventory_trace;
static_assert(!std::is_copy_constructible_v<terrain_canonical>);
static_assert(!std::is_copy_assignable_v<terrain_canonical>);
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
        if (kind >= 6) {
            reads_.clear();
            patches_.reserve(32);
            reads_.reserve(32);
            for (int slot = 0; slot < 32; ++slot) {
                const auto cells = kind == 7 && slot == 31 ? "CgAAAAAAAAE=" : "AAAAAAAAAAE=";
                const auto& patch = patches_.emplace_back(make_patch(slot, 0, flat, cells));
                reads_.push_back({patch.data().key, surface_patch_status::present, &patch, {}});
            }
        }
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
    std::vector<surface_patch> patches_;
};

std::string describe(const terrain_window_mesh& window) {
    std::ostringstream out;
    bool next = false;
    for (const auto& part : window.parts) {
        if (next)
            out << ';';
        next = true;
        if (!part.sheet.patch) {
            FAIL("the window fixture emits only patch parts");
            return {};
        }
        const auto& patch = *part.sheet.patch;
        out << "patch/" << patch.slot_x << '/' << patch.slot_z << "/set/0:" << part.face_count << ':';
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

std::string upload_digests(const terrain_window_mesh& window, std::string_view closure) {
    using khaoz::worlddata::json::writer;
    std::ostringstream hex;
    bool after_first = false;
    for (const auto& part : window.parts) {
        if (after_first)
            hex << ';';
        after_first = true;
        const auto triangles = std::span(window.mesh.triangles).subspan(part.face_first, part.face_count);
        const auto vertices = std::span(window.mesh.vertices).subspan(part.vertex_first, part.vertex_count);
        const auto indices = std::span(window.mesh.indices).subspan(part.vertex_first, part.vertex_count);
        std::set<std::uint16_t> ids;
        for (const auto& row : triangles) {
            ids.insert(row.underlay);
            if (row.overlay != 0)
                ids.insert(row.overlay);
        }
        const auto slot = [&](std::uint16_t id) {
            return static_cast<float>(std::distance(ids.begin(), ids.find(id)));
        };
        const auto encoded = writer::write({.indented = true}, [&](writer& out) {
            out.begin_array();
            out.value("kemap/native-terrain/1");
            out.value(closure);
            out.value(part.anchor.x);
            out.value(part.anchor.y);
            out.value(part.anchor.z);
            for (const auto layer : ids) {
                out.value(static_cast<std::uint32_t>(layer));
                out.value("mat-" + std::to_string(layer - 10));
            }
            for (std::size_t i = 0; i < vertices.size(); ++i) {
                const auto& vertex = vertices[i];
                const auto& row = triangles[i / 3];
                const auto underlay = slot(row.underlay);
                const auto overlay = row.overlay == 0 ? 0.0F : slot(row.overlay) + 1.0F;
                const auto position = vertex.position, normal = vertex.normal;
                for (const auto component :
                     {position.x, position.y, position.z, normal.x, normal.y, normal.z, 1.0F - vertex.blend, 0.0F, 0.0F,
                      0.0F, underlay, underlay, underlay, underlay, 1.0F, overlay})
                    out.value(std::bit_cast<std::int32_t>(component));
            }
            for (const auto index : indices)
                out.value(index);
            for (const auto& row : triangles) {
                const auto& key = row.face;
                out.value(key.owner);
                if (const auto patch = key.patch) {
                    out.value(patch->surface_id);
                    out.value(patch->slot_x);
                    out.value(patch->slot_z);
                } else {
                    out.value(nullptr);
                }
                out.value(key.primitive);
                out.value(static_cast<std::uint32_t>(key.parent));
                out.value(static_cast<std::uint32_t>(key.child));
                out.value(static_cast<std::uint32_t>(key.side));
            }
            out.end_array();
        });
        for (const auto byte : khaoz::worlddata::sha256(std::as_bytes(std::span(encoded))))
            hex << std::hex << std::setw(2) << std::setfill('0') << std::to_integer<unsigned>(byte);
    }
    return hex.str();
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
    for (std::string line; std::getline(fixture, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        CAPTURE(line);
        const auto row = columns<10>(line, '\t');
        if (row[0] == "optional")
            continue;
        ++count;
        int kind = 0;
        REQUIRE(parse_integer(row[0], kind));
        const window_fixture data(kind);
        const auto view = data.view();
        std::uint64_t managed_peak = 64ULL * 1024 * 1024;
        if (row[2] == "OK")
            REQUIRE(parse_integer(row[6], managed_peak));
        const auto scene = map_terrain_trace::admission({.bytes = managed_peak});
        const auto input = accepted(prepare_terrain_window(view, {}, scene));
        if (row[2] == "CapacityExceeded") {
            CHECK(first_palette_refusal(input, 1) == 0);
        } else {
            REQUIRE(row[2] == "OK");
            CHECK(std::to_string(input.canonical.rows.size()) == row[3]);
            CHECK(std::to_string(input.coverage.size()) == row[4]);
            const auto output = accepted(mesh_terrain_window(input, scene));
            CHECK(std::to_string(output.prepared_faces) == row[5]);
            CHECK(output.peak_bytes <= managed_peak);
            CHECK(describe(output) == row[7]);
            CHECK(upload_digests(output, row[8]) == (row[9] == "-" ? std::string_view{} : row[9]));
        }
    }
    CHECK(count == 16);
}

TEST_CASE("terrain stamps reuse an overlapping part and reflect dependent edits" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture original(0), larger(1), updated_neighbour(2), updated_local(3);
    const auto prepare = [](auto view) {
        const auto scene = map_terrain_trace::admission();
        const auto input = accepted(prepare_terrain_window(view, {}, scene));
        return accepted(mesh_terrain_window(input, scene));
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

    auto normal = accepted(prepare_terrain_window(original.view(), {}));
    REQUIRE_FALSE(normal.canonical.chunks.empty());
    REQUIRE_FALSE(normal.canonical.chunks.front().empty());
    normal.canonical.chunks.front().front().normal.x = 0.5F;
    const auto amended = accepted(mesh_terrain_window(normal));
    REQUIRE_FALSE(amended.parts.empty());
    CHECK(amended.parts.front().content_stamp != first.parts.front().content_stamp);
    CHECK(amended.parts.front().dependency_stamp == first.parts.front().dependency_stamp);

    auto redigested_view = original.view();
    auto reads = std::vector(redigested_view.reads.begin(), redigested_view.reads.end());
    REQUIRE_FALSE(reads.empty());
    reads.front().digest = "another-patch-digest";
    redigested_view.reads = reads;
    const auto redigested = prepare(redigested_view);
    REQUIRE_FALSE(redigested.parts.empty());
    CHECK(redigested.parts.front().content_stamp == first.parts.front().content_stamp);
    CHECK(redigested.parts.front().dependency_stamp != first.parts.front().dependency_stamp);

    const window_fixture painted(5);
    auto paint_view = painted.view();
    auto surfaces = std::vector(paint_view.surfaces.begin(), paint_view.surfaces.end());
    for (auto& surface : surfaces)
        if (surface.paint_target)
            surface.pose = space_pose{0, 0, 0, 0, 1};
    paint_view.surfaces = surfaces;
    const auto posed = prepare(paint_view);
    REQUIRE(posed.parts.size() == first.parts.size());
    for (std::size_t i = 0; i < posed.parts.size(); ++i)
        CHECK(posed.parts[i].content_stamp == first.parts[i].content_stamp);
}

TEST_CASE("a patch beside the window gives its paint to the fade and is not drawn" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture data(0);
    const auto draw = [&](std::span<const space_patch_read> reads) {
        auto view = data.view();
        view.reads = reads;
        return accepted(mesh_terrain_window(accepted(prepare_terrain_window(view, {}))));
    };
    const auto whole = data.view().reads;
    auto reads = std::vector(whole.begin(), whole.end());
    REQUIRE(reads.size() == 2);
    const auto both = draw(reads);
    const auto alone = draw(std::span(reads).first(1));
    reads.back().aside = true;
    const auto beside = draw(reads);
    REQUIRE(both.parts.size() == 2);
    REQUIRE(alone.parts.size() == 1);
    REQUIRE(beside.parts.size() == 1);
    CHECK(beside.parts.front().content_stamp == both.parts.front().content_stamp);
    CHECK(alone.parts.front().content_stamp != both.parts.front().content_stamp);
}

TEST_CASE("terrain part stamps include each mesh row and exact source field" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture fixture(0);
    auto input = accepted(prepare_terrain_window(fixture.view(), {}));
    auto mesh = accepted(mesh_terrain_window(input));
    REQUIRE_FALSE(mesh.parts.empty());
    REQUIRE_FALSE(mesh.mesh.vertices.empty());
    REQUIRE_FALSE(mesh.mesh.indices.empty());
    REQUIRE_FALSE(mesh.mesh.triangles.empty());
    auto anchor = mesh.parts.front().anchor;
    const auto content = [&] { return terrain_part_content_stamp(mesh.mesh, anchor); };
    auto exact = [](std::int64_t value) {
        exact_value result;
        REQUIRE(exact_value::make(value, 1, result) == exact_status::ok);
        return result;
    };
    const auto changes = [](auto stamp) {
        const auto original = stamp();
        return [stamp, original](std::string_view field, auto& value, auto replacement) {
            CAPTURE(field);
            const auto saved = std::exchange(value, replacement);
            CHECK(stamp() != original);
            value = saved;
        };
    };
    const auto mesh_field = changes(content);
    auto& vertex = mesh.mesh.vertices.front();
    auto& triangle = mesh.mesh.triangles.front();
    auto& face = triangle.face;
    if (!face.patch) {
        FAIL("the first mesh face belongs to a patch");
        return;
    }
    auto& patch = *face.patch;
    mesh_field("anchor X", anchor.x, anchor.x + 1);
    mesh_field("anchor Y", anchor.y, anchor.y + 1);
    mesh_field("anchor Z", anchor.z, anchor.z + 1);
    for (const auto axis : {&float3::x, &float3::y, &float3::z}) {
        mesh_field("position", vertex.position.*axis, vertex.position.*axis + 1.0F);
        mesh_field("normal", vertex.normal.*axis, vertex.normal.*axis + 1.0F);
    }
    mesh_field("blend", vertex.blend, vertex.blend + 1.0F);
    mesh_field("index", mesh.mesh.indices.front(), mesh.mesh.indices.front() + 1U);
    mesh_field("owner", face.owner, "another");
    mesh_field("patch surface", patch.surface_id, "another");
    mesh_field("patch X", patch.slot_x, patch.slot_x + 1);
    mesh_field("patch Z", patch.slot_z, patch.slot_z - 1);
    mesh_field("patch presence", face.patch, std::nullopt);
    mesh_field("primitive", face.primitive, face.primitive + 1);
    mesh_field("parent", face.parent, static_cast<decltype(face.parent)>(face.parent + 1U));
    mesh_field("child", face.child, static_cast<decltype(face.child)>(face.child + 1U));
    mesh_field("side", face.side, boundary_side::back);
    mesh_field("underlay", triangle.underlay, static_cast<decltype(triangle.underlay)>(triangle.underlay + 1U));
    mesh_field("overlay", triangle.overlay, static_cast<decltype(triangle.overlay)>(triangle.overlay + 1U));

    auto check_row_count = [&](std::string_view field, auto& rows) {
        CAPTURE(field);
        const auto stamp = content();
        const auto saved = rows.back();
        rows.pop_back();
        CHECK(content() != stamp);
        rows.push_back(saved);
    };
    check_row_count("vertices", mesh.mesh.vertices);
    check_row_count("indices", mesh.mesh.indices);
    check_row_count("triangles", mesh.mesh.triangles);

    REQUIRE_FALSE(input.coverage.empty());
    auto& partition = input.coverage.front().partition;
    REQUIRE_FALSE(partition.polygon.empty());
    const auto* source_face = input.canonical.rows[input.coverage.front().canonical];
    partition.material = {10, 11, true, true};
    partition.source = {"paint", 5, true};
    terrain_outlines outlines{};
    const std::array order{terrain_drawable_row{0, 1}};
    const auto dependency = [&] {
        const terrain_mesh_view view(input.canonical.rows, input.coverage, order);
        const auto hashes = terrain_outline_stamps(outlines, *std::pmr::get_default_resource());
        return terrain_part_dependency_stamp(input, view, order, outlines, hashes);
    };
    const auto dependency_field = changes(dependency);
    dependency_field("source presence", partition.source.present, false);
    dependency_field("source ID", partition.source.id, "another");
    dependency_field("source priority", partition.source.priority, 6);
    dependency_field("source underlay", partition.material.underlay, std::uint16_t{12});
    dependency_field("source overlay", partition.material.overlay, std::uint16_t{12});
    dependency_field("covers", partition.material.overlay_covers, false);
    dependency_field("feather", partition.material.feather, false);
    auto& point = partition.polygon.front();
    dependency_field("source X", point.x, exact(250));
    dependency_field("source Y", point.y, exact(250));
    dependency_field("source Z", point.z, exact(250));
    outlines.bindings.push_back({terrain_feather_key({source_face->key, partition.material, partition.polygon}), 0});
    outlines.edges.emplace_back().push_back({{exact(0), exact(0)}, {exact(1), exact(1)}});
    auto& edge = outlines.edges.front().front();
    const auto outline_field = changes(dependency);
    outline_field("outline start X", edge.a.x, exact(2));
    outline_field("outline start Z", edge.a.z, exact(2));
    outline_field("outline end X", edge.b.x, exact(2));
    outline_field("outline end Z", edge.b.z, exact(2));

    const auto check_dependency_count = [&](std::string_view field, auto& rows) {
        CAPTURE(field);
        const auto stamp = dependency();
        rows.pop_back();
        CHECK(dependency() != stamp);
    };
    check_dependency_count("outline edges", outlines.edges.front());
    check_dependency_count("source corners", partition.polygon);
}

TEST_CASE("terrain uses the acquisition allowance before and after adapter preflight" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture fixture(0);
    const auto view = fixture.view();
    const auto scene = map_terrain_trace::admission({.faces = 7});
    auto earlier = scene.begin();
    earlier.reserve_compilation(3, 0);
    {
        const auto input = accepted(prepare_terrain_window(view, {}, scene));
        CHECK(scene.counts().prepared_faces == 7);
        CHECK(scene.counts().retained_bytes == input.retained_bytes);
        CHECK(scene.counts().transient_bytes == 0);
        const auto result = mesh_terrain_window(input, scene);
        REQUIRE(std::holds_alternative<refusal>(result));
        const auto& limit = std::get<refusal>(result);
        CHECK(limit.budget().view() == "MaxPreparedFaces");
        CHECK(limit.actual_count() == 263);
        CHECK(limit.limit() == 7);
    }
    CHECK(scene.counts().retained_bytes == 0);
    CHECK(scene.counts().transient_bytes == 0);

    scene_acquisition_limits limits;
    limits.prepared_faces = 7;
    const auto independent = accepted(prepare_terrain_window(view, {}, limits));
    REQUIRE(independent.canonical.prepared_faces == 4);
    const auto refused = mesh_terrain_window(independent);
    REQUIRE(std::holds_alternative<refusal>(refused));
    const auto& face_limit = std::get<refusal>(refused);
    CHECK(face_limit.budget().view() == "MaxPreparedFaces");
    CHECK(face_limit.actual_count() == 260);
}

TEST_CASE("terrain byte refusal leaves the shared workspaces at their starting charge" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture fixture(0);
    const auto view = fixture.view();
    constexpr std::uint64_t limit = 1024ULL * 1024;
    const auto scene = map_terrain_trace::admission({.bytes = limit});
    const auto input = accepted(prepare_terrain_window(view, {}, scene));

    auto adapter = scene.begin();
    adapter.reserve(limit - scene.counts().retained_bytes - 4096);
    const auto before = scene.counts();
    const auto output = mesh_terrain_window(input, scene);
    REQUIRE(std::holds_alternative<refusal>(output));
    const auto& capacity = std::get<refusal>(output);
    CHECK(capacity.reason == refusal_reason::work_capacity_exceeded);
    CHECK(capacity.budget().view() == "MaxPreparedBytes");
    CHECK(capacity.limit() == static_cast<std::int64_t>(limit));
    const auto after = scene.counts();
    CHECK(after.transient_bytes == before.transient_bytes);
    CHECK(after.retained_bytes == before.retained_bytes);
    CHECK(after.prepared_faces == before.prepared_faces);
    namespace charge = terrain_byte_sizes;
    const auto prep = input.coverage.size() * 2U * charge::reference;
    CHECK(after.peak_bytes == before.retained_bytes + before.transient_bytes + prep);
    CHECK(capacity.actual_count() == static_cast<std::int64_t>(after.peak_bytes + terrain_mesh_workspace(256)));
}

TEST_CASE("paint source changes advance the terrain dependency independently of submitted rows" *
          doctest::test_suite("map_terrain_window")) {
    const window_fixture fixture(0);
    const auto view = fixture.view();
    const auto baseline = accepted(prepare_terrain_window(view, {}));
    REQUIRE_FALSE(baseline.canonical.rows.empty());
    const auto& key = baseline.canonical.rows.front()->key;
    const auto patch = key.patch;
    if (!patch) {
        FAIL("the first canonical face belongs to a patch");
        return;
    }
    const auto& polygon = baseline.coverage.front().partition.polygon;
    const auto run = [&](std::string_view id, std::int32_t priority, std::uint16_t material) {
        const std::array paint{paint_region_set{std::string(key.owner),
                                                {{patch->slot_x,
                                                  patch->slot_z,
                                                  static_cast<std::uint16_t>(key.primitive),
                                                  key.parent,
                                                  key.child,
                                                  std::string(id),
                                                  priority,
                                                  {material, 0, false, false},
                                                  {polygon.begin(), polygon.end()}}},
                                                {}}};
        const auto prepared = accepted(prepare_terrain_window(view, paint));
        return accepted(mesh_terrain_window(prepared));
    };
    const auto alpha = run("alpha", 3, 12);
    const auto beta = run("beta", 3, 12);
    const auto promoted = run("alpha", 4, 12);
    const auto recolored = run("beta", 3, 13);
    REQUIRE_FALSE(alpha.parts.empty());
    REQUIRE(alpha.parts.size() == beta.parts.size());
    REQUIRE(alpha.parts.size() == promoted.parts.size());
    REQUIRE(alpha.parts.size() == recolored.parts.size());
    CHECK(alpha.parts.front().content_stamp == beta.parts.front().content_stamp);
    CHECK(alpha.parts.front().content_stamp == promoted.parts.front().content_stamp);
    CHECK(alpha.parts.front().dependency_stamp != beta.parts.front().dependency_stamp);
    CHECK(alpha.parts.front().dependency_stamp != promoted.parts.front().dependency_stamp);
    CHECK(alpha.parts.front().content_stamp != recolored.parts.front().content_stamp);
    CHECK(alpha.parts.front().dependency_stamp != recolored.parts.front().dependency_stamp);
}

TEST_CASE("a larger terrain allowance cannot regress preparation when feather storage fits" *
          doctest::test_suite("map_terrain_window")) {
    auto& memory = *std::pmr::get_default_resource();
    const auto exact = [](std::int64_t n, std::int64_t d) {
        exact_value value;
        REQUIRE(exact_value::make(n, d, value) == exact_status::ok);
        return value;
    };
    const auto point = [&](std::int64_t x, std::int64_t z, std::int64_t d = 1) -> exact_point {
        return {exact(x, d), {}, exact(z, d)};
    };
    using points = std::pmr::vector<exact_point>;
    std::array<points, 3> polygons{points{point(0, 0), point(1, 0, 25), point(0, 1, 25)},
                                   points{point(50000000, 50000000, 5000000003), point(250000000, 50000000, 5000000007),
                                          point(50000000, 250000000, 5000000011)},
                                   points{point(1, 0, 25), point(0, 0), point(1, -1), point(150, -1)}};
    std::array<terrain_canonical_face, 3> faces{};
    terrain_window_input input{};
    std::array<terrain_mesh_input, 3> rows{};
    std::array<terrain_coverage_view, 3> outline_rows{};
    input.coverage.reserve(faces.size());
    for (std::size_t slot = 0; slot < faces.size(); ++slot) {
        auto& face = faces[slot];
        const patch_key_view patch{"a", static_cast<std::int64_t>(slot), 0};
        face.key = {"a", patch, 0, 0, 0, boundary_side::front};
        face.role = terrain_face_role::floor;
        face.normal = {0, 1, 0};
        face.paint = {10, 11, true, slot != 2};
        input.canonical.rows.push_back(&face);
        input.coverage.push_back({slot, {{}, face.paint, std::move(polygons[slot])}});
        outline_rows[slot] = {face.key, face.paint, input.coverage.back().partition.polygon};
        rows[slot] = {&face, outline_rows[slot]};
    }

    const khaoz::fp::FpScope fp;
    const auto reference_scene = map_terrain_trace::admission();
    auto scratch = reference_scene.begin();
    const auto outlines = build_terrain_outlines(fp, {}, outline_rows, scratch, memory);
    const std::array<std::uint64_t, 3> counts{1, 1, 2};
    std::array<std::string, 3> expected;
    for (std::size_t slot = 0; slot < expected.size(); ++slot) {
        const auto mesh = build_terrain_mesh(fp, terrain_mesh_view(std::span{rows}.subspan(slot, 1)), {}, outlines, {},
                                             counts[slot], memory);
        REQUIRE(mesh.triangles.size() == counts[slot]);
        expected[slot] = mesh_digest(mesh.vertices, mesh.indices, mesh.triangles);
    }
    const auto run = [&](std::uint64_t allowance) {
        const auto scene = map_terrain_trace::admission({.bytes = allowance});
        input.admission = &scene;
        const auto result = mesh_terrain_window(input, scene);
        CHECK(scene.counts().transient_bytes == 0);
        if (const auto* failure = std::get_if<refusal>(&result)) {
            CHECK(failure->reason == refusal_reason::work_capacity_exceeded);
            CHECK(failure->budget().view() == "MaxPreparedBytes");
            CHECK(scene.counts().retained_bytes == 0);
            return false;
        }
        const auto& window = std::get<terrain_window_mesh>(result);
        REQUIRE(window.parts.size() == expected.size());
        CHECK(window.prepared_faces == 4);
        for (std::size_t slot = 0; slot < expected.size(); ++slot) {
            const auto& part = window.parts[slot];
            CHECK(mesh_digest(std::span(window.mesh.vertices).subspan(part.vertex_first, part.vertex_count),
                              std::span(window.mesh.indices).subspan(part.vertex_first, part.vertex_count),
                              std::span(window.mesh.triangles).subspan(part.face_first, part.face_count)) ==
                  expected[slot]);
        }
        return true;
    };
    std::ifstream reference("fixtures/map/terrain-window.tsv");
    REQUIRE(reference.good());
    std::size_t compared = 0;
    for (std::string line; std::getline(reference, line);) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto row = columns<10>(line, '\t');
        if (row[0] != "optional")
            continue;
        std::uint64_t allowance{};
        REQUIRE(parse_integer(row[1], allowance));
        REQUIRE(row[2] == "OK");
        CHECK(row[5] == "4");
        const auto digests = columns<3>(row[7], ';');
        for (std::size_t i = 0; i < expected.size(); ++i)
            CHECK(expected[i] == digests[i]);
        CHECK(run(allowance));
        ++compared;
    }
    CHECK(compared == 2);
    bool has_succeeded = false;
    for (std::uint64_t allowance = 0; allowance <= 24576; allowance += 64) {
        CAPTURE(allowance);
        const bool succeeded = run(allowance);
        if (has_succeeded)
            REQUIRE(succeeded);
        has_succeeded = succeeded;
    }
    CHECK(has_succeeded);
}
