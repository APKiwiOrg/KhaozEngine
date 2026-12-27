#include "map_foliage_cases.hpp"
#include "map_foliage_rich.hpp"
#include "map_root_trace.hpp"
#include "map_trace_environment.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/foliage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <array>
#include <chrono>
#include <cstdint>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;

void check_syntax(std::string_view text) {
    khaoz::worlddata::json::token_reader reader(text);
    while (reader.read() != khaoz::worlddata::json::token::end) {
    }
}

std::string encode(const foliage::block& block, bool storage) {
    const khaoz::fp::FpScope fp;
    std::string output;
    form_writer writer(fp, output, member_order::written);
    if (storage)
        block.write_storage(writer);
    else
        block.write(writer);
    return output;
}

std::string hash_text(std::string_view text) {
    auto hash = digest_stream("");
    hash.append(std::as_bytes(std::span(text)));
    return hex_text(hash.digest());
}

std::string block_hashes(const foliage::block* block) {
    if (block == nullptr)
        return "-|-";
    return hash_text(encode(*block, true)) + "|" + hash_text(encode(*block, false));
}

std::string root_answer(std::string_view text, bool stored) {
    const auto result = read_map_root(text, {stored ? root_form::manifest : root_form::document, {}});
    if (const auto* error = std::get_if<refusal>(&result))
        return map_root_trace::refusal_row(*error);
    const auto& root = *std::get<std::shared_ptr<const map_root>>(result);
    std::string row = "D|" + block_hashes(root.foliage()) + "|" + std::get<std::string>(root.manifest_digest()) + "|";
    const auto& native = root.native_digest();
    if (const auto* digest = std::get_if<std::string>(&native))
        row += *digest;
    else
        row += std::get<no_digest>(native) == no_digest::value_unwritable ? "-" : "?";
    return row;
}

std::string direct_answer(std::string_view text, bool stored, std::size_t section_ceiling) {
    try {
        check_syntax(text);
        const auto mode = section_ceiling == foliage::max_section_bytes ? foliage::section_text::original
                                                                        : foliage::section_text::compact;
        const auto block = foliage::read(json_value::document(text), stored, section_ceiling, mode);
        return "D|" + block_hashes(block.get());
    } catch (const refusal_error& error) {
        return map_root_trace::refusal_row(error.detail);
    } catch (const khaoz::worlddata::json::read_error&) {
        return map_root_trace::refusal_row(refusal(refusal_reason::schema_malformed));
    }
}

std::string load_text(const std::filesystem::path& path) {
    std::ifstream file(path, std::ios::binary);
    REQUIRE(file.is_open());
    return {std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
}

void compare(std::string_view fixture, const std::string& result) {
    if (const auto output = map_trace::environment("KE_FOLIAGE_NATIVE_OUTPUT")) {
        std::ofstream file(std::filesystem::path(*output) / fixture, std::ios::binary);
        file << result;
        REQUIRE(file.good());
        return;
    }
    const auto path = std::filesystem::path("fixtures/map") / fixture;
    std::ifstream file(path, std::ios::binary);
    REQUIRE(file.is_open());
    std::string expected;
    std::size_t start = 0;
    for (std::size_t line = 1; start < result.size(); ++line) {
        CAPTURE(line);
        REQUIRE(static_cast<bool>(std::getline(file, expected)));
        if (expected.ends_with('\r'))
            expected.pop_back();
        const auto end = result.find('\n', start);
        CHECK(result.substr(start, end - start) == expected);
        start = end + 1;
    }
    CHECK_FALSE(static_cast<bool>(std::getline(file, expected)));
}

void private_proof(const char* input) {
    const bool stored = map_trace::environment("KE_FOLIAGE_PRIVATE_STORED").has_value();
    const auto started = std::chrono::steady_clock::now();
    const auto text = load_text(input);
    const auto root = json_value::document(text);
    std::optional<json_value> foliage;
    root.for_each_member([&](const raw_text& name, const json_value& child) {
        if (name.raw == "foliage")
            foliage = child;
    });
    if (!foliage) {
        FAIL("private fixture is missing foliage");
        return;
    }
    const auto block = foliage::read(*foliage, stored);
    const auto result = hash_text(encode(*block, true)) + "\n" + hash_text(encode(*block, false)) + "\n";
    const auto output = map_trace::environment("KE_FOLIAGE_PRIVATE_OUTPUT");
    REQUIRE(output.has_value());
    std::ofstream file(output.value_or(""), std::ios::binary);
    file << result << std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count() << '\n';
    REQUIRE(file.good());
}

} // namespace

