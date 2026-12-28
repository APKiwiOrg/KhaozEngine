#include "catalog_schema.hpp"

#include "../json/json_reader.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <iterator>
#include <set>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;
using text = std::string_view;

enum class rule : std::uint8_t {
    catalog,
    materials,
    material,
    feather,
    steep,
    archetypes,
    archetype,
    tags,
    surfaces,
    surface,
    boxes,
    box,
    string,
    nonempty,
    color,
    anti_tiling,
    kind,
    collision,
    boolean,
    number,
    id,
    size,
    sharpness,
    positive,
    unit,
    frequency,
    angle
};

struct property {
    text name;
    rule check;
    bool required = false;
};

constexpr property catalog[] = {
    {"$schema", rule::string}, {"materials", rule::materials}, {"archetypes", rule::archetypes}};
constexpr property material[] = {{"id", rule::id, true},
                                 {"name", rule::nonempty, true},
                                 {"color", rule::color, true},
                                 {"texture", rule::string},
                                 {"normalTexture", rule::string},
                                 {"roughnessTexture", rule::string},
                                 {"heightTexture", rule::string},
                                 {"heightBlendSharpness", rule::sharpness},
                                 {"feather", rule::feather},
                                 {"antiTiling", rule::anti_tiling},
                                 {"kind", rule::kind},
                                 {"tilesPerMetre", rule::frequency},
                                 {"steep", rule::steep}};
constexpr property feather[] = {{"widthMetres", rule::positive}, {"breakup", rule::unit}};
constexpr property steep[] = {{"material", rule::id, true}, {"fromDegrees", rule::angle}, {"toDegrees", rule::angle}};
constexpr property archetype[] = {
    {"id", rule::nonempty, true},        {"name", rule::nonempty, true}, {"meshRef", rule::nonempty, true},
    {"lodMeshRef", rule::string},        {"sizeX", rule::size},          {"sizeZ", rule::size},
    {"collisionKind", rule::collision},  {"isRoof", rule::boolean},      {"interactive", rule::boolean},
    {"yawOffsetDegrees", rule::number},  {"tags", rule::tags},           {"walkSurfaces", rule::surfaces},
    {"collisionHeight", rule::positive}, {"collisionBoxes", rule::boxes}};
constexpr property surface[] = {{"height", rule::number, true},
                                {"minX", rule::number},
                                {"maxX", rule::number},
                                {"minZ", rule::number},
                                {"maxZ", rule::number}};
constexpr property box[] = {{"minX", rule::number, true}, {"maxX", rule::number, true}, {"minY", rule::number},
                            {"maxY", rule::number, true}, {"minZ", rule::number, true}, {"maxZ", rule::number, true},
                            {"yawDegrees", rule::number}};

// The validator compares bounds as decimal text, even when two spellings round to the same binary64.
struct decimal {
    explicit decimal(text raw) {
        negative = raw.front() == '-';
        if (negative)
            raw.remove_prefix(1);
        const auto separator = raw.find_first_of("eE");
        const auto mantissa = raw.substr(0, separator);
        const auto point = std::min(mantissa.find('.'), mantissa.size());
        digits.assign(mantissa);
        if (point < digits.size())
            digits.erase(point, 1);
        const auto first = digits.find_first_not_of('0');
        if (first == text::npos) {
            digits.clear();
            negative = false;
            return;
        }
        digits.erase(digits.find_last_not_of('0') + 1);
        digits.erase(0, first);
        // JsonSchema.Net accumulates the power as an unchecked Int32.
        std::uint32_t offset = 0;
        if (separator != text::npos) {
            auto power = raw.substr(separator + 1);
            const bool subtract = power.front() == '-';
            if (subtract || power.front() == '+')
                power.remove_prefix(1);
            for (char digit : power)
                offset = offset * 10U + static_cast<std::uint32_t>(digit - '0');
            if (subtract)
                offset = 0U - offset;
        }
        exponent = std::bit_cast<std::int32_t>(offset + static_cast<std::uint32_t>(point - first - 1));
    }

