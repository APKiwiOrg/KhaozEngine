#include "map_number_cases.hpp"
#include "map_number_coverage.hpp"

#include "worlddata/common/sha256.hpp"

#include <doctest/doctest.h>

#include <cstdlib>
#include <fstream>
#include <memory>
#include <sstream>
#include <string>
#include <vector>

using namespace map_number_tests;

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

std::ifstream fixture(const char* name) {
    std::ifstream file(std::string("fixtures/map/") + name, std::ios::binary);
    REQUIRE(file.is_open());
    return file;
}

bool read_line(std::istream& stream, std::string& line) {
    if (!std::getline(stream, line))
        return false;
    if (!line.empty() && line.back() == '\r')
        line.pop_back();
    return true;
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

// Kept in step with the managed readable output for group diagnosis.
std::string edge(std::string_view op, std::uint64_t seed, const inputs& in, std::span<const std::int64_t> result) {
    while (result.size() > 2 && result.back() == 0)
        result = result.first(result.size() - 1);
    std::ostringstream line;
    line << op << '\t' << seed << '\t' << in.step << '\t' << in.a << ' ' << in.da << ' ' << in.b << ' ' << in.db << ' '
         << in.c << ' ' << in.dc << ' ' << in.bits << '\t' << result.front();
    for (const auto value : result.subspan(1))
        line << ' ' << value;
    return line.str();
}

} // namespace

TEST_CASE_FIXTURE(number_fixture, "managed number groups" * doctest::test_suite("map_numbers")) {
    auto file = fixture("numbers.tsv");
    std::string line;
    REQUIRE(read_line(file, line));
    REQUIRE(line == "operation\tclass\tseed\tcount\toverflow\texact\tsha256");
    const auto requested = environment("KE_MAP_NUMBERS_DUMP");
    const auto output = environment("KE_MAP_NUMBERS_OUTPUT");
    auto pending = required_groups();
    std::int64_t cases = 0;
    while (read_line(file, line)) {
        std::istringstream row(line);
        std::string op, kind, hash;
        std::uint64_t seed = 0;
        int count = 0, expected_overflow = 0, expected_exact = 0;
        REQUIRE(static_cast<bool>(row >> op >> kind >> seed >> count >> expected_overflow >> expected_exact >> hash));
        CAPTURE(op);
        CAPTURE(kind);
        REQUIRE(pending.erase({op, kind}) == 1);
        REQUIRE(count > 0);
        const auto row_width = static_cast<std::size_t>(width(op));
        std::vector<std::int64_t> rows(static_cast<std::size_t>(count) * row_width);
        std::ofstream sink;
        auto group = op;
        group.append(1, '/').append(kind);
        if (!output.empty() && group == requested) {
            sink.open(output, std::ios::binary);
            REQUIRE(sink.is_open());
        }
        int overflows = 0, fallbacks = 0, refusals = 0;
        for (int i = 0; i < count; ++i) {
            const auto in = generate(kind, seed, i);
            const auto result = std::span(rows).subspan(static_cast<std::size_t>(i) * row_width, row_width);
            evaluate(scope, op, in, result);
            overflows += result[0] == 1;
            fallbacks += result[1] == 1;
            refusals += result[0] == 2;
            if (sink.is_open())
                sink << edge(op, seed, in, result) << '\n';
        }
        cases += count;
        if (must_overflow(op, kind))
            CHECK(overflows >= 1);
        if (op == "sign" || op == "orientation")
            CHECK(fallbacks >= 32);
        if (op == "plane")
            CHECK(refusals >= 32);
        CHECK(overflows == expected_overflow);
        CHECK(fallbacks == expected_exact);
        CHECK(hex(khaoz::worlddata::sha256(std::as_bytes(std::span(rows)))) == hash);
    }
    CHECK(pending.empty());
    CHECK(cases >= 1'000'000);
}

TEST_CASE_FIXTURE(number_fixture, "managed number edge rows" * doctest::test_suite("map_numbers")) {
    auto file = fixture("numbers-edges.tsv");
    std::string line;
    REQUIRE(read_line(file, line));
    int cases = 0;
    while (read_line(file, line)) {
        std::istringstream row(line);
        std::string op;
        std::uint64_t seed = 0;
        int index = 0;
        REQUIRE(static_cast<bool>(row >> op >> seed >> index));
        const auto in = generate("borders", seed, index);
        std::vector<std::int64_t> result(static_cast<std::size_t>(width(op)));
        evaluate(scope, op, in, result);
        CHECK(edge(op, seed, in, result) == line);
        ++cases;
    }
    CHECK(cases >= 100);
}

TEST_CASE("large coefficients need caller storage" * doctest::test_suite("map_numbers")) {
    const wide_integer one{1};
    auto large = one;
    large.shift_left(70);
    exact_affine affine;
    std::array storage{std::byte{0x5a}};
    CHECK(exact_affine::make({large, one, wide_integer{}, one}, storage, affine) == exact_status::capacity);
    CHECK(storage.front() == std::byte{0x5a});
    CHECK(exact_affine::make({one, one, wide_integer{}, one}, {}, affine) == exact_status::ok);
}

TEST_CASE("bounded operations can replace either operand" * doctest::test_suite("map_numbers")) {
    exact_value a, b;
    REQUIRE(exact_value::make(-1, 3, a) == exact_status::ok);
    REQUIRE(exact_value::make(10, 21, b) == exact_status::ok);
    for (const auto op : {&exact_value::add, &exact_value::subtract, &exact_value::multiply, &exact_value::divide_by}) {
        exact_value expected;
        REQUIRE((a.*op)(b, expected) == exact_status::ok);
        auto left = a, right = b;
        CHECK((left.*op)(b, left) == exact_status::ok);
        CHECK(left == expected);
        CHECK((a.*op)(right, right) == exact_status::ok);
        CHECK(right == expected);
    }
    exact_value third, opposite;
    REQUIRE(a.divide_by_positive(3, third) == exact_status::ok);
    REQUIRE(a.negate(opposite) == exact_status::ok);
    auto divided = a, negated = a;
    CHECK(divided.divide_by_positive(3, divided) == exact_status::ok);
    CHECK(divided == third);
    CHECK(negated.negate(negated) == exact_status::ok);
    CHECK(negated == opposite);
}
