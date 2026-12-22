#include "tiles_inventory.hpp"

#include "common/fp_scope.hpp"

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

    bool accepts(std::string_view inventory, std::optional<std::string_view> steps = std::nullopt) const {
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
    corruption{"total count", R"("families")", R"("commonCount": 430)", R"("commonCount": 429)"},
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
};

TEST_CASE("TileWorld inventory refuses each corrupted declaration" * doctest::test_suite("tiles_inventory")) {
    const staged_inventory staged;
    REQUIRE(staged.accepts(staged.declarations));
    for (const auto& edit : corruptions) {
        CAPTURE(edit.fault);
        const auto start = staged.declarations.find(edit.anchor);
        REQUIRE(start != std::string::npos);
        const auto offset = staged.declarations.find(edit.original, start);
        REQUIRE(offset != std::string::npos);
        auto corrupted = staged.declarations;
        corrupted.replace(offset, edit.original.size(), edit.changed);
        CHECK_FALSE(staged.accepts(corrupted));
    }
}

using step_lines = std::vector<std::string>;

struct broken_list {
    std::string_view fault;
    step_lines lines;
};

std::string join(const step_lines& lines) {
    std::string text;
    for (const auto& line : lines)
        text += line + '\n';
    return text;
}

TEST_CASE("TileWorld reviewed product steps refuse a broken record" * doctest::test_suite("tiles_inventory")) {
    const std::string header = "opcode\tsegment\tstep\toperation\tcase\tpair\tphase";
    const std::string first = "15\t14001\t14001\tregion-of\tsigned-seam\t-\tcontrol";
    const std::string before = "15\t14001\t14002\tarea\tbelow-limit\tarea-edge\tbefore";
    const std::string after = "15\t14001\t14003\tarea\tat-limit\tarea-edge\tafter";
    const std::string corner = "15\t14100\t14100\tread-corner\tlegacy-owner\t-\tcontrol";
    const auto reviewed = join({header, first, before, after, corner});
    const auto steps = read_product_steps(reviewed);
    REQUIRE(steps.has_value());
    if (steps) {
        REQUIRE(steps->size() == 4);
        CHECK(steps->front().step == 14001);
        CHECK(steps->at(2).pair == "area-edge");
        CHECK(steps->back().step == 14100);
    }

    step_lines filled{header};
    for (std::uint32_t step = 14001; step < 14100; ++step)
        filled.push_back("15\t14001\t" + std::to_string(step) + "\tarea\tcase\t-\tcontrol");
    CHECK(read_product_steps(join(filled)).has_value());
    filled.emplace_back("15\t14001\t14100\tarea\tcase\t-\tcontrol");

    const std::array faults{
        broken_list{"no header", {first}},
        broken_list{"renamed column", {"opcode\tsegment\tstep\toperation\tname\tpair\tphase", first}},
        broken_list{"carriage return", {header, first + '\r'}},
        broken_list{"blank record", {header, first, ""}},
        broken_list{"missing column", {header, "15\t14001\t14001\tregion-of\tsigned-seam\t-"}},
        broken_list{"unknown opcode", {header, "16\t14001\t14001\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"unknown segment", {header, "15\t14002\t14002\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"skipped segment", {header, corner}},
        broken_list{"padded step", {header, "15\t14001\t014001\tregion-of\tsigned-seam\t-\tcontrol"}},
        broken_list{"missing step", {header, first, "15\t14001\t14003\tarea\tbelow-limit\t-\tcontrol"}},
        broken_list{"repeated step", {header, first, first}},
        broken_list{"past the segment", filled},
        broken_list{"unknown phase", {header, "15\t14001\t14001\tregion-of\tsigned-seam\t-\tduring"}},
        broken_list{"paired control", {header, "15\t14001\t14001\tregion-of\tsigned-seam\tedge\tcontrol"}},
        broken_list{"unnamed pair",
                    {header, first, "15\t14001\t14002\tarea\tbelow-limit\t-\tbefore",
                     "15\t14001\t14003\tarea\tat-limit\t-\tafter"}},
        broken_list{"reordered pair",
                    {header, first, "15\t14001\t14002\tarea\tat-limit\tarea-edge\tafter",
                     "15\t14001\t14003\tarea\tbelow-limit\tarea-edge\tbefore"}},
        broken_list{"open pair", {header, first, before}},
        broken_list{"split pair", {header, first, before, "15\t14001\t14003\tarea\tat-limit\t-\tcontrol"}},
        broken_list{"changed operation",
                    {header, first, before, "15\t14001\t14003\tfloor-mod\tat-limit\tarea-edge\tafter"}},
        broken_list{"reused pair",
                    {header, first, before, after, "15\t14001\t14004\tarea\tbelow-limit\tarea-edge\tbefore",
                     "15\t14001\t14005\tarea\tat-limit\tarea-edge\tafter"}},
    };
    for (const auto& broken : faults) {
        CAPTURE(broken.fault);
        CHECK_FALSE(read_product_steps(join(broken.lines)).has_value());
    }
    CHECK_FALSE(read_product_steps(header).has_value());

    const staged_inventory staged;
    CHECK(staged.accepts(staged.declarations, join({header})));
    CHECK_FALSE(staged.accepts(staged.declarations, reviewed));
}

} // namespace
