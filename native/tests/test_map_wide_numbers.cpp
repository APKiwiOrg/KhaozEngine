#include "map_number_cases.hpp"
#include "map_wide_cases.hpp"

#include "worlddata/common/sha256.hpp"

#include <doctest/doctest.h>

#include <cstdlib>
#include <fstream>
#include <memory>
#include <set>
#include <sstream>
#include <utility>

using namespace map_wide_tests;

namespace {

std::string environment(const char* name) {
#if defined(_MSC_VER)
    char* raw = nullptr;
    std::size_t size = 0;
    if (_dupenv_s(&raw, &size, name) != 0 || raw == nullptr)
        return {};
    const std::unique_ptr<char, decltype(&std::free)> value(raw, std::free);
    return value.get();
#else
    const auto* value = std::getenv(name);
    return value == nullptr ? std::string{} : std::string(value);
#endif
}

std::ifstream fixture(std::string_view name) {
    std::ifstream file(std::string("fixtures/map/").append(name), std::ios::binary);
    REQUIRE(file.is_open());
    return file;
}

bool read_line(std::istream& file, std::string& line) {
    if (!std::getline(file, line))
        return false;
    if (!line.empty() && line.back() == '\r')
        line.pop_back();
    return true;
}

std::set<std::pair<std::string, std::string>> required_groups() {
    using namespace std::string_view_literals;
    constexpr std::array operations{
        "make"sv,   "add"sv, "subtract"sv, "multiply"sv, "divide"sv, "negate"sv,    "abs"sv,      "compare"sv,
        "equals"sv, "min"sv, "max"sv,      "sign"sv,     "narrow"sv, "to-double"sv, "xz-order"sv, "xz-narrow"sv,
    };
    constexpr std::array classes{
        "small"sv,
        "word"sv,
        "borders"sv,
        "spill"sv,
        "bits128"sv,
        "bits256"sv,
        "bits512"sv,
        "equal-denominator"sv,
        "multiple-denominator"sv,
        "cancellation"sv,
        "large"sv,
    };
    std::set<std::pair<std::string, std::string>> result{{"from-double", "binary64"}};
    for (auto op : operations)
        for (auto kind : classes)
            result.emplace(op, kind);
    for (auto op : {"from-bounded", "from-long", "point"})
        for (auto kind : {"small", "word", "borders"})
            result.emplace(op, kind);
    return result;
}

std::string hex(const khaoz::worlddata::digest256& digest) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result;
    for (const auto byte : digest) {
        const auto value = std::to_integer<unsigned>(byte);
        result += digits[value >> 4U];
        result += digits[value & 15U];
    }
    return result;
}

std::string edge(std::string_view group, std::uint64_t seed, const sample& input, const wide_rational& a,
                 const wide_rational& b, const answer& result) {
    std::ostringstream line;
    line << group << '\t' << seed << '\t' << input.index << '\t' << describe(a) << ' ' << describe(b) << ' '
         << input.binary64 << '\t' << result.describe();
    return line.str();
}

} // namespace

TEST_CASE_FIXTURE(map_number_tests::number_fixture,
                  "managed wide rational groups" * doctest::test_suite("map_wide_numbers")) {
    auto file = fixture("wide-rationals.tsv");
    std::string line;
    REQUIRE(read_line(file, line));
    REQUIRE(line == "operation\tclass\tseed\tcount\trefusals\tsha256");
    const auto requested = environment("KE_MAP_NUMBERS_DUMP");
    const auto output = environment("KE_MAP_NUMBERS_OUTPUT");
    auto pending = required_groups();
    std::int64_t cases = 0;
    workspace memory;
    while (read_line(file, line)) {
        std::istringstream row(line);
        std::string op, kind, hash;
        std::uint64_t seed = 0;
        int count = 0, expected_refusals = 0;
        REQUIRE(static_cast<bool>(row >> op >> kind >> seed >> count >> expected_refusals >> hash));
        CAPTURE(op);
        CAPTURE(kind);
        REQUIRE(pending.erase({op, kind}) == 1);
        REQUIRE(count > 0);
        std::vector<std::byte> bytes;
        auto group = op;
        group.append(1, '/').append(kind);
        std::ofstream sink;
        if (!output.empty() && group == requested) {
            sink.open(output, std::ios::binary);
            REQUIRE(sink.is_open());
            group[op.size()] = '\t';
        }
        int refusals = 0;
        for (int i = 0; i < count; ++i) {
            const auto input = generate(kind, seed, i);
            const auto a = read(input.a, {memory.a_storage, memory.scratch});
            const auto b = read(input.b, {memory.b_storage, memory.scratch});
            const auto result = evaluate(scope, op, input, a, b, memory);
            refusals += result.status != exact_status::ok;
            result.write(bytes);
            if (sink.is_open())
                sink << edge(group, seed, input, a, b, result) << '\n';
        }
        if (op == "from-double" || (kind == "borders" && (op == "divide" || op == "narrow" || op == "xz-narrow")))
            CHECK(refusals >= 1);
        CHECK(refusals == expected_refusals);
        CHECK(hex(khaoz::worlddata::sha256(bytes)) == hash);
        cases += count;
    }
    CHECK(pending.empty());
    CHECK(cases >= 250'000);
}

TEST_CASE_FIXTURE(map_number_tests::number_fixture,
                  "managed wide rational edge rows" * doctest::test_suite("map_wide_numbers")) {
    auto file = fixture("wide-rational-edges.tsv");
    std::string line;
    REQUIRE(read_line(file, line));
    workspace memory;
    int count = 0;
    while (read_line(file, line)) {
        std::istringstream row(line);
        std::string op, kind;
        std::uint64_t seed = 0;
        int index = 0;
        REQUIRE(static_cast<bool>(row >> op >> kind >> seed >> index));
        const auto input = generate(kind, seed, index);
        const auto a = read(input.a, {memory.a_storage, memory.scratch});
        const auto b = read(input.b, {memory.b_storage, memory.scratch});
        auto group = op;
        group.append(1, '\t').append(kind);
        CHECK(edge(group, seed, input, a, b, evaluate(scope, op, input, a, b, memory)) == line);
        ++count;
    }
    CHECK(count >= 100);
}

TEST_CASE("wide arithmetic reports exhausted caller memory" * doctest::test_suite("map_wide_numbers")) {
    constexpr auto power = 0x1p100;
    auto value = wide_rational::from(37);
    auto out = value;
    std::array<std::uint64_t, 2> saved{};
    std::array<std::uint64_t, 1> short_storage{17};
    CHECK(wide_rational::from_double(power, {short_storage, {}}, out) == exact_status::capacity);
    CHECK(out == value);
    CHECK(short_storage.front() == 17);
    REQUIRE(wide_rational::from_double(power, {saved, {}}, value) == exact_status::ok);
    CHECK(value.multiply(value, {short_storage, {}}, out) == exact_status::capacity);
    CHECK(out == wide_rational::from(37));
    CHECK(short_storage.front() == 17);
    CHECK(saved.back() == (std::uint64_t{1} << 36U));
}