TEST_SUITE_BEGIN("map_foliage");

TEST_CASE("foliage storage and authored digest agree with the managed codec") {
    if (const auto path = map_trace::environment("KE_FOLIAGE_PRIVATE")) {
        private_proof(path->c_str());
        return;
    }
    const auto input = map_foliage_cases::load();
    std::string groups = "group\tplaces\taccepted\tsha256\n";
    std::string rows = "case\tplace\tanswer\n";
    for (const auto& recipe : input.recipes) {
        for (bool stored : {false, true}) {
            const std::string_view form = stored ? "stored" : "inline";
            if (recipe.form != "both" && recipe.form != form)
                continue;
            for (bool through_root : {false, true}) {
                if (through_root && recipe.name.starts_with("section-limit"))
                    continue;
                const auto name = recipe.name + "/" + std::string(form) + (through_root ? "/root" : "/direct");
                std::string all;
                std::size_t accepted = 0;
                for (std::uint32_t seed = 0; seed < recipe.places; ++seed) {
                    const auto text = map_foliage_cases::make(input, recipe, seed, stored);
                    const auto section_ceiling = recipe.name == "section-limit"         ? 31
                                                 : recipe.name == "section-limit-exact" ? 32
                                                                                        : foliage::max_section_bytes;
                    const auto actual = through_root
                                            ? root_answer(map_foliage_cases::whole_root(text, stored), stored)
                                            : direct_answer(text, stored, static_cast<std::size_t>(section_ceiling));
                    accepted += actual.starts_with('D');
                    const auto line = std::to_string(seed) + "\t" + actual + "\n";
                    all += line;
                    if (seed == 0 || (recipe.name == "valid" && seed % 8 == 0))
                        rows.append(name).append("\t").append(line);
                }
                groups += name + "\t" + std::to_string(recipe.places) + "\t" + std::to_string(accepted) + "\t" +
                          hash_text(all) + "\n";
            }
        }
    }
    compare("foliage-rows.tsv", rows);
    compare("foliage-groups.tsv", groups);
}

