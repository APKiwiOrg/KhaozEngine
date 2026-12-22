#include "tiles_inventory.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles::trace;

struct staged_inventory {
    std::string trace = read("tiles.trace"), golden = read("tiles.expected"), declarations = read("inventory.json");
    std::vector<command> commands = read_commands(std::as_bytes(std::span(trace)));
    std::vector<frame> frames = read_rows(std::as_bytes(std::span(golden)));

    static std::string read(const char* name) {
        std::ifstream file(std::string("fixtures/tiles/") + name, std::ios::binary);
        REQUIRE(file.is_open());
        return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
    }

    bool accepts(std::string_view inventory, std::optional<std::span<const product_step>> steps = std::nullopt) const {
        bool accepted = false;
        REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope&, json::node root) {
            accepted =
                steps ? valid_inventory(root, commands, frames, *steps) : valid_inventory(root, commands, frames);
        }));
        return accepted;
    }
};

struct corruption {
    std::string_view fault, anchor, original, changed;
};

constexpr std::string_view last_family = R"(,
    {
      "name": "Channels",
      "opcode": 24,
      "first": 23000,
      "last": 23999,
      "commonCount": 0,
      "pendingCount": 0
    })";

constexpr std::array corruptions{
    corruption{"control", R"("control")", "40ea", "00ea"},
    corruption{"tree", R"("tree")", "3b4e", "0b4e"},
    corruption{"schema", R"("schema")", "1", "2"},
    corruption{"opcode version", R"("opcodeVersion")", "1", "2"},
    corruption{"unused family name", R"("Channels")", "Channels", "Channel"},
    corruption{"unused family bound", R"("Channels")", "23999", "24999"},
    corruption{"family common count", R"("Channels")", R"("commonCount": 0)", R"("commonCount": 1)"},
    corruption{"family pending count", R"("W0c")", R"("pendingCount": 6)", R"("pendingCount": 5)"},
    corruption{"total count", "],\n  \"commonCount\"", ": ", ": 1"},
    corruption{"partial registry", R"("families")", last_family, ""},
    corruption{"duplicate common step", R"("common": [)", R"("step": 2,)", R"("step": 1,)"},
    corruption{"duplicate pending step", R"("pending": [)", R"("step": 1002,)", R"("step": 1001,)"},
    corruption{"pending opcode", R"("pending": [)", R"("opcode": 2,)", R"("opcode": 3,)"},
    corruption{"pending payload", R"("pending": [)", R"("input": "00)", R"("input": "01)"},
    corruption{"paired payload", R"("step": 2001,)", R"("input": "7b)", R"("input": "71)"},
    corruption{"native input", R"("step": 2001,)", R"("nativeInput": "{)", R"("nativeInput": "[)"},
    corruption{"native side", R"("step": 2001,)", "native-header", "native-metadata"},
    corruption{"managed only", R"("common": [)", ",\n        \"native\"", ""},
    corruption{"swapped sides", R"("common": [)", "\"managed\",\n        \"native\"",
               "\"native\",\n        \"managed\""},
    corruption{"unprojected frame byte", R"("step": 10001,)", "11270000090000000100000001010100000001",
               "11270000090000000100000001010100000000"},
    corruption{"projected frame byte", R"("step": 10001,)",
               "112700000900000001000000010101000000010200000001010100000001",
               "112700000900000001000000010101000000010200000001010100000000"},
    corruption{"pending frame byte", R"("pending": [)", R"(1f00000001010100000000")", R"(1f00000001010100000001")"},
    corruption{"residency input", R"("residencyCanonical": [)", R"(x\u0022:1,)", R"(x\u0022:9,)"},
    corruption{"product side", R"("step": 14013,)", "native-coordinates", "native-ground"},
    corruption{"product operation", R"("step": 14013,)", R"("operation": "area")", R"("operation": "square-sum")"},
    corruption{"product case", R"("step": 14013,)", "below-limit", "at-limit"},
    corruption{"product pair", R"("step": 14013,)", "area-edge", "area-corner"},
    corruption{"product phase", R"("step": 14013,)", R"("phase": "before")", R"("phase": "after")"},
    corruption{"product payload", R"("step": 14013,)", R"("input": "06)", R"("input": "05)"},
    corruption{"product frame byte", R"("step": 14013,)", R"(0800000000000000ffffffff)", R"(0800000001000000ffffffff)"},
    corruption{"product native input", R"("step": 14013,)", R"("input")", R"("nativeInput": "{}", "input")"},
    corruption{"product live canonical", R"("step": 14013,)", R"("input")", R"("liveCanonical": "{}", "input")"},
    corruption{"product live input", R"("step": 14013,)", R"("input")", R"("liveInput": "00", "input")"},
};

void replace_after(std::string& text, std::string_view anchor, std::string_view original, std::string_view changed) {
    const auto start = text.find(anchor);
    REQUIRE(start != std::string::npos);
    const auto offset = text.find(original, start);
    REQUIRE(offset != std::string::npos);
    text.replace(offset, original.size(), changed);
}

TEST_CASE("TileWorld inventory refuses each corrupted declaration" * doctest::test_suite("tiles_inventory")) {
    const staged_inventory staged;
    REQUIRE(staged.accepts(staged.declarations));
    for (const auto& edit : corruptions) {
        CAPTURE(edit.fault);
        auto corrupted = staged.declarations;
        replace_after(corrupted, edit.anchor, edit.original, edit.changed);
        CHECK_FALSE(staged.accepts(corrupted));
    }
}

TEST_CASE("TileWorld inventory refuses streams that differ from its records" * doctest::test_suite("tiles_inventory")) {
    staged_inventory staged;
    REQUIRE(staged.accepts(staged.declarations));
    auto& sent = staged.commands.front();
    auto& golden = staged.frames.front();
    std::vector<std::byte> payload(sent.payload.begin(), sent.payload.end());
    std::vector<std::byte> bytes(golden.bytes.begin(), golden.bytes.end());
    payload.back() ^= std::byte{1};
    bytes.back() ^= std::byte{1};
    SUBCASE("command payload") { sent.payload = payload; }
    SUBCASE("command step") { sent.step = 3; }
    SUBCASE("command opcode") { sent.opcode = 2; }
    SUBCASE("expected frame byte") { golden.bytes = bytes; }
    SUBCASE("expected frame step") { golden.step = 3; }
    CHECK_FALSE(staged.accepts(staged.declarations));
}

void drop_record(std::string& stream, byte_span record, std::size_t header) {
    constexpr std::size_t count_offset = 28;
    const auto bytes = std::as_bytes(std::span(stream));
    const auto offset = static_cast<std::size_t>(record.data() - bytes.data());
    std::string count;
    write_little(count, row_reader(bytes.subspan(count_offset, 4)).word() - 1);
    stream.replace(count_offset, count.size(), count);
    stream.erase(offset - header, record.size() + header);
}

TEST_CASE("TileWorld inventory refuses a reviewed row missing from every rebuilt fixture" *
          doctest::test_suite("tiles_inventory")) {
    staged_inventory staged;
    const auto list = staged_inventory::read("required-product-steps.tsv");
    const auto reviewed = read_product_steps(list, landed_segments());
    REQUIRE(reviewed.has_value());
    if (!reviewed)
        return;
    const auto after = std::ranges::find(*reviewed, "after", &product_step::phase);
    REQUIRE(after != reviewed->end());
    const auto step = after->step, opcode = step / 1000 + 1;
    const auto row = std::ranges::find(staged.commands, step, &command::step) - staged.commands.begin();
    const auto family = std::ranges::count(staged.commands, opcode, &command::opcode);
    const auto count = staged.commands.size();

    const auto entry = "\n      \"step\": " + std::to_string(step) + ',';
    const auto start = staged.declarations.rfind(",\n", staged.declarations.find(entry));
    REQUIRE(start != std::string::npos);
    const std::string_view entry_end = "\n    }";
    staged.declarations.erase(start, staged.declarations.find(entry_end, start) + entry_end.size() - start);
    const auto total = [](std::size_t value) { return "\"commonCount\": " + std::to_string(value); };
    replace_after(staged.declarations, '"' + std::string(family_names.at(opcode - 1)) + '"',
                  total(static_cast<std::size_t>(family)), total(static_cast<std::size_t>(family) - 1));
    replace_after(staged.declarations, "\n  \"commonCount\"", total(count), total(count - 1));

    drop_record(staged.trace, staged.commands.at(static_cast<std::size_t>(row)).payload, 12);
    drop_record(staged.golden, staged.frames.at(static_cast<std::size_t>(row)).bytes, 0);
    staged.commands = read_commands(std::as_bytes(std::span(staged.trace)));
    staged.frames = read_rows(std::as_bytes(std::span(staged.golden)));

    auto shortened = *reviewed;
    shortened.erase(shortened.begin() + (after - reviewed->begin()));
    CHECK(staged.accepts(staged.declarations, shortened));
    CHECK_FALSE(staged.accepts(staged.declarations, *reviewed));
}

using step_lines = std::vector<std::string>;
using segment_runs = std::vector<segment_run>;

struct broken_list {
    std::string_view fault;
    segment_runs landed;
    step_lines lines;
};

std::string join(const step_lines& lines) {
    std::string text;
    for (const auto& line : lines)
        text += line + '\n';
    return text;
}

std::string control_step(std::uint32_t step) {
    return "15\t14001\t" + std::to_string(step) + "\tregion-of\tsigned-seam\t-\tcontrol";
}

TEST_CASE("TileWorld reviewed product steps hold exactly the landed segments" *
          doctest::test_suite("tiles_inventory")) {
    const std::string header = "opcode\tsegment\tstep\toperation\tcase\tpair\tphase";
    const std::string first = control_step(14001);
    const std::string before = "15\t14001\t14002\tarea\tbelow-limit\tarea-edge\tbefore";
    const std::string after = "15\t14001\t14003\tarea\tat-limit\tarea-edge\tafter";
    const std::string corner = "15\t14100\t14100\tread-corner\tlegacy-owner\t-\tcontrol";
    const segment_runs one{{14001, 14001}}, two{{14001, 14002}}, seam{{14001, 14003}};
    const segment_runs both{{14001, 14003}, {14100, 14100}};
    const auto reviewed = join({header, first, before, after, corner});
    const auto steps = read_product_steps(reviewed, both);
    REQUIRE(steps.has_value());
    if (steps) {
        REQUIRE(steps->size() == 4);
        CHECK(steps->front().step == 14001);
        CHECK(steps->at(2).pair == "area-edge");
        CHECK(steps->back().step == 14100);
    }
    CHECK(read_product_steps(reviewed, segment_runs{{14100, 14100}, {14001, 14003}}).has_value());
    CHECK(read_product_steps(join({header, corner}), segment_runs{{14100, 14100}}).has_value());

    step_lines filled{header};
    for (std::uint32_t step = 14001; step < 14100; ++step)
        filled.push_back(control_step(step));
    CHECK(read_product_steps(join(filled), segment_runs{{14001, 14099}}).has_value());
    filled.push_back(control_step(14100));

    const std::array faults{
        broken_list{"missing landed segment", both, {header, first, before, after}},
        broken_list{"unlanded segment", seam, {header, first, before, after, corner}},
        broken_list{"truncated tail", both, {header, first, corner}},
        broken_list{"extra step", both, {header, first, before, after, control_step(14004), corner}},
        broken_list{"segments out of order", both, {header, corner, first, before, after}},
        broken_list{"unregistered landed segment",
                    {{14050, 14050}},
                    {header, "15\t14050\t14050\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"landed segment past its hundred", {{14001, 14100}}, filled},
        broken_list{"segment landed twice", {{14001, 14003}, {14001, 14003}}, {header, first, before, after}},
        broken_list{"no header", one, {first}},
        broken_list{"renamed column", one, {"opcode\tsegment\tstep\toperation\tname\tpair\tphase", first}},
        broken_list{"carriage return", one, {header, first + '\r'}},
        broken_list{"blank record", two, {header, first, ""}},
        broken_list{"missing column", one, {header, "15\t14001\t14001\tregion-of\tsigned-seam\t-"}},
        broken_list{"unknown opcode", one, {header, "16\t14001\t14001\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"wrong segment", one, {header, "15\t14100\t14001\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"padded step", one, {header, "15\t14001\t014001\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"missing step", two, {header, first, control_step(14003)}},
        broken_list{"repeated step", two, {header, first, first}},
        broken_list{"unknown phase", one, {header, "15\t14001\t14001\tregion-of\tsigned-seam\t-\tduring"}},
        broken_list{"paired control", one, {header, "15\t14001\t14001\tregion-of\tsigned-seam\tedge\tcontrol"}},
        broken_list{"unnamed pair",
                    seam,
                    {header, first, "15\t14001\t14002\tarea\tbelow-limit\t-\tbefore",
                     "15\t14001\t14003\tarea\tat-limit\t-\tafter"}},
        broken_list{"reordered pair",
                    seam,
                    {header, first, "15\t14001\t14002\tarea\tat-limit\tarea-edge\tafter",
                     "15\t14001\t14003\tarea\tbelow-limit\tarea-edge\tbefore"}},
        broken_list{"open pair", two, {header, first, before}},
        broken_list{"split pair", seam, {header, first, before, control_step(14003)}},
        broken_list{"changed operation",
                    seam,
                    {header, first, before, "15\t14001\t14003\tfloor-mod\tat-limit\tarea-edge\tafter"}},
        broken_list{"reused pair",
                    {{14001, 14005}},
                    {header, first, before, after, "15\t14001\t14004\tarea\tbelow-limit\tarea-edge\tbefore",
                     "15\t14001\t14005\tarea\tat-limit\tarea-edge\tafter"}},
    };
    for (const auto& broken : faults) {
        CAPTURE(broken.fault);
        CHECK_FALSE(read_product_steps(join(broken.lines), broken.landed).has_value());
    }
    CHECK_FALSE(read_product_steps(header, {}).has_value());

    const staged_inventory staged;
    const auto committed = staged_inventory::read("required-product-steps.tsv");
    CHECK(read_product_steps(committed, landed_segments()).has_value());
    if (steps)
        CHECK_FALSE(staged.accepts(staged.declarations, *steps));
}

} // namespace
