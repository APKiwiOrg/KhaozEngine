#include "worlddata/map/authored_identity.hpp"
#include "worlddata/map/content_digest.hpp"

#include <doctest/doctest.h>

#include <array>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

constexpr std::string_view closure = "613dde2af4e2fe48145df70e26ea6bb1137d350c328490e694d98c2c3a3217af";
constexpr authored_options options{"headless", 3, "options", 2};

constexpr std::string_view valid_map = R"({"formatVersion":9,"id":"test","tileSize":17,
    "bounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
    "playableBounds":{"minX":-8,"minZ":-8,"maxX":8,"maxZ":8},
    "resolverIdentity":{"payloadVersion":1,"resolverVersion":2},"supportRecipe":"AuthoredBindingsV2",
    "playerSpawns":[{"id":"a","x":-1}]})";

std::shared_ptr<const map_root> root(std::string_view input) {
    auto parsed = read_map_root(input);
    REQUIRE(std::holds_alternative<std::shared_ptr<const map_root>>(parsed));
    return std::get<std::shared_ptr<const map_root>>(parsed);
}

} // namespace

TEST_SUITE_BEGIN("map_tiles");

TEST_CASE("authored identity projects the verified facts in managed key and property order") {
    constexpr std::array<authored_patch_fact, 3> patches{{
        {{"\xee\x80\x80", 0, 0}, "c"},
        {{"\xf0\x90\x80\x80", -2, 1}, "b"},
        {{"\xf0\x90\x80\x80", 2, -1}, "a"},
    }};
    const auto identity = project_authored_identity("root", "content", patches, closure, options);
    REQUIRE(std::holds_alternative<std::string>(identity));
    CHECK(std::get<std::string>(identity) == "48229ce49cde13e951788753cc2c6e7696babc6512e86ceaf6afb5bd7f3d3329");

    const auto document = root(valid_map);
    const auto actual = hash_map_document_identity(*document, closure, options);
    REQUIRE(std::holds_alternative<std::string>(actual));
    const auto content = hash_map_document_content(*document);
    REQUIRE(std::holds_alternative<std::string>(content));
    const auto expected = project_authored_identity(std::get<std::string>(document->native_digest()),
                                                    std::get<std::string>(content), {}, closure, options);
    REQUIRE(std::holds_alternative<std::string>(expected));
    CHECK(std::get<std::string>(actual) == std::get<std::string>(expected));
}

TEST_CASE("authored identity refuses resolver metadata before options and identifies the first invalid option") {
    const auto no_resolver = root(R"({"formatVersion":9})");
    const auto absent = validate_authored_identity(*no_resolver, {});
    REQUIRE(absent.has_value());
    CHECK(absent->reason == refusal_reason::resolver_contract_mismatch);
    CHECK(absent->field_path().view() == "resolverIdentity");
    CHECK(absent->support_recipe() == 1);
    CHECK(absent->expected_support_recipe() == 2);
    CHECK(absent->expected_resolver_version() == 2);
    CHECK_FALSE(absent->has(refusal_field::payload_version));

    const auto legacy = root(R"({"formatVersion":9,"resolverIdentity":{"payloadVersion":1,"resolverVersion":2}})");
    const auto wrong_recipe = validate_authored_identity(*legacy, {});
    REQUIRE(wrong_recipe.has_value());
    CHECK(wrong_recipe->field_path().view() == "supportRecipe");
    CHECK(wrong_recipe->payload_version() == 1);
    CHECK(wrong_recipe->resolver_version() == 2);

    const auto document = root(valid_map);
    auto bad = options;
    bad.resolver_version = 1;
    bad.builder_id = "";
    bad.builder_version = 0;
    bad.options_hash = std::nullopt;
    const auto resolver = validate_authored_identity(*document, bad);
    REQUIRE(resolver.has_value());
    CHECK(resolver->reason == refusal_reason::resolver_contract_mismatch);
    CHECK(resolver->field_path().view() == "ResolverVersion");
    CHECK(resolver->options_resolver_version() == 1);
    CHECK(resolver->expected_resolver_version() == 2);
    bad.resolver_version = 2;
    const auto builder = validate_authored_identity(*document, bad);
    REQUIRE(builder.has_value());
    CHECK(builder->reason == refusal_reason::schema_value_required);
    CHECK(builder->field_path().view() == "BuilderId");
    CHECK(builder->has(refusal_field::actual_text));
    bad.builder_id = "builder";
    const auto version = validate_authored_identity(*document, bad);
    REQUIRE(version.has_value());
    CHECK(version->reason == refusal_reason::value_outside_range);
    CHECK(version->field_path().view() == "BuilderVersion");
    CHECK(version->actual_integer() == 0);
    CHECK(version->minimum_integer() == 1);
    bad.builder_version = 1;
    const auto hash = validate_authored_identity(*document, bad);
    REQUIRE(hash.has_value());
    CHECK(hash->reason == refusal_reason::schema_value_required);
    CHECK(hash->field_path().view() == "OptionsHash");
    CHECK_FALSE(hash->has(refusal_field::actual_text));
}

TEST_SUITE_END();
