#include "nav_corpus_reader.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <fstream>
#include <limits>
#include <span>
#include <stdexcept>

namespace nav_corpus {
namespace {

class reader {
  public:
    explicit reader(std::span<const char> bytes) : bytes_(bytes) {}

    [[nodiscard]] std::span<const char> take(std::size_t size) {
        if (size > bytes_.size())
            throw std::runtime_error("Truncated KENC block");
        const auto bytes = bytes_.first(size);
        bytes_ = bytes_.subspan(size);
        return bytes;
    }

    template <class T> [[nodiscard]] T read() {
        const auto bytes = take(sizeof(T));
        std::array<char, sizeof(T)> native{};
        for (std::size_t i = 0; i < sizeof(T); ++i)
            native[std::endian::native == std::endian::little ? i : sizeof(T) - 1 - i] = bytes[i];
        return std::bit_cast<T>(native);
    }

    [[nodiscard]] uint8_t flag() {
        const auto value = read<uint8_t>();
        if (value > 1)
            throw std::runtime_error("Invalid KENC flag");
        return value;
    }

    [[nodiscard]] std::size_t count(std::size_t max) {
        const auto value = read<int32_t>();
        if (value < 0 || static_cast<std::size_t>(value) > max)
            throw std::runtime_error("Invalid KENC count");
        return static_cast<std::size_t>(value);
    }

    [[nodiscard]] std::size_t grid_count(const auto& grid, std::size_t cell_bytes) const {
        if (grid.width <= 0 || grid.height <= 0)
            throw std::runtime_error("Invalid KENC grid dimensions");
        const auto size = static_cast<std::size_t>(grid.width) * static_cast<std::size_t>(grid.height);
        if (size > remaining() / cell_bytes)
            throw std::runtime_error("Truncated KENC grid");
        return size;
    }

    [[nodiscard]] std::size_t remaining() const { return bytes_.size(); }