TEST_CASE("seeded foliage roots and shared damages agree with the managed loader") {
    if (map_trace::environment("KE_FOLIAGE_PRIVATE"))
        return;
    std::string groups = "group\tplaces\taccepted\tsha256\n";
    std::string rows = "case\tplace\tanswer\n";
    std::ofstream full;
    if (const auto path = map_trace::environment("KE_FOLIAGE_FULL_TRACE"))
        full.open(*path, std::ios::binary);
    for (bool stored : {false, true}) {
        const std::string_view form = stored ? "stored" : "inline";
        struct trace_group {
            std::uint32_t start;
            std::uint32_t count;
            int edits = 0;
            std::optional<map_trace::byte_damage> byte_kind = std::nullopt;
        };
        const auto run = [&](std::string_view kind, trace_group group) {
            std::string name(form);
            name.append("/").append(kind);
            std::string all;
            std::uint32_t accepted = 0;
            for (std::uint32_t index = 0; index < group.count; ++index) {
                const auto seed = group.start + index;
                auto tree = map_foliage_cases::rich(seed, stored);
                map_trace::dice roll{seed + 0x72b9c5a7U};
                if (!group.byte_kind) {
                    for (int edit = 0; edit < group.edits; ++edit)
                        map_trace::damage_member(tree, roll, "layers");
                }
                auto text = map_trace::serialize(tree);
                if (const auto bytes = group.byte_kind) {
                    for (int edit = 0; edit < group.edits; ++edit)
                        map_trace::damage_bytes(text, roll, *bytes);
                }
                const auto answer = root_answer(map_foliage_cases::whole_root(text, stored), stored);
                accepted += answer.starts_with('D');
                auto line = std::to_string(seed);
                line.append("\t").append(answer).push_back('\n');
                all.append(line);
                if (index % 31 == 0)
                    rows.append(name).append("\t").append(line);
                if (full.is_open())
                    full << name << '\t' << line;
            }
            if (group.edits == 0)
                CHECK(accepted == group.count);
            groups.append(name)
                .append("\t")
                .append(std::to_string(group.count))
                .append("\t")
                .append(std::to_string(accepted))
                .append("\t")
                .append(hash_text(all))
                .push_back('\n');
        };
        run("valid", {.start = 0, .count = 1000});
        constexpr std::array<std::string_view, 5> byte_names{"flip", "remove", "move", "repeat", "cut"};
        for (int edits = 1; edits <= 3; ++edits) {
            const auto ordinal = static_cast<std::uint32_t>(edits - 1);
            run("member-" + std::to_string(edits),
                {.start = 20'000 + ordinal * 2000, .count = edits == 1 ? 1334U : 1333U, .edits = edits});
            for (std::size_t kind = 0; kind < byte_names.size(); ++kind) {
                const auto group = ordinal * 5 + static_cast<std::uint32_t>(kind);
                std::string name(byte_names[kind]);
                name.append("-").append(std::to_string(edits));
                run(name, {.start = 40'000 + group * 200,
                           .count = group < 5 ? 134U : 133U,
                           .edits = edits,
                           .byte_kind = static_cast<map_trace::byte_damage>(kind)});
            }
        }
    }
    compare("foliage-rich-rows.tsv", rows);
    compare("foliage-rich-groups.tsv", groups);
}

TEST_CASE("5 * 2^-150 reads as the even binary32 neighbour, not as Utf8JsonReader reads it (#2373)") {
    const auto input = map_foliage_cases::load();
    const auto origin = [&](std::string value) {
        const map_foliage_cases::recipe row{"origin", "inline", 1, {R"("originX":0)", R"("originX":)" + value}};
        return direct_answer(map_foliage_cases::make(input, row, 0, false), false, foliage::max_section_bytes);
    };
    // -3.503246160812042677e-45 written out, which .NET rounds to -4.2e-45.
    const auto half = origin(
        "-0."
        "000000000000000000000000000000000000000000003503246160812042677309323958224790328200654854691289429392670709"
        "724477706714651503716595470905303955078125");
    REQUIRE(half.starts_with('D'));
    CHECK(half == origin("-2.8025969e-45"));
    CHECK(half != origin("-4.2038954e-45"));
}

TEST_CASE("the production foliage byte ceiling admits its exact size") {
    if (map_trace::environment("KE_FOLIAGE_PRIVATE"))
        return;
    std::string text(R"({"payloadVersion":1,"layers":[],"padding":")");
    text.resize(foliage::max_section_bytes + 1, 'a');
    for (const auto extra : {0U, 1U}) {
        const auto length = foliage::max_section_bytes + extra;
        text[length - 2] = '"';
        text[length - 1] = '}';
        std::optional<refusal> result;
        try {
            (void)foliage::read(json_value::document(std::string_view(text).substr(0, length)), false);
        } catch (const refusal_error& error) {
            result = error.detail;
        }
        text[length - 2] = 'a';
        text[length - 1] = 'a';
        if (!result) {
            FAIL("the section byte probe must reach a typed refusal");
            continue;
        }
        if (extra == 0) {
            CHECK(result->reason == refusal_reason::schema_member_unknown);
        } else {
            CHECK(result->reason == refusal_reason::foliage_section_byte_limit_exceeded);
            CHECK(result->actual_byte_count() == length);
            CHECK(result->limit() == foliage::max_section_bytes);
        }
    }
}

TEST_SUITE_END();