    [[nodiscard]] int compare(int limit_exponent, text significant) const {
        if (negative || digits.empty())
            return -1;
        if (exponent != limit_exponent)
            return exponent < limit_exponent ? -1 : 1;
        return digits.compare(significant);
    }

    bool negative = false;
    std::string digits;
    std::int32_t exponent = 0;
};

bool valid_color(text value) {
    // The published pattern ends with .NET's $, which also matches just before a final LF.
    if (value.ends_with('\n'))
        value.remove_suffix(1);
    return value.size() == 7 && value.front() == '#' &&
           value.find_first_not_of("0123456789abcdefABCDEF", 1) == text::npos;
}

struct location {
    std::string pointer;
    std::optional<text> name;
    std::size_t depth = 0;

    [[nodiscard]] location member(text key) const {
        std::string path = pointer + '/';
        for (char c : key) {
            if (c == '~')
                path += "~0";
            else if (c == '/')
                path += "~1";
            else
                path += c;
        }
        return {std::move(path), key, depth + 1};
    }
};

class validator {
    static constexpr std::size_t max_findings = 1000;

  public:
    explicit validator(const fp::FpScope& scope) : scope_(scope) {}

    void evaluate(node root, schema_report& result) {
        check(root, {}, rule::catalog);
        std::set<std::string> seen;
        // OutputFormat.List flattens the schema evaluation breadth first.
        for (auto& level : levels_) {
            for (auto& finding : level) {
                if (result.findings.size() == max_findings)
                    return;
                if (seen.insert(finding.instance_location).second)
                    result.fields.push_back(finding.instance_location);
                result.findings.push_back(std::move(finding));
            }
        }
    }

  private:
    void fail(const location& at, text keyword) {
        if (levels_.size() <= at.depth)
            levels_.resize(at.depth + 1);
        auto& level = levels_[at.depth];
        if (level.size() < max_findings)
            level.push_back({at.pointer, std::string(keyword), std::optional<std::string>(at.name)});
    }

    template <std::size_t N> void object(node value, const location& at, const property (&members)[N]) {
        if (value.kind() != value_kind::object)
            return fail(at, "type");
        // Schema pointers resolve the first exact name. Additional properties retain every occurrence.
        std::array<std::optional<node>, N> values{};
        std::vector<text> unknown;
        value.for_each_member([&](text name, node item) {
            const auto it = std::ranges::find(members, name, &property::name);
            if (it == std::end(members)) {
                if (unknown.size() < max_findings)
                    unknown.push_back(name);
                return;
            }
            auto& first = values[static_cast<std::size_t>(it - members)];
            if (!first)
                first = item;
        });
        bool missing = false;
        for (std::size_t i = 0; i < N; ++i) {
            if (const auto& item = values[i])
                check(*item, at.member(members[i].name), members[i].check);
            else if (members[i].required)
                missing = true;
        }
        if (missing)
            fail(at, "required");
        for (const auto key : unknown) {
            const auto depth = at.depth + 1;
            if (depth < levels_.size() && levels_[depth].size() == max_findings)
                break;
            fail(at.member(key), "additionalProperties");
        }
    }

    void array(node value, const location& at, rule element) {
        if (value.kind() != value_kind::array)
            return fail(at, "type");
        value.for_each_element([&](std::size_t index, node item) {
            check(item, {at.pointer + '/' + std::to_string(index), std::nullopt, at.depth + 1}, element);
        });
    }

    void string(node value, const location& at, rule type) {
        const auto s = value.string();
        if (value.kind() != value_kind::string)
            fail(at, "type");
        else if (type == rule::nonempty && s.empty())
            fail(at, "minLength");
        else if (type == rule::color && !valid_color(s))
            fail(at, "pattern");

        if ((type == rule::anti_tiling && s != "None" && s != "Offset" && s != "Rotate") ||
            (type == rule::kind && s != "Ground" && s != "Water") ||
            (type == rule::collision && s != "None" && s != "Solid" && s != "Wall" && s != "WallCorner" &&
             s != "Diagonal"))
            fail(at, "enum");
    }

