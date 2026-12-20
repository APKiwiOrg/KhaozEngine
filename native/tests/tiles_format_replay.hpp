#pragma once

#include "tiles_trace_rows.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/manifest_input.hpp"

#include <map>

namespace khaoz::worlddata::tiles::trace {

struct residency_inputs {
    std::string_view original, edited;
};

residency_inputs read_residency_inputs(json::node values);

struct tile_command {
    const fp::FpScope& scope;
    const command& input;
    const frame& expected;
    json::node entry;
    residency_inputs canonical;
};

struct row_sink {
    std::string bytes, digests;
    std::map<std::uint32_t, std::pair<std::size_t, std::string>> families;
    void append(const tile_command& step, const std::string& actual);
};

void replay_format(const tile_command& step, row_sink& sink);
std::string copy_bytes(byte_span bytes);
std::string protocol(const command& input);
void compare_frame(const frame& expected, const std::string& actual_bytes);
std::string replay_header(const fp::FpScope&, std::uint32_t, manifest_input, std::string_view);
std::string replay_metadata(const fp::FpScope&, std::uint32_t, std::string, std::string_view);
std::string replay_region(const fp::FpScope&, std::uint32_t, std::string, std::string_view);
std::string replay_catalog(const fp::FpScope&, std::uint32_t, std::string, std::string_view);
std::string replay_schema(const fp::FpScope&, std::uint32_t, std::string, std::string_view);
std::string replay_live(const fp::FpScope&, std::uint32_t, std::string_view, std::optional<std::string_view>);
std::string replay_identity(const frame&, std::string_view);
std::vector<std::string> replay_scope();

} // namespace khaoz::worlddata::tiles::trace
