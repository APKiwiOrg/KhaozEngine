#include "map_foliage_cases.hpp"
#include "map_root_trace.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/foliage.hpp"
#include "worlddata/map/root_surfaces.hpp"

#include <doctest/doctest.h>

#include <chrono>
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

std::string answer(std::string_view text, bool stored, bool whole, std::size_t section_ceiling) {
    try {
        check_syntax(text);
        const auto block = foliage::read(json_value::document(text), stored, section_ceiling);
        std::string row = "D|" + hash_text(encode(*block, true)) + "|" + hash_text(encode(*block, false));
        if (whole) {
            const auto result = read_map_root(map_foliage_cases::whole_root(text, stored),
                                              {stored ? root_form::manifest : root_form::document, {}});
            if (const auto* error = std::get_if<refusal>(&result))
                return row + "|root:" + map_root_trace::refusal_row(*error);
            const auto& root = *std::get<std::shared_ptr<const map_root>>(result);
            REQUIRE(root.foliage() != nullptr);
            row += "|" + std::get<std::string>(root.manifest_digest()) + "|";
            const auto& native = root.native_digest();
            if (const auto* digest = std::get_if<std::string>(&native))
                row += *digest;
            else
                row += std::get<no_digest>(native) == no_digest::value_unwritable ? "-" : "?";
        }
        return row;
    } catch (const surface_detail::surface_refusal_error& error) {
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
    if (const char* output = std::getenv("KE_FOLIAGE_NATIVE_OUTPUT")) {
        std::ofstream file(std::filesystem::path(output) / fixture, std::ios::binary);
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
    const bool stored = std::getenv("KE_FOLIAGE_PRIVATE_STORED") != nullptr;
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
    const char* output = std::getenv("KE_FOLIAGE_PRIVATE_OUTPUT");
    REQUIRE(output != nullptr);
    std::ofstream file(output, std::ios::binary);
    file << result << std::chrono::duration<double>(std::chrono::steady_clock::now() - started).count() << '\n';
    REQUIRE(file.good());
}

} // namespace

TEST_SUITE_BEGIN("map_foliage");

TEST_CASE("foliage storage and authored digest agree with the managed codec") {
    if (const char* path = std::getenv("KE_FOLIAGE_PRIVATE")) {
        private_proof(path);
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
            const auto name = recipe.name + "/" + std::string(form);
            std::string all;
            std::size_t accepted = 0;
            for (std::uint32_t seed = 0; seed < recipe.places; ++seed) {
                const auto text = map_foliage_cases::make(input, recipe, seed, stored);
                const bool whole =
                    recipe.name == "valid" || recipe.name == "empty-set" || recipe.name == "inline-duplicate-stable";
                const auto section_ceiling = recipe.name == "section-limit" ? 31 : foliage::max_section_bytes;
                const auto actual = answer(text, stored, whole, static_cast<std::size_t>(section_ceiling));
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
    compare("foliage-rows.tsv", rows);
    compare("foliage-groups.tsv", groups);
}

TEST_SUITE_END();