    void number(node value, const location& at, rule type) {
        if (value.kind() != value_kind::number)
            return fail(at, "type");
        if (type == rule::number)
            return;
        const auto raw = value.number_text();
        if (type == rule::id || type == rule::size) {
            double parsed{};
            if (json::parse_number(scope_, raw, parsed) != json::number_status::parsed || std::trunc(parsed) != parsed)
                fail(at, "type");
        }
        const decimal n(raw);
        if (type == rule::positive || type == rule::angle) {
            if (n.negative || n.digits.empty())
                fail(at, "exclusiveMinimum");
            if (type == rule::angle && n.compare(1, "9") >= 0)
                fail(at, "exclusiveMaximum");
        } else if (type == rule::frequency) {
            if (n.compare(-2, "1") < 0)
                fail(at, "minimum");
        } else if (type == rule::unit) {
            if (n.negative)
                fail(at, "minimum");
            if (n.compare(0, "1") > 0)
                fail(at, "maximum");
        } else {
            if (n.compare(0, "1") < 0)
                fail(at, "minimum");
            if ((type == rule::id ? n.compare(4, "65535") : n.compare(1, "64")) > 0)
                fail(at, "maximum");
        }
    }

    void check(node value, const location& at, rule type) {
        switch (type) {
        case rule::catalog:
            return object(value, at, catalog);
        case rule::material:
            return object(value, at, material);
        case rule::feather:
            return object(value, at, feather);
        case rule::steep:
            return object(value, at, steep);
        case rule::archetype:
            return object(value, at, archetype);
        case rule::surface:
            return object(value, at, surface);
        case rule::box:
            return object(value, at, box);
        case rule::materials:
            return array(value, at, rule::material);
        case rule::archetypes:
            return array(value, at, rule::archetype);
        case rule::tags:
            return array(value, at, rule::string);
        case rule::surfaces:
            return array(value, at, rule::surface);
        case rule::boxes:
            return array(value, at, rule::box);
        case rule::boolean:
            if (value.kind() != value_kind::boolean)
                fail(at, "type");
            return;
        case rule::string:
            // A type-only keyword inspects the JSON kind without asking JsonElement for the text.
            if (value.kind() != value_kind::string)
                fail(at, "type");
            return;
        case rule::nonempty:
        case rule::color:
        case rule::anti_tiling:
        case rule::kind:
        case rule::collision:
            return string(value, at, type);
        default:
            return number(value, at, type);
        }
    }

    const fp::FpScope& scope_;
    std::vector<std::vector<schema_finding>> levels_;
};

} // namespace

khaoz_status validate_catalog_schema(const fp::FpScope& scope, byte_span bytes, const source_name& source,
                                     schema_report& result) {
    result = {};
    const void* data = bytes.data();
    const auto input = bytes.empty() ? text{} : text(static_cast<const char*>(data), bytes.size());
    bool parsed = false;
    try {
        parsed =
            json::reader::read(input, [&](const fp::FpScope&, node root) { validator(scope).evaluate(root, result); });
    } catch (const json::invalid_text&) {
        result.refusal.untyped = refusal_detail::untyped_failure::unicode_decode;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    if (!parsed) {
        result.refusal.reason = KHAOZ_TILES_REASON_CATALOG_JSON_MALFORMED;
        result.refusal.cause = manifest_cause::json;
    } else if (!result.findings.empty()) {
        result.refusal.reason = KHAOZ_TILES_REASON_CATALOG_SCHEMA_MISMATCH;
    } else {
        return KHAOZ_OK;
    }
    result.refusal.source_name.emplace(source.value);
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace khaoz::worlddata::tiles
