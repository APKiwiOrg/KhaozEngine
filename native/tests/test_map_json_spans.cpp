#include "map_page_trace.hpp"
#include "map_required.hpp"
#include "worlddata/json/token_reader.hpp"
#include "worlddata/map/json_spans.hpp"
#include "worlddata/map/json_value.hpp"

#include <doctest/doctest.h>

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

using namespace khaoz::worlddata::map;
namespace json = khaoz::worlddata::json;

namespace {

json_spans spans_of(std::string_view text) {
    json::token_reader reader(text);
    return json_spans(reader);
}

void write_scalar(const json_value& value, std::string& out) {
    switch (value.kind()) {
    case json_kind::string:
        out.append(value.string().raw);
        break;
    case json_kind::number:
        out.append(value.number());
        break;
    case json_kind::boolean:
        out.append(value.boolean() ? "true" : "false");
        break;
    default:
        out.append("null");
        break;
    }
}

/// Every name, place and value, read by the visitors at even depths and by the cursor at odd ones.
void write_all(const json_value& value, std::size_t depth, std::string& out) {
    const auto kind = value.kind();
    if (kind != json_kind::object && kind != json_kind::array)
        return write_scalar(value, out);
    out.push_back(kind == json_kind::object ? '{' : '[');
    if (depth % 2 != 0) {
        json_children children(value);
        for (auto child = children.next(); child; child = children.next()) {
            if (child->name)
                out.append(child->name->raw).push_back(':');
            write_all(child->value, depth + 1, out);
            out.push_back(',');
        }
    } else if (kind == json_kind::object) {
        value.for_each_member([&](const raw_text& name, const json_value& child) {
            out.append(name.raw).push_back(':');
            write_all(child, depth + 1, out);
            out.push_back(',');
        });
    } else {
        value.for_each_element([&](std::size_t, const json_value& child) {
            write_all(child, depth + 1, out);
            out.push_back(',');
        });
    }
    out.push_back(kind == json_kind::object ? '}' : ']');
}

std::string all_of(const json_value& value) {
    std::string out;
    write_all(value, 0, out);
    return out;
}

/// A value with comments, trailing commas and blanks in random places.
void add_value(map_page_trace::random& random, std::size_t depth, std::string& out) {
    const auto roll = [&](std::uint32_t below) { return random.next() % below; };
    constexpr std::string_view fillers[]{"", " ", "/*]}*/", "\n// {[\n"};
    const auto fill = [&] { out.append(fillers[roll(4)]); };
    const auto kind = depth < 12 ? roll(5) : 2;
    if (kind > 1) {
        constexpr std::string_view scalars[]{"1", "-2.5e3", "null", "true", "\"]\"", "\"\\\"}\"", "\"a longer text\""};
        out.append(scalars[roll(7)]);
        return;
    }
    out.push_back(kind == 0 ? '{' : '[');
    const auto count = roll(7);
    for (std::uint32_t i = 0; i < count; ++i) {
        fill();
        if (kind == 0)
            out.append("\"n").append(std::to_string(i)).append("\":");
        add_value(random, depth + 1, out);
        fill();
        if (i + 1 < count || roll(2) == 0)
            out.push_back(',');
    }
    fill();
    out.push_back(kind == 0 ? '}' : ']');
}

std::string repeated(std::string_view piece, std::size_t count) {
    std::string text;
    for (std::size_t i = 0; i < count; ++i)
        text.append(piece);
    return text;
}

} // namespace

TEST_SUITE_BEGIN("map_json_spans");

TEST_CASE("a pass that steps over containers reads what a pass over all of them reads") {
    map_page_trace::random random{20'261'229};
    std::size_t listed = 0;
    for (int i = 0; i < 2'000; ++i) {
        std::string text;
        add_value(random, 0, text);
        CAPTURE(text);
        const auto spans = spans_of(text);
        listed += spans.size();
        REQUIRE(all_of(json_value::document(text, &spans)) == all_of(json_value::document(text)));
    }
    CHECK(listed > 2'000);
}

TEST_CASE("a pass does not read inside a container whose end is known") {
    const auto inside = repeated("[1],", 40);
    std::string text = R"({"a":0,"large":[)" + inside + R"(],"b":[[)" + inside + R"(],2]})";
    const auto spans = spans_of(text);
    // Text that is no JSON any more, so a pass that reads it fails.
    for (auto at = text.find("[1]"); at != std::string::npos; at = text.find("[1]", at))
        text[at + 1] = '!';

    const auto names_of = [&](const json_spans* known) {
        std::string names;
        json_value::document(text, known).for_each_member([&](const raw_text& name, const json_value&) {
            names.append(name.raw).push_back(' ');
        });
        return names;
    };
    CHECK(names_of(&spans) == "a large b ");
    CHECK_THROWS_AS((void)names_of(nullptr), json::read_error);

    std::size_t members = 0;
    json_children children(json_value::document(text, &spans));
    for (auto child = children.next(); child; child = children.next()) {
        ++members;
        if (map_trace::required(child->name).raw != "b")
            continue;
        std::size_t elements = 0;
        child->value.for_each_element([&](std::size_t, const json_value&) { ++elements; });
        CHECK(elements == 2);
    }
    CHECK(members == 3);
}

TEST_CASE("nested containers below the listed size add up to a listed one") {
    // Sixty brackets in each other, so no single one of the inner ones is large.
    const auto chain = std::string(60, '[') + std::string(60, ']');
    CHECK(spans_of(chain).size() == 1);
    const auto chains = "[" + repeated(chain + ",", 500) + "]";
    CHECK(spans_of(chains).size() == 501);
}

TEST_CASE("the list stays below a seventh of the text") {
    constexpr std::size_t row_bytes = 8;
    for (const auto& piece : {std::string("[],"), std::string("{},"), "[" + std::string(64, ' ') + "],",
                              std::string(40, '[') + std::string(40, ']') + ","}) {
        const auto text = "[" + repeated(piece, 2'000) + "]";
        CAPTURE(piece);
        CHECK(spans_of(text).size() * row_bytes * 7 <= text.size());
    }
}

TEST_CASE("a fault leaves the reader where it stands") {
    json::token_reader reader(R"({"a":[1,2,x]})");
    CHECK_THROWS_AS((void)json_spans(reader), json::read_error);
    CHECK(reader.position() == 10);
}

TEST_SUITE_END();
