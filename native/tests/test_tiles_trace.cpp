#include "tiles_format_replay.hpp"

#include "common/fp_scope.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <iostream>
#include <sstream>
#include <stdexcept>

namespace khaoz::worlddata::tiles::trace {

void replay_coordinates(const tile_command& step, row_sink& sink);
void replay_lattice(const tile_command& step, row_sink& sink);
void replay_cells(const tile_command& step, row_sink& sink);
void replay_mesh(const tile_command& step, row_sink& sink);
void replay_drawn(const tile_command& step, row_sink& sink);
void replay_ground_ray(const tile_command& step, row_sink& sink);
void replay_map(const tile_command& step, row_sink& sink);
void replay_movement(const tile_command& step, row_sink& sink);
void replay_bake(const tile_command& step, row_sink& sink);
void replay_rebake(const tile_command& step, row_sink& sink);
void replay_path(const tile_command& step, row_sink& sink);
void replay_placement(const tile_command& step, row_sink& sink);
void replay_walk_rows(const tile_command& step, row_sink& sink);
void replay_walk(const tile_command& step, row_sink& sink);
void replay_lowest(const tile_command& step, row_sink& sink);
void replay_boxes(const tile_command& step, row_sink& sink);
void replay_physics_rows(const tile_command& step, row_sink& sink);
void replay_water_mask(const tile_command& step, row_sink& sink);
void replay_water(const tile_command& step, row_sink& sink);
void replay_geometry(const tile_command& step, row_sink& sink);
void replay_solid(const tile_command& step, row_sink& sink);
void replay_probe(const tile_command& step, row_sink& sink);
void replay_plan(const tile_command& step, row_sink& sink);
void replay_clearance_rules(const tile_command& step, row_sink& sink);
void replay_clearance(const tile_command& step, row_sink& sink);
void replay_ground_channels(const tile_command& step, row_sink& sink);
void replay_catalog_channels(const tile_command& step, row_sink& sink);
void replay_walk_channels(const tile_command& step, row_sink& sink);
void replay_object_channels(const tile_command& step, row_sink& sink);
void replay_cover(const tile_command& step, row_sink& sink);
void replay_cover_channels(const tile_command& step, row_sink& sink);
void replay_interiors(const tile_command& step, row_sink& sink);

namespace {
std::string fixture(const char* name) {
    std::ifstream file(std::string("fixtures/tiles/") + name, std::ios::binary);
    REQUIRE(file.is_open());
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}

std::string digest(std::string_view bytes) { return digest_hex(sha256(std::as_bytes(std::span(bytes)))); }

json::node member(json::node value, std::string_view key) {
    const auto result = value.find(key, json::duplicate_policy::refuse, json::name_matching::exact);
    REQUIRE(result.status == json::lookup_status::found);
    return result.value;
}

std::pair<std::size_t, std::string> scope_frames(json::node inventory) {
    const auto frames = replay_scope();
    REQUIRE(frames.size() == 15);
    std::string bytes;
    std::size_t count = 0;
    member(inventory, "pending").for_each_element([&](std::size_t, json::node entry) {
        if (member(entry, "opcode").number_text() != "10")
            return;
        REQUIRE(member(entry, "step").number_text() == std::to_string(9001 + count));
        REQUIRE(unhex(member(entry, "input").string()) == std::string(1, static_cast<char>(count + 1)));
        const auto expected = unhex(member(entry, "expected").string());
        row_reader reader(std::as_bytes(std::span(expected)));
        compare_frame(read_frame(reader), frames.at(count));
        reader.end();
        bytes += frames.at(count++);
    });
    REQUIRE(count == frames.size());
    return {count, digest(bytes)};
}

void replay(const tile_command& step, row_sink& sink) {
    switch (step.input.step / 100) {
    case 140:
        return replay_coordinates(step, sink);
    case 141:
        return replay_lattice(step, sink);
    case 150:
        return replay_cells(step, sink);
    case 151:
        return replay_mesh(step, sink);
    case 152:
        return replay_drawn(step, sink);
    case 153:
        return replay_ground_ray(step, sink);
    case 160:
        return replay_map(step, sink);
    case 161:
        return replay_movement(step, sink);
    case 162:
        return replay_bake(step, sink);
    case 163:
        return replay_rebake(step, sink);
    case 170:
    case 171:
        return replay_path(step, sink);
    case 180:
        return replay_placement(step, sink);
    case 190:
        return replay_walk_rows(step, sink);
    case 191:
        return replay_walk(step, sink);
    case 200:
        return replay_lowest(step, sink);
    case 201:
        return replay_boxes(step, sink);
    case 202:
        return replay_physics_rows(step, sink);
    case 210:
        return replay_water_mask(step, sink);
    case 211:
        return replay_water(step, sink);
    case 220:
        return replay_geometry(step, sink);
    case 221:
        return replay_solid(step, sink);
    case 222:
        return replay_probe(step, sink);
    case 223:
        return replay_plan(step, sink);
    case 224:
        return replay_clearance_rules(step, sink);
    case 225:
        return replay_clearance(step, sink);
    case 230:
        return replay_ground_channels(step, sink);
    case 231:
        return replay_catalog_channels(step, sink);
    case 232:
        return replay_walk_channels(step, sink);
    case 233:
        return replay_object_channels(step, sink);
    case 240:
        return step.input.step < 24021 ? replay_cover(step, sink) : replay_cover_channels(step, sink);
    case 241:
        return replay_interiors(step, sink);
    default:
        return replay_format(step, sink);
    }
}

} // namespace

residency_inputs read_residency_inputs(json::node values) {
    if (values.kind() != json::value_kind::array || values.size() != 2)
        throw std::runtime_error("Expected original and edited residencyCanonical inputs");
    residency_inputs inputs;
    values.for_each_element([&](std::size_t index, json::node value) {
        if (value.kind() != json::value_kind::string)
            throw std::runtime_error("Expected a residencyCanonical string");
        if (index == 0)
            inputs.original = value.string();
        else
            inputs.edited = value.string();
    });
    return inputs;
}

void row_sink::append(const tile_command& step, const std::string& actual) {
    compare_frame(step.expected, actual);
    auto& [count, data] = families[step.input.opcode];
    ++count;
    data += actual;
    bytes += actual;
    digests += "step " + std::to_string(step.input.step) + " " + digest(actual) + "\n";
}

TEST_CASE("TileWorld commands match the frozen portable trace" * doctest::test_suite("tiles_trace")) {
    const auto inputs = fixture("tiles.trace");
    const auto golden = fixture("tiles.expected");
    const auto inventory = fixture("inventory.json");
    const auto commands = read_commands(std::as_bytes(std::span(inputs)));
    const auto frames = read_rows(std::as_bytes(std::span(golden)));
    REQUIRE_FALSE(commands.empty());
    REQUIRE(commands.size() == frames.size());
    row_sink sink;
    const auto legacy = fixture("format1/legacy.json");
    std::pair<std::size_t, std::string> kernel;
    const bool parsed = json::reader::read(inventory, [&](const fp::FpScope& scope, json::node root) {
        REQUIRE(valid_inventory(root, commands, frames));
        const auto entries = member(root, "common");
        REQUIRE(entries.size() == commands.size());
        const auto canonical = read_residency_inputs(member(root, "residencyCanonical"));
        entries.for_each_element([&](std::size_t i, json::node entry) {
            const auto& input = commands.at(i);
            CAPTURE(input.step);
            REQUIRE(member(entry, "step").number_text() == std::to_string(input.step));
            REQUIRE(member(entry, "opcode").number_text() == std::to_string(input.opcode));
            REQUIRE(frames.at(i).step == input.step);
            REQUIRE((i == 0 || input.step > commands[i - 1].step));
            if (input.step == 3005 || input.step == 3006) {
                REQUIRE(input.payload.size() == legacy.size() + 1);
                REQUIRE(std::to_integer<unsigned>(input.payload.front()) == input.step - 3000);
                REQUIRE(copy_bytes(input.payload.subspan(1)) == legacy);
            }
            replay({scope, input, frames.at(i), entry, canonical}, sink);
        });
        kernel = scope_frames(root);
    });
    REQUIRE(parsed);

    REQUIRE(sink.families.size() == required_opcodes.size());
    REQUIRE(sink.families.at(4).first == 3);
    std::ostringstream receipt;
    receipt << R"(KETT {"schema":)" << schema << R"(,"inventory":")" << digest(inventory)
            << R"(","side":"native","case":"worlddata.TilesTrace","families":{)";
    for (const auto opcode : required_opcodes) {
        const auto& [count, data] = sink.families.at(opcode);
        REQUIRE(count > 0);
        const auto hash = digest(data);
        sink.digests += "family " + std::to_string(opcode) + " " + hash + "\n";
        if (opcode != required_opcodes.front())
            receipt << ',';
        receipt << '"' << opcode << R"(":{"count":)" << count << R"(,"digest":")" << hash << R"("})";
    }
    const auto all = digest(sink.bytes);
    sink.digests += "all " + all + "\n";
    REQUIRE(sink.digests == fixture("tiles.sha256"));
    std::ofstream output("tiles.actual.bin", std::ios::binary | std::ios::trunc);
    output << sink.bytes;
    output.close();
    REQUIRE(output.good());
    receipt << R"(},"all":")" << all << R"(","kernel":{"10":{"count":)" << kernel.first << R"(,"digest":")"
            << kernel.second << R"("}},"companions":{"scope":"passed"}})";
    std::cout << receipt.str() << '\n';
}
} // namespace khaoz::worlddata::tiles::trace
