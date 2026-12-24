#pragma once

#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/byte_codec.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <fstream>
#include <iterator>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <unordered_set>
#include <vector>

namespace khaoz::worlddata::tiles::trace {

inline constexpr std::uint32_t opcode_version = 1;
inline constexpr std::string_view control_tree = "3b4e191b6492f79e6927414efc2c15cbb841d71a";
inline constexpr std::string_view retained_common_digest =
    "c71209dc6feb83fb8e906b9cf6ef0425d6c28f419e8a76814a2a7f4c5ee6131f";
inline constexpr std::string_view retained_pending_digest =
    "006fd8867e3464a6c058d9c627ece7a247754245655400b9547ce8f03b6cc63d";

inline constexpr std::array<std::string_view, 25> family_names{
    "Protocol",  "W0c",  "Manifest", "Migration", "Metadata",  "Region",      "Catalog", "Live",      "Identity",
    "Scope",     "Edit", "Unload",   "Delete",    "Reload",    "Coordinates", "Ground",  "Collision", "Pathfinder",
    "Placement", "Walk", "Boxes",    "Water",     "Clearance", "Channels",    "Cover"};

inline constexpr std::array required_opcodes{1U,  3U,  4U,  5U,  6U,  7U,  8U,  9U,  11U, 12U, 13U, 14U,
                                             15U, 16U, 17U, 18U, 19U, 20U, 21U, 22U, 23U, 24U, 25U};

inline constexpr std::array<std::string_view, 3> replay_inputs{"nativeInput", "liveCanonical", "liveInput"};

struct step_run {
    std::uint32_t opcode, first, last;
    std::string_view side, other_side;
};

inline constexpr std::array<step_run, 14> common_runs{{
    {1, 1, 2, "managed", "native"},
    {3, 2001, 2042, "managed", "native-header"},
    {4, 3001, 3001, "managed", "native-header"},
    {4, 3005, 3006, "managed", "native-header"},
    {5, 4001, 4069, "managed", "native-metadata"},
    {6, 5001, 5105, "managed", "native-region"},
    {7, 6001, 6127, "managed", "native-schema"},
    {7, 6201, 6255, "managed", "native-catalog"},
    {8, 7001, 7010, "managed", "native-live"},
    {9, 8001, 8007, "managed", "native-identity"},
    {11, 10001, 10003, "managed", "native-patch"},
    {12, 11001, 11003, "managed", "native-patch"},
    {13, 12001, 12002, "managed", "native-patch"},
    {14, 13001, 13002, "managed", "native-patch"},
}};

inline constexpr std::array<step_run, 4> pending_runs{{
    {2, 1001, 1006, "managed", ""},
    {4, 3002, 3004, "managed", ""},
    {10, 9001, 9015, "managed-contract", "native-patch"},
    {11, 10101, 10117, "managed-contract", "managed-bridge"},
}};

inline constexpr std::array product_segments{14001U, 14100U, 15001U, 15100U, 15200U, 15300U, 16001U, 16100U,
                                             16200U, 16300U, 17001U, 17100U, 18001U, 19001U, 19100U, 20001U,
                                             20100U, 20200U, 21001U, 21100U, 22001U, 22100U, 22200U, 22300U,
                                              22400U, 22500U, 23001U, 23100U, 23200U, 23300U, 24001U, 24021U, 24100U};

struct segment_run {
    std::uint32_t first, last;
};

// First and last step of each landed segment, one per line.
// clang-format off
inline std::vector<segment_run> landed_segments() {
    return {
        {14001, 14014},
        {14100, 14115},
        {15001, 15015},
        {15100, 15105},
        {15200, 15207},
        {15300, 15309},
        {16001, 16008},
        {16100, 16114},
        {16200, 16209},
        {16300, 16308},
        {17001, 17012},
        {17100, 17106},
        {18001, 18011},
        {19001, 19009},
        {19100, 19111},
        {20001, 20008},
        {20100, 20109},
        {20200, 20209},
        {21001, 21007},
        {21100, 21109},
        {22001, 22008},
        {22100, 22108},
        {22200, 22207},
        {22300, 22310},
        {22400, 22413},
        {22500, 22509},
        {23001, 23019},
        {23100, 23114},
        {23200, 23216},
        {23300, 23317},
        {24001, 24020},
        {24021, 24029},
        {24100, 24116},
    };
}
// clang-format on

struct landed_step {
    std::uint32_t segment, step;
};

struct product_step {
    std::uint32_t step;
    std::string_view operation, scenario, pair, phase;
};

struct registered_step {
    std::uint32_t step, opcode;
    std::string side, other_side;
};

struct step_registry {
    std::vector<registered_step> common, pending;
};

inline std::vector<std::string_view> split_text(std::string_view text, char separator) {
    std::vector<std::string_view> parts;
    for (auto end = text.find(separator); end != std::string_view::npos; end = text.find(separator)) {
        parts.push_back(text.substr(0, end));
        text.remove_prefix(end + 1);
    }
    parts.push_back(text);
    return parts;
}

inline bool visible_text(std::string_view text) {
    return !text.empty() && std::ranges::all_of(text, [](char unit) { return unit > ' ' && unit <= '~'; });
}

inline std::optional<std::vector<landed_step>> expand_landed(std::span<const segment_run> landed) {
    for (const auto& run : landed)
        if (std::ranges::count(product_segments, run.first) != 1 || run.last < run.first ||
            run.last / 100 != run.first / 100 || std::ranges::count(landed, run.first, &segment_run::first) != 1)
            return std::nullopt;

    std::vector<landed_step> steps;
    for (const auto segment : product_segments) {
        const auto run = std::ranges::find(landed, segment, &segment_run::first);
        if (run == landed.end())
            continue;
        for (auto step = run->first; step <= run->last; ++step)
            steps.push_back({segment, step});
    }
    return steps;
}

// The returned steps borrow the list's text.
inline std::optional<std::vector<product_step>> read_product_steps(std::string_view list,
                                                                   std::span<const segment_run> landed) {
    const auto lines = split_text(list, '\n');
    const auto registered = expand_landed(landed);
    if (!registered || lines.size() != registered->size() + 2 ||
        lines.front() != "opcode\tsegment\tstep\toperation\tcase\tpair\tphase" || !lines.back().empty())
        return std::nullopt;

    std::vector<product_step> steps;
    std::unordered_set<std::string_view> pairs;
    for (const auto& [segment, step] : *registered) {
        const auto fields = split_text(lines.at(steps.size() + 1), '\t');
        if (fields.size() != 7 || !std::ranges::all_of(fields, visible_text) ||
            fields[0] != std::to_string(step / 1000 + 1) || fields[1] != std::to_string(segment) ||
            fields[2] != std::to_string(step))
            return std::nullopt;

        const product_step next{step, fields[3], fields[4], fields[5], fields[6]};
        bool valid = next.phase == "control" && next.pair == "-";
        if (!steps.empty() && steps.back().phase == "before") {
            const auto& before = steps.back();
            valid = next.phase == "after" && next.pair == before.pair && next.operation == before.operation &&
                    next.step / 100 == before.step / 100;
        } else if (next.phase == "before") {
            valid = next.pair != "-" && pairs.insert(next.pair).second;
        }
        if (!valid)
            return std::nullopt;
        steps.push_back(next);
    }
    if (!steps.empty() && steps.back().phase == "before")
        return std::nullopt;
    return steps;
}

inline std::vector<registered_step> expand_runs(std::span<const step_run> runs) {
    std::vector<registered_step> steps;
    for (const auto& run : runs)
        for (auto step = run.first; step <= run.last; ++step)
            steps.push_back({step, run.opcode, std::string(run.side), std::string(run.other_side)});
    return steps;
}

inline registered_step register_product(const product_step& product) {
    const auto opcode = product.step / 1000 + 1;
    std::string native = "native-";
    for (const char letter : family_names.at(opcode - 1))
        native.push_back(letter >= 'A' && letter <= 'Z' ? static_cast<char>(letter - 'A' + 'a') : letter);
    return {product.step, opcode, "managed", native};
}

inline json::node inventory_member(json::node owner, std::string_view key) {
    const auto found = owner.find(key, json::duplicate_policy::refuse, json::name_matching::exact);
    if (found.status == json::lookup_status::duplicate)
        throw std::runtime_error("Duplicate TileWorld inventory member");
    return found.value;
}

inline bool is_text(json::node value, std::string_view expected) {
    return value.kind() == json::value_kind::string && value.string() == expected;
}

inline bool is_number(json::node value, std::size_t expected) {
    return value.number_text() == std::to_string(expected);
}

inline bool valid_families(json::node families, const step_registry& registry) {
    std::array<std::size_t, family_names.size()> common{}, pending{};
    for (const auto& row : registry.common)
        ++common.at(row.opcode - 1);
    for (const auto& row : registry.pending)
        ++pending.at(row.opcode - 1);

    std::vector<std::uint32_t> active;
    bool valid = families.kind() == json::value_kind::array && families.size() == family_names.size();
    families.for_each_element([&](std::size_t i, json::node family) {
        if (!valid)
            return;
        const auto get = [&](std::string_view key) { return inventory_member(family, key); };
        valid = is_text(get("name"), family_names.at(i)) && is_number(get("opcode"), i + 1) &&
                is_number(get("first"), i == 0 ? 1 : i * 1000) && is_number(get("last"), i * 1000 + 999) &&
                is_number(get("commonCount"), common.at(i)) && is_number(get("pendingCount"), pending.at(i));
        if (common.at(i) != 0)
            active.push_back(static_cast<std::uint32_t>(i + 1));
    });
    return valid && std::ranges::equal(active, required_opcodes);
}

inline bool valid_identity(json::node entry, const registered_step& row) {
    const auto sides = inventory_member(entry, "executingSides");
    const std::size_t count = row.other_side.empty() ? 1 : 2;
    return is_number(inventory_member(entry, "step"), row.step) &&
           is_number(inventory_member(entry, "opcode"), row.opcode) && sides.kind() == json::value_kind::array &&
           sides.size() == count && is_text(sides.at(0), row.side) &&
           (count == 1 || is_text(sides.at(1), row.other_side));
}

inline bool valid_review(json::node entry, const product_step& product) {
    const auto matches = [&](std::string_view key, std::string_view value) {
        return is_text(inventory_member(entry, key), value);
    };
    return matches("operation", product.operation) && matches("case", product.scenario) &&
           matches("pair", product.pair) && matches("phase", product.phase) &&
           std::ranges::all_of(replay_inputs, [&](std::string_view key) {
               return inventory_member(entry, key).kind() == json::value_kind::missing;
           });
}

inline void append_block(std::string& record, std::string_view bytes) {
    write_little(record, static_cast<std::uint32_t>(bytes.size()));
    record += bytes;
}

inline std::string retained_record(json::node entry, const registered_step& row) {
    std::string record;
    write_little(record, row.step);
    write_little(record, row.opcode);
    append_block(record, unhex(inventory_member(entry, "input").string()));
    append_block(record, unhex(inventory_member(entry, "expected").string()));
    for (const auto key : replay_inputs) {
        const auto text = inventory_member(entry, key);
        record.push_back(text.kind() == json::value_kind::string ? '\1' : '\0');
        append_block(record, text.string());
    }
    return record;
}

// Known-source ownership, dirty state and unload refusals stay with the managed writer.
inline std::string shared_frame(std::string_view full_bytes, std::uint32_t opcode) {
    constexpr std::array shared{2U, 4U, 5U, 6U};
    row_reader reader(std::as_bytes(std::span(full_bytes)));
    const auto full = read_frame(reader);
    reader.end();
    std::string fields;
    std::uint32_t count = 0;
    for (const auto& value : full.fields) {
        if (opcode >= 11 && opcode <= 14 && std::ranges::count(shared, value.id) == 0)
            continue;
        write_little(fields, value.id);
        fields.push_back(static_cast<char>(value.type));
        fields.push_back(value.present ? '\1' : '\0');
        write_little(fields, static_cast<std::uint32_t>(value.bytes.size()));
        for (const auto byte : value.bytes)
            fields.push_back(std::to_integer<char>(byte));
        ++count;
    }
    std::string bytes;
    write_little(bytes, full.step);
    write_little(bytes, count);
    return bytes + fields;
}

inline bool valid_inventory(json::node root, std::span<const command> commands, std::span<const frame> frames,
                            std::span<const product_step> products) try {
    step_registry registry{expand_runs(common_runs), expand_runs(pending_runs)};
    const auto retained = registry.common.size();
    for (const auto& product : products)
        registry.common.push_back(register_product(product));

    const auto get = [&](std::string_view key) { return inventory_member(root, key); };
    const auto common = get("common"), pending = get("pending");
    if (!is_text(get("control"), field_bits(std::as_bytes(std::span(control)))) ||
        !is_text(get("tree"), control_tree) || !is_number(get("schema"), schema) ||
        !is_number(get("opcodeVersion"), opcode_version) || !valid_families(get("families"), registry) ||
        !is_number(get("commonCount"), registry.common.size()) || common.kind() != json::value_kind::array ||
        common.size() != registry.common.size() || pending.kind() != json::value_kind::array ||
        pending.size() != registry.pending.size() || commands.size() != common.size() || frames.size() != common.size())
        return false;

    bool valid = true;
    std::string records;
    const auto same_bytes = [](byte_span actual, const std::string& expected) {
        return std::ranges::equal(actual, std::as_bytes(std::span(expected)));
    };
    common.for_each_element([&](std::size_t i, json::node entry) {
        const auto& row = registry.common.at(i);
        const auto& sent = commands[i];
        valid = valid && valid_identity(entry, row) && sent.step == row.step && sent.opcode == row.opcode &&
                same_bytes(sent.payload, unhex(inventory_member(entry, "input").string())) &&
                frames[i].step == row.step &&
                same_bytes(frames[i].bytes,
                           shared_frame(unhex(inventory_member(entry, "expected").string()), row.opcode)) &&
                (i < retained || valid_review(entry, products[i - retained]));
        if (valid && i < retained)
            records += retained_record(entry, row);
    });
    get("residencyCanonical").for_each_element([&](std::size_t, json::node text) {
        append_block(records, text.string());
    });
    valid = valid && digest_hex(sha256(std::as_bytes(std::span(records)))) == retained_common_digest;
    records.clear();
    pending.for_each_element([&](std::size_t i, json::node entry) {
        const auto& row = registry.pending.at(i);
        valid = valid && valid_identity(entry, row);
        if (valid)
            records += retained_record(entry, row);
    });
    return valid && digest_hex(sha256(std::as_bytes(std::span(records)))) == retained_pending_digest;
} catch (const std::exception&) {
    return false;
}

inline bool valid_inventory(json::node root, std::span<const command> commands, std::span<const frame> frames) {
    std::ifstream file("fixtures/tiles/required-product-steps.tsv", std::ios::binary);
    const std::string list{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
    const auto products = read_product_steps(list, landed_segments());
    return products && valid_inventory(root, commands, frames, *products);
}

} // namespace khaoz::worlddata::tiles::trace