  private:
    std::span<const char> bytes_;
};

void read_columns(reader& input, corpus& result) {
    auto& capture = result.capture;
    capture.width = input.read<int32_t>();
    capture.height = input.read<int32_t>();
    capture.min_x = input.read<float>();
    capture.min_z = input.read<float>();
    capture.max_x = input.read<float>();
    capture.max_z = input.read<float>();
    capture.cell_size = input.read<float>();
    const auto count = input.grid_count(capture, 4);
    result.starts.reserve(count + 1);
    result.starts.push_back(0);
    for (std::size_t i = 0; i < count; ++i) {
        const auto size = input.count(input.remaining() / 12);
        if (size > std::numeric_limits<uint32_t>::max() - result.surfaces.size())
            throw std::runtime_error("KENC capture exceeds the column prefix range");
        for (std::size_t j = 0; j < size; ++j)
            result.surfaces.push_back({input.read<float>(), input.read<float>(), input.read<uint32_t>()});
        result.starts.push_back(static_cast<uint32_t>(result.surfaces.size()));
    }
}

void read_layer(reader& input, khaoz_nav_layer& row, layer_rows& cells) {
    row.width = input.read<int32_t>();
    row.height = input.read<int32_t>();
    row.cell_size = input.read<float>();
    row.origin_x = input.read<float>();
    row.origin_z = input.read<float>();
    row.yaw_radians = input.read<float>();
    row.y_min = input.read<float>();
    row.y_max = input.read<float>();
    row.cell_yaw_cosine = input.read<float>();
    row.cell_yaw_sine = input.read<float>();
    row.box_yaw_cosine = input.read<double>();
    row.box_yaw_sine = input.read<double>();

    const bool surface = input.flag() != 0;
    const bool resting = input.flag() != 0;
    const auto count = input.grid_count(row, 4u + (surface ? 4u : 0u) + (resting ? 4u : 0u));
    cells.clearance.resize(count);
    cells.accepted.resize(count);
    cells.exits.resize(count);
    if (surface)
        cells.surface.resize(count);
    if (resting)
        cells.resting.resize(count);
    for (std::size_t i = 0; i < count; ++i) {
        cells.clearance[i] = input.read<uint16_t>();
        if (surface)
            cells.surface[i] = input.read<float>();
        if (resting)
            cells.resting[i] = input.read<float>();
        cells.accepted[i] = input.flag();
        cells.exits[i] = input.read<uint8_t>();
    }
}

void read_map(reader input, corpus& result) {
    result.body = {input.read<double>(),   input.read<double>(),   input.read<double>(), input.read<double>(),
                   input.read<uint32_t>(), input.read<uint32_t>(), input.flag(),         {}};
    static_cast<void>(input.read<float>());
    read_columns(input, result);

    const auto layers = input.count(input.remaining() / 58);
    result.layers.resize(layers);
    result.cells.resize(layers);
    for (std::size_t i = 0; i < layers; ++i)
        read_layer(input, result.layers[i], result.cells[i]);

    const auto links = input.count(input.remaining() / 34);
    result.links.resize(links);
    for (auto& link : result.links)
        link = {input.read<int32_t>(),
                input.read<int32_t>(),
                input.read<int32_t>(),
                input.read<int32_t>(),
                input.read<int32_t>(),
                input.read<int32_t>(),
                input.read<float>(),
                input.read<uint32_t>(),
                input.read<uint8_t>(),
                input.flag(),
                {}};
    if (input.remaining() != 0)
        throw std::runtime_error("Trailing KENC map bytes");
}

khaoz_nav_vector read_vector(reader& input) { return {input.read<float>(), input.read<float>(), input.read<float>()}; }

path_question read_path(reader& input, const khaoz_nav_body& body, uint32_t areas, khaoz_nav_vector from,
                        khaoz_nav_vector to) {
    namespace nav = khaoz::worlddata::nav;
    path_question path{};
    path.exclusions = areas;
    auto& request = path.request;
    request.start = from;
    auto& goal = request.goal;
    goal.kind = input.read<nav::goal_kind>();
    if (goal.kind > nav::goal_kind::reach_point)
        throw std::runtime_error("Invalid KENC goal kind");
    goal.target = to;
    goal.range = input.read<float>();
    goal.target_radius = input.read<float>();
    goal.target_half_height = input.read<float>();
    goal.half_extents = read_vector(input);
    static_cast<void>(input.read<float>());
    goal.anchor = read_vector(input);
    goal.extent = input.read<float>();
    goal.yaw_cosine = input.read<double>();
    goal.yaw_sine = input.read<double>();
    goal.body_radius = static_cast<float>(body.radius);
    goal.body_half_height = static_cast<float>(body.height) * 0.5F;
    request.cell_limit = static_cast<uint32_t>(input.count(nav::no_parent));
    static_cast<void>(input.read<float>());
    request.walk_only = input.flag() != 0;
    path.straighten = input.flag() != 0;
    const bool sliced = input.flag() != 0;

    auto& answer = path.answer;
    answer.status = input.read<nav::search_status>();
    answer.price_bits = input.read<uint64_t>();
    answer.expanded = static_cast<uint32_t>(input.count(nav::no_parent));
    answer.certified = input.flag() != 0;
    const auto read_route = [&](auto& route) {
        route.resize(input.count(input.remaining() / 13));
        for (auto& waypoint : route)
            waypoint = {input.read<uint32_t>(), input.read<uint32_t>(), input.read<int32_t>(), input.read<uint8_t>()};
    };
    read_route(answer.raw);
    read_route(answer.final_route);
    answer.slices.resize(input.count(2));
    if (answer.slices.size() != (sliced ? 2U : 0U))
        throw std::runtime_error("Missing KENC sliced runs");
    for (auto& slice : answer.slices) {
        slice.quota = static_cast<uint32_t>(input.count(std::numeric_limits<int32_t>::max()));
        slice.calls = static_cast<uint32_t>(input.count(std::numeric_limits<int32_t>::max()));
        if (input.count(input.remaining() / 8) != slice.route.size())
            throw std::runtime_error("Unexpected KENC work kinds");
        for (auto& units : slice.route)
            units = input.read<uint64_t>();
        std::copy_n(slice.route.begin(), slice.work.size(), slice.work.begin());
    }
    return path;
}

void read_questions(reader& input, corpus& result) {
    const auto count = input.count(input.remaining() / 30);
    for (std::size_t i = 0; i < count; ++i) {
        const auto kind = input.read<question_kind>();
        const auto areas = input.read<uint32_t>();
        const auto from = read_vector(input);
        const auto to = read_vector(input);
        switch (kind) {
        case question_kind::point:
        case question_kind::footprint:
        case question_kind::walk:
            result.segments.push_back(
                {kind, areas, {from, kind == question_kind::point ? from : to}, input.flag() != 0});
            break;
        case question_kind::path:
            result.paths.push_back(read_path(input, result.body, areas, from, to));
            break;
        default:
            throw std::runtime_error("Invalid KENC question kind");
        }
    }
}

} // namespace

khaoz_nav_map_desc corpus::descriptor() {
    capture.starts = starts.data();
    capture.surfaces = surfaces.data();
    for (std::size_t i = 0; i < layers.size(); ++i) {
        auto& row = layers[i];
        const auto& data = cells[i];
        row.clearance = data.clearance.data();
        row.surface_heights = data.surface.empty() ? nullptr : data.surface.data();
        row.resting_heights = data.resting.empty() ? nullptr : data.resting.data();
        row.accepted = data.accepted.data();
        row.exits = data.exits.data();
    }
    return {sizeof(khaoz_nav_map_desc),
            khaoz_native_abi_version(),
            layers.data(),
            links.data(),
            capture,
            body,
            static_cast<uint32_t>(layers.size()),
            static_cast<uint32_t>(links.size())};
}

corpus read(const std::filesystem::path& path) {
    std::ifstream file(path, std::ios::binary | std::ios::ate);
    const auto length = file.tellg();
    constexpr auto max_file_bytes = std::streamoff{512} * 1024 * 1024;
    if (length < 16 || length > max_file_bytes)
        throw std::runtime_error("Invalid KENC file size");
    file.seekg(0);
    std::vector<char> bytes(static_cast<std::size_t>(length));
    if (!file.read(bytes.data(), length))
        throw std::runtime_error("Could not read KENC file");
    reader input(bytes);
    if (input.read<uint32_t>() != 0x434e454bu || input.read<int32_t>() != 1)
        throw std::runtime_error("Unrecognized KENC format");
    const auto map_length = input.read<int64_t>();
    if (map_length < 0 || static_cast<uint64_t>(map_length) > input.remaining())
        throw std::runtime_error("Invalid KENC map length");
    corpus result;
    read_map(reader(input.take(static_cast<std::size_t>(map_length))), result);
    read_questions(input, result);
    if (input.remaining() != 0)
        throw std::runtime_error("Trailing KENC file bytes");
    return result;
}

} // namespace nav_corpus
