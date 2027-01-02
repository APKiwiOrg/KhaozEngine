#include "common/fp_scope.hpp"
#include "map_leased_ground.hpp"
#include "map_page_trace.hpp"
#include "map_root_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/effective_annotation_geometry.hpp"
#include "worlddata/map/effective_seats.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/resource_transforms.hpp"
#include "worlddata/map/root_surfaces.hpp"
#include "worlddata/map/surface_page_lookup.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cstdint>
#include <deque>
#include <fstream>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;
using map_session::lines_of;
using map_session::number_of;
using map_session::split;
namespace fs = map_trace::fs;

std::string hex(std::string_view text) {
    constexpr std::string_view digits = "0123456789abcdef";
    std::string result;
    result.reserve(text.size() * 2U);
    for (const char raw : text) {
        const auto byte = static_cast<unsigned char>(raw);
        result.push_back(digits[byte >> 4U]);
        result.push_back(digits[byte & 15U]);
    }
    return result;
}

std::string from_hex(std::string_view text) {
    std::string result;
    result.reserve(text.size() / 2U);
    for (std::size_t offset = 0; offset < text.size(); offset += 2U) {
        unsigned byte{};
        const auto end = std::from_chars(text.data() + offset, text.data() + offset + 2U, byte, 16);
        REQUIRE(end.ec == std::errc{});
        result.push_back(static_cast<char>(byte));
    }
    return result;
}

template <typename Rows, typename Format> std::string join_rows(const Rows& rows, char separator, Format format) {
    std::string text;
    bool first = true;
    for (const auto& row : rows) {
        if (!std::exchange(first, false))
            text += separator;
        text += format(row);
    }
    return text;
}

template <typename UInt> std::string hex_value(UInt number) {
    std::array<char, 2U * sizeof(UInt)> text{};
    const auto converted = std::to_chars(text.data(), text.data() + text.size(), number, 16);
    const auto used = static_cast<std::size_t>(converted.ptr - text.data());
    return std::string(text.size() - used, '0').append(text.data(), used);
}

std::string bits(double number) { return hex_value(std::bit_cast<std::uint64_t>(number)); }
std::string float_bits(float number) { return hex_value(std::bit_cast<std::uint32_t>(number)); }

std::string pose_text(const std::optional<space_pose>& pose) {
    if (!pose)
        return "-";
    const std::array fields{pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale};
    return join_rows(fields, ',', bits);
}

space_pose read_pose(std::span<const std::string> fields) {
    std::array<double, 5> numbers{};
    REQUIRE(fields.size() == numbers.size());
    for (std::size_t index = 0; index < fields.size(); ++index) {
        std::uint64_t field_bits{};
        const auto& text = fields[index];
        REQUIRE(std::from_chars(text.data(), text.data() + text.size(), field_bits, 16).ec == std::errc{});
        numbers[index] = std::bit_cast<double>(field_bits);
    }
    return {numbers[0], numbers[1], numbers[2], numbers[3], numbers[4]};
}

std::string key_text(patch_key_view key) {
    return hex(key.surface_id) + "," + std::to_string(key.slot_x) + "," + std::to_string(key.slot_z);
}

std::string surface_text(const effective_surface& row) {
    const auto& surface = row.ground;
    const auto& frame = surface.frame.lattice;
    const std::array<std::int32_t, 9> attributes{frame.cell_unit_metres.numerator,
                                                 frame.cell_unit_metres.denominator,
                                                 frame.height_unit_metres.numerator,
                                                 frame.height_unit_metres.denominator,
                                                 static_cast<int>(frame.rows),
                                                 surface.frame.datum,
                                                 surface.role,
                                                 surface.policy,
                                                 surface.paint_priority};
    std::string indoor = "-";
    if (const auto& span = row.indoor)
        indoor = hex(span->id) + "," + hex(span->parent_space.id) + "," + key_text(span->parent_space.anchor) + "," +
                 std::to_string(span->lower_offset_units) + "," + std::to_string(span->upper_offset_units) + "," +
                 join_rows(span->domain_tags, ',', hex);
    return hex(surface.id) + ":" + join_rows(attributes, ',', [](auto value) { return std::to_string(value); }) + ":" +
           (row.paint_target ? hex(*row.paint_target) : "-") + ":" + std::string(row.semantic_digest) + ":" + indoor +
           ":" + pose_text(row.pose);
}

std::string grid(const map_effective_view& view) {
    const membership_cold_view membership(view);
    const auto& scope = view.scope;
    const auto min = scope.minimum;
    const auto max = scope.maximum;
    const std::array points{min, float_xz{(min.x + max.x) * 0.5F, (min.z + max.z) * 0.5F}, max};
    return join_rows(points, ' ', [&](const float_xz& point) {
        const auto answer = query_cold_membership(membership, {scope.frame, point.x, 1.5F, point.z});
        const auto room = answer.observation.space;
        return std::to_string(static_cast<int>(answer.observation.status())) + "/" + (room ? hex(*room) : "-");
    });
}

std::string answer(const scoped_acquisition_result& acquired) {
    if (const auto* error = std::get_if<refusal>(&acquired))
        return map_root_trace::refusal_row(*error);
    const auto result = *std::get_if<std::shared_ptr<const scoped_acquisition>>(&acquired);
    const auto& view = result->view();
    const auto& witness = view.witness;
    CHECK(view.has_effective_context);
    CHECK_FALSE(view.lists_every_surface);
    CHECK(view.witness.complete == (view.status == space_acquire_status::complete));
    const auto& limit = result->capacity();
    if (limit)
        CHECK(limit->has(refusal_field::budget));
    const std::string budget = limit && limit->has(refusal_field::budget)
                                   ? std::string(limit->budget().view()) + "," + std::to_string(limit->actual_count()) +
                                         "," + std::to_string(limit->limit())
                                   : "-";
    const auto reads = join_rows(view.reads, ' ', [](const space_patch_read& row) {
        return key_text(row.key) + "=" + std::to_string(static_cast<int>(row.status)) + "/" + std::string(row.digest);
    });
    const auto records = join_rows(view.records, ' ', [](const space_record_read& row) {
        return hex(row.reference.id) + "@" + key_text(row.reference.anchor) + "/" + pose_text(row.pose);
    });
    const auto empty = join_rows(view.known_empty, ' ', [](const space_empty_range& row) {
        const std::array range{row.slots.min_x, row.slots.min_z, row.slots.max_x, row.slots.max_z};
        return hex(row.surface_id) + ":" + join_rows(range, ',', [](auto value) { return std::to_string(value); });
    });
    const auto unavailable = join_rows(view.unavailable, ' ', [](const space_unavailable& row) {
        return hex(row.what) + "@" + key_text(row.key) + "=" + std::to_string(static_cast<int>(row.status));
    });
    return std::to_string(static_cast<int>(view.status)) + "|" + std::to_string(result->pages_read()) + "|" +
           std::to_string(result->record_reads()) + "|" + budget + "|" + std::string(witness.snapshot_id) + "|" +
           std::string(view.scope_digest) + "|" + std::string(witness.scoped_digest) + "|" +
           std::to_string(witness.query_policy_version) + "|" + join_rows(view.surfaces, ' ', surface_text) + "|" +
           reads + "|" + records + "|" + empty + "|" + unavailable + "|" +
           (view.status == space_acquire_status::complete ? grid(view) : "-");
}

constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr std::array floor_role{surface_role::support_floor};

struct context_rows {
    std::unique_ptr<open_map> geometry;
    std::string native;
    std::string digest;
    std::vector<effective_surface> surfaces;
    std::vector<std::string> hashes;
    std::vector<effective_patch_input> patches;
    std::map<std::string, space_pose, ordinal_less> record_map;
    std::vector<effective_record_pose> record_poses;
    std::deque<std::string> storey_text;
    std::vector<space_storey> storeys;

    explicit context_rows(const std::vector<std::string>& row)
        : geometry(map_trace::opened(open_map::from_memory(row[3]))), native(row[1]), digest(row[2]) {
        if (row[5] != "-")
            for (const auto& encoded : split(row[5], ';')) {
                const auto fields = split(encoded, ',');
                REQUIRE(fields.size() == 3);
                const auto id = std::string_view(storey_text.emplace_back(from_hex(fields[0])));
                std::optional<std::string_view> instance;
                if (fields[1] != "-")
                    instance = storey_text.emplace_back(from_hex(fields[1]));
                storeys.push_back({id, instance, number_of<std::int32_t>(fields[2])});
            }
        auto lease = geometry->lease();
        const auto& picture = lease.picture();
        const auto& root = *picture.root;
        std::map<std::string, space_pose, ordinal_less> surface_poses;
        if (row[4] != "-")
            for (const auto& raw : split(row[4], ';')) {
                const auto fields = split(raw, ',');
                REQUIRE(fields.size() == 6);
                const auto name = from_hex(fields.front());
                const auto separator = name.find(':');
                REQUIRE(separator != std::string::npos);
                auto& poses = name.starts_with("Surface:") ? surface_poses : record_map;
                poses.emplace(name.substr(separator + 1), read_pose(std::span(fields).subspan(1)));
            }
        for (const auto& [id, pose] : record_map)
            record_poses.push_back({id, pose});
        const auto& native_rows = picture.surfaces;
        space_scope scope{};
        scope.roles = roles;
        scope.limits.page_reads = 32768;
        auto session_result = surface_session::open(std::move(lease), scope);
        const auto* session = std::get_if<std::unique_ptr<surface_session>>(&session_result);
        REQUIRE(session);
        surfaces.reserve(native_rows.size());
        for (const auto& descriptor : native_rows) {
            const auto id = descriptor.ground.id;
            const auto result = native_acquisition_surface(**session, id);
            const auto* surface = std::get_if<std::optional<effective_surface>>(&result);
            REQUIRE(surface);
            REQUIRE(*surface);
            auto& built = surfaces.emplace_back(surface->value_or(effective_surface{}));
            if (const auto found = surface_poses.find(id); found != surface_poses.end())
                built.pose = found->second;
        }
        const auto& raw_patches = root.patches();
        hashes.reserve(raw_patches.size());
        patches.reserve(raw_patches.size());
        for (const auto& patch : raw_patches) {
            const auto computed = surface_patch_digest(patch);
            const auto* hash = std::get_if<khaoz::worlddata::digest256>(&computed);
            REQUIRE(hash);
            const auto& text = hashes.emplace_back(hex_text(*hash));
            patches.push_back({&patch, text});
        }
        std::ranges::sort(patches, surface_detail::key_less{},
                          [](const effective_patch_input& patch) { return patch.patch->data().key; });
    }

    effective_source_input input() const noexcept { return {surfaces, patches, record_poses, digest, storeys}; }
};

space_scope request_scope(const std::vector<std::string>& row) {
    const auto corners = split(row[4], ',');
    const auto limits = split(row[5], ',');
    REQUIRE(corners.size() == 4);
    REQUIRE(limits.size() == 4);
    space_scope scope{};
    scope.minimum = {static_cast<float>(number_of<int>(corners[0])), static_cast<float>(number_of<int>(corners[1]))};
    scope.maximum = {static_cast<float>(number_of<int>(corners[2])), static_cast<float>(number_of<int>(corners[3]))};
    scope.min_y = -12.0F;
    scope.max_y = 24.0F;
    scope.roles = row[0] == "incidence" || row[0] == "cave-of-two-passes" || row[0].starts_with("way-")
                      ? std::span<const surface_role>(floor_role)
                      : std::span<const surface_role>(roles);
    scope.limits.candidate_patches = number_of<std::int32_t>(limits[0]);
    scope.limits.page_reads = number_of<std::int32_t>(limits[1]);
    scope.limits.record_reads = number_of<std::int32_t>(limits[2]);
    scope.limits.record_depth = number_of<std::int32_t>(limits[3]);
    return scope;
}

template <typename Source> std::string acquired(lattice_result<Source> built, const acquisition_request& request) {
    if (const auto* source = std::get_if<Source>(&built))
        return answer(acquire_effective(*source, request));
    if (const auto* refusal = std::get_if<khaoz::worlddata::map::refusal>(&built))
        return map_root_trace::refusal_row(*refusal);
    return "source geometry is not representable";
}

void compare(std::string_view fixture, std::size_t expected) {
    std::map<std::string, std::shared_ptr<const context_rows>, ordinal_less> contexts;
    for (const auto& line : lines_of("fixtures/map/effective-contexts.tsv")) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() == 6);
        contexts.emplace(row[0], std::make_shared<context_rows>(row));
    }
    map_trace::scratch_folder work;
    const auto tests = lines_of(fs::path("fixtures/map") / fixture);
    REQUIRE(tests.size() == expected);
    for (const auto& line : tests) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() == 7);
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        CAPTURE(row[3]);
        CAPTURE(row[4]);
        CAPTURE(row[5]);
        const auto& context = contexts.at(row[0]);
        const acquisition_request request{request_scope(row)};
        if (row[2] != "1") {
            CHECK(acquired(effective_source::build(context->input(), context), request) == row[6]);
            continue;
        }
        if (context->native == "-") {
            CHECK(acquired(map_leased_ground::composed(context->geometry->lease(), context->input(), context),
                           request) == row[6]);
            continue;
        }
        const auto folder = fs::path("fixtures/map/maps") / context->native;
        const auto map = [&] {
            if (row[1] != "1")
                return map_trace::opened(open_map::from_file(map_trace::text_of(folder / "whole.json")));
            if (row[3] == "-")
                return map_trace::opened(open_map::from_folder(map_trace::text_of(folder / "tiled")));
            const auto path = work.path / context->native;
            map_session::restore(path, map_session::files_of_map(context->native));
            map_session::damage(path, row[3]);
            return map_trace::opened(open_map::from_folder(map_trace::text_of(path)));
        }();
        CHECK(acquired(map_leased_ground::composed(map->lease(), context->input(), context), request) == row[6]);
    }
}

std::string support_text(const support_result& answer) {
    return std::to_string(static_cast<int>(answer.status())) + "," +
           std::string(answer.face ? answer.face->owner : std::string_view("-")) + "," + float_bits(answer.world_y) +
           "," + std::string(answer.space.value_or("-")) + "," + std::string(answer.witness.scoped_digest);
}

/// The window of a seat 2 m around its point, with the limit that the row names.
struct seat_window {
    static constexpr std::array ceilings{surface_role::ceiling, surface_role::paint_override};
    static constexpr std::array<std::string_view, 1> region{"region"};
    float_xz point;
    space_scope scope{};

    explicit seat_window(const std::vector<std::string>& row) {
        const auto corner = split(row[3], ',');
        REQUIRE(corner.size() == 2);
        point = {std::bit_cast<float>(static_cast<std::uint32_t>(std::stoul(corner[0], nullptr, 16))),
                 std::bit_cast<float>(static_cast<std::uint32_t>(std::stoul(corner[1], nullptr, 16)))};
        scope.minimum = {point.x - 2, point.z - 2};
        scope.maximum = {point.x + 2, point.z + 2};
        scope.roles = row[4] == "roles"    ? std::span<const surface_role>(ceilings)
                      : row[4] == "floors" ? std::span<const surface_role>(floor_role)
                                           : std::span<const surface_role>(roles);
        if (row[4] == "-,10")
            scope.max_y = 10.0F;
        if (row[4] == "-10,-")
            scope.min_y = -10.0F;
        if (row[4] == region.front())
            scope.space_ids = region;
    }
};

/// The reason of a refused membership with its span, patch, cell and state, or a dash when it names no span.
std::string refused_text(const membership_cold_observation& answer) {
    const auto& reason = answer.reason();
    if (!reason || !reason->detail.has(refusal_field::record_id))
        return "-";
    REQUIRE(reason->detail.has(refusal_field::patch));
    REQUIRE(reason->detail.has(refusal_field::slot_cell));
    REQUIRE(reason->patch_status);
    const auto& key = reason->detail.patch();
    return std::to_string(static_cast<int>(reason->detail.reason)) + "/" +
           std::string(reason->detail.record_id().view()) + "/" +
           key_text({key.surface_id.view(), key.slot_x, key.slot_z}) + "/" +
           std::to_string(reason->detail.slot_cell()) + "=" +
           std::to_string(static_cast<int>(filled(reason->patch_status)));
}

std::string seat_answer(const khaoz::fp::FpScope& fp, const composed_source& source,
                        const std::vector<std::string>& row) {
    constexpr float reach = 60;
    const seat_window window(row);
    const std::array<std::string_view, 1> hashes{row[1]};
    const auto acquired = acquire_effective(source, acquisition_request{window.scope, hashes});
    REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(acquired));
    const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(acquired)->view();
    const exact_point world{exact_annotation_value(window.point.x), {}, exact_annotation_value(window.point.z)};
    const membership_frame_point place{{}, window.point.x, 0, window.point.z};
    const membership_cold_view cold(view);
    const auto member = query_cold_membership(cold, place, world).observation;
    const auto named = select_support(cold, {place, "ground", {}, {}, 0, 0, {}}, true, world);
    const auto highest = select_support(cold, {place, {}, "yard", {}, reach, reach, {}}, false, world);
    std::string seated = "-";
    if (row[4] == "-")
        seated = support_text(sample_effective_support(fp, world, {"Space", {}, "yard", 0.0F, reach, reach},
                                                       {source, hashes, window.scope.limits, "seat", false})
                                  .result);
    const patch_key_view slot{"ledge", window.point.x < 0 ? -1 : 0, 0};
    const auto reads = join_rows(view.reads, ' ', [](const space_patch_read& read) {
        return key_text(read.key) + "=" + std::to_string(static_cast<int>(read.status));
    });
    return std::to_string(static_cast<int>(view.status)) + "|" + reads + "|" +
           (view.has_no_patch_in_window(slot, static_cast<std::uint8_t>(surface_role::support_floor)) ? "1" : "0") +
           "|" + std::to_string(static_cast<int>(member.status())) + "," + std::string(member.space.value_or("-")) +
           "," + join_rows(member.domain_keys, '/', [](std::string_view key) { return std::string(key); }) + "," +
           std::string(member.witness.scoped_digest) + "|" + refused_text(member) + "|" + support_text(named.result) +
           "|" + support_text(highest.result) + "|" + seated;
}

std::unique_ptr<acquisition_source> opened(const composed_source& source, const space_scope& scope) {
    auto session = source.open(scope);
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(session));
    return std::get<std::unique_ptr<acquisition_source>>(std::move(session));
}

/// A source that stops its search before one patch and names nothing that is unavailable.
class search_that_ends_early final : public acquisition_source {
  public:
    search_that_ends_early(std::unique_ptr<acquisition_source> source, patch_key_view unseen)
        : source_(std::move(source)), found_(source_->find()), reserved_(source_->reserved()) {
        REQUIRE(std::holds_alternative<acquisition_discovery>(found_.value));
        auto& found = std::get<acquisition_discovery>(found_.value).found;
        found.status = find_status::incomplete;
        REQUIRE(std::erase_if(found.patches, [&](const auto& row) { return row.key.view() == unseen; }) == 1);
        REQUIRE(std::erase_if(reserved_, [&](const auto& key) { return key.view() == unseen; }) == 1);
    }
    [[nodiscard]] std::string_view snapshot_id() const noexcept override { return source_->snapshot_id(); }
    [[nodiscard]] std::string_view root_sha256() const noexcept override { return source_->root_sha256(); }
    [[nodiscard]] acquisition_observation<acquisition_discovery> find() noexcept override { return std::move(found_); }
    [[nodiscard]] acquisition_observation<patch_answer> read(patch_key_view key) noexcept override {
        return source_->read(key);
    }
    [[nodiscard]] lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override {
        return source_->surface(id);
    }
    [[nodiscard]] lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override {
        return source_->incidents(key);
    }
    [[nodiscard]] lattice_result<std::span<const surface_incident_record>>
    over(const membership_rect& window) noexcept override {
        return source_->over(window);
    }
    [[nodiscard]] lattice_result<bool> meets(const surface_patch& patch) noexcept override {
        return source_->meets(patch);
    }
    [[nodiscard]] const acquisition_reservations& reserved() const noexcept override { return reserved_; }
    [[nodiscard]] std::int32_t pages_read() const noexcept override { return source_->pages_read(); }

  private:
    std::unique_ptr<acquisition_source> source_;
    acquisition_observation<acquisition_discovery> found_;
    acquisition_reservations reserved_;
};

bool finds_paint(const fs::path& file, std::string_view id, float_xz minimum, float_xz maximum,
                 std::optional<double> paint_x = {}) {
    const auto name = fs::path("fixtures/map/paint-search") / file;
    const auto map = map_trace::opened(open_map::from_file(map_trace::text_of(name)));
    auto lease = map->lease();
    auto surfaces = std::make_shared<std::vector<effective_surface>>();
    const auto* transforms = lease.picture().root->resource_transforms();
    for (const auto& surface : lease.picture().surfaces) {
        std::optional<space_pose> pose;
        if (transforms != nullptr)
            for (const auto& authored : transforms->rows()) {
                if (authored.kind != "Surface" || authored.owner_id != surface.ground.id)
                    continue;
                const auto& value = authored.pose;
                const auto x = paint_x && authored.owner_id == "painter" ? *paint_x : value.x;
                pose = space_pose{x, value.y, value.z, value.yaw_radians, value.scale};
                break;
            }
        const auto& target = surface.row->paint_target_surface_id;
        surfaces->push_back(
            {surface.ground, {}, pose, target ? std::optional<std::string_view>(*target) : std::nullopt});
    }
    constexpr std::string_view digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    auto built = map_leased_ground::composed(std::move(lease), {*surfaces, {}, {}, digest}, surfaces);
    REQUIRE(std::holds_alternative<composed_source>(built));
    constexpr std::array paint_roles{surface_role::support_floor, surface_role::paint_override};
    space_scope scope{{}, minimum, maximum, {}, {}, paint_roles, {}, {}};
    scope.limits.page_reads = 128;
    auto source = std::get<composed_source>(built).open(scope);
    REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(source));
    const auto found = std::get<std::unique_ptr<acquisition_source>>(source)->find();
    REQUIRE(std::holds_alternative<acquisition_discovery>(found.value));
    const auto& patches = std::get<acquisition_discovery>(found.value).found;
    REQUIRE(patches.status == find_status::complete);
    return std::ranges::any_of(patches.patches, [id](const patch_answer& patch) { return patch.key.surface_id == id; });
}

} // namespace

TEST_CASE("standalone paint uses the cells of the painted floor" * doctest::test_suite("map_effective")) {
    CHECK(finds_paint("soft-paint-floor-025.json", "a/paint", {-9.5F, -7}, {1.2F, 3}));
    CHECK(finds_paint("soft-paint-floor-100.json", "a/paint", {-9.5F, -7}, {1.2F, 3}));
    CHECK_FALSE(finds_paint("soft-paint-floor-025.json", "a/paint", {-9.5F, -7}, {0, 3}));
}

TEST_CASE("standalone paint without a pose is found at its painted floor" * doctest::test_suite("map_effective")) {
    for (const auto& line : lines_of("fixtures/map/paint-search/moved-paint-windows.tsv")) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 3);
        const auto label = split(fields[0], '-');
        REQUIRE(label.size() == 2);
        CAPTURE(fields[0]);
        const auto x = std::stof(fields[1]);
        const auto z = std::stof(fields[2]);
        CHECK(finds_paint("paint-on-moved-floor.json", label[0] + "-paint", {x - .125F, z - .125F},
                          {x + .125F, z + .125F}) == (label[1] == "moved"));
    }
}

TEST_CASE("coarse and fine paint both reach across fine soft ground" * doctest::test_suite("map_effective")) {
    CHECK(finds_paint("fine-paint-fade.json", "painter", {.75F, -.75F}, {1, -.25F}, 1.15));
    CHECK_FALSE(finds_paint("fine-paint-fade.json", "painter", {.75F, -.75F}, {1, -.25F}, 1.5));
    CHECK(finds_paint("fine-paint-fade.json", "coarse-painter", {10.25F, -.75F}, {10.5F, -.25F}));
}

TEST_CASE("effective and composed windows reproduce managed facts and rooms" * doctest::test_suite("map_effective")) {
    compare("effective-windows.tsv", 74);
}

TEST_CASE("seeded posed windows share allowances and facts" * doctest::test_suite("map_effective_seeds")) {
    compare("effective-window-seeds.tsv", 60);
}

TEST_CASE("composed discovery windows match the managed float halo" * doctest::test_suite("map_effective")) {
    const auto rows = lines_of("fixtures/map/effective-local-scopes.tsv");
    REQUIRE(rows.size() == 24);
    for (const auto& line : rows) {
        const auto fields = split(line, '\t');
        REQUIRE(fields.size() == 3);
        CAPTURE(fields[0]);
        const auto corners = split(fields[0], ',');
        const auto pose = read_pose(split(fields[1], ','));
        REQUIRE(corners.size() == 4);
        space_scope scope{};
        scope.minimum = {static_cast<float>(number_of<int>(corners[0])),
                         static_cast<float>(number_of<int>(corners[1]))};
        scope.maximum = {static_cast<float>(number_of<int>(corners[2])),
                         static_cast<float>(number_of<int>(corners[3]))};
        scope.min_y = -1.0F;
        scope.max_y = 3.0F;
        scope.roles = roles;
        const auto projected = composed_local_scope(scope, pose);
        const auto* local = std::get_if<space_scope>(&projected);
        REQUIRE(local);
        CHECK(local->frame == membership_frame{});
        const std::array values{float_bits(local->minimum.x),
                                float_bits(local->minimum.z),
                                float_bits(local->maximum.x),
                                float_bits(local->maximum.z),
                                local->min_y ? float_bits(*local->min_y) : "-",
                                local->max_y ? float_bits(*local->max_y) : "-"};
        CHECK(join_rows(values, ',', [](const auto& text) { return text; }) == fields[2]);
    }
}

TEST_CASE("seats beside a slot border match the managed support" * doctest::test_suite("map_effective")) {
    const auto rows = lines_of("fixtures/map/effective-seats.tsv");
    REQUIRE(rows.size() == 26);
    const khaoz::fp::FpScope fp;
    for (const auto& line : rows) {
        const auto row = split(line, '\t');
        REQUIRE(row.size() == 6);
        CAPTURE(row[0]);
        const auto context =
            std::make_shared<context_rows>(std::vector<std::string>{row[0], "", row[1], row[2], "-", "-"});
        const auto built = map_leased_ground::composed(context->geometry->lease(), context->input(), context);
        REQUIRE(std::holds_alternative<composed_source>(built));
        CHECK(seat_answer(fp, std::get<composed_source>(built), row) == row[5]);
    }
}

TEST_CASE("a search that ends early leaves the window incomplete" * doctest::test_suite("map_effective")) {
    const auto rows = lines_of("fixtures/map/effective-seats.tsv");
    // Only the empty slot beside a border names the floor.
    const std::array<std::pair<std::string_view, refusal_reason>, 2> seats{
        {{"west-under\t", refusal_reason::patch_unavailable},
         {"inside-under\t", refusal_reason::acquisition_incomplete}}};
    for (const auto& [name, reason] : seats) {
        CAPTURE(name);
        const auto line = std::ranges::find_if(rows, [&](const auto& text) { return text.starts_with(name); });
        REQUIRE(line != rows.end());
        const auto row = split(*line, '\t');
        const auto context =
            std::make_shared<context_rows>(std::vector<std::string>{row[0], "", row[1], row[2], "-", "-"});
        const auto built = map_leased_ground::composed(context->geometry->lease(), context->input(), context);
        REQUIRE(std::holds_alternative<composed_source>(built));
        const auto& source = std::get<composed_source>(built);
        const seat_window window(row);
        const exact_point world{exact_annotation_value(window.point.x), {}, exact_annotation_value(window.point.z)};
        for (const bool early : {false, true}) {
            CAPTURE(early);
            auto session = opened(source, window.scope);
            if (early)
                session = std::make_unique<search_that_ends_early>(std::move(session), patch_key_view{"ledge", 0, 0});
            const auto acquired = scoped_acquisition::acquire(*session, {window.scope});
            REQUIRE(std::holds_alternative<std::shared_ptr<const scoped_acquisition>>(acquired));
            const auto& view = std::get<std::shared_ptr<const scoped_acquisition>>(acquired)->view();
            CHECK(view.status == (early ? space_acquire_status::incomplete : space_acquire_status::complete));
            CHECK(view.witness.complete == !early);
            const membership_cold_view cold(view);
            const auto member = query_cold_membership(cold, {{}, window.point.x, 0, window.point.z}, world).observation;
            CHECK(member.status() == (early ? membership_status::missing_geometry : membership_status::resolved));
            CHECK((std::ranges::find(member.domain_keys, "porch") != member.domain_keys.end()) == !early);
            REQUIRE(member.reason().has_value() == early);
            if (early)
                CHECK(filled(member.reason()).detail.reason == reason);
            CHECK(refused_text(member) ==
                  (early && reason == refusal_reason::patch_unavailable
                       ? std::to_string(static_cast<int>(reason)) + "/porch/" + hex("ledge") + ",0,0/2048=2"
                       : "-"));
            if (early && reason == refusal_reason::acquisition_incomplete) {
                const std::array elsewhere{space_unavailable{"patch", {"ground", 9, 9}, surface_patch_status::missing}};
                auto named = view;
                named.unavailable = elsewhere;
                const membership_cold_view known(named);
                CHECK(
                    query_cold_membership(known, {{}, window.point.x, 0, window.point.z}, world).observation.status() ==
                    membership_status::resolved);
            }
        }
    }
}

TEST_CASE("incident records charge the shared metadata before returning a view" *
          doctest::test_suite("map_effective")) {
    for (const auto& line : lines_of("fixtures/map/effective-contexts.tsv")) {
        const auto row = split(line, '\t');
        if (row.front() != "incidence")
            continue;
        const auto context = std::make_shared<context_rows>(row);
        const auto source = effective_source::build(context->input(), context);
        REQUIRE(std::holds_alternative<effective_source>(source));
        REQUIRE_FALSE(context->patches.empty());
        const auto key = context->patches.front().patch->data().key;
        space_scope scope{};
        scope.minimum = {-1, -1};
        scope.maximum = {1, 1};
        scope.roles = roles;
        const auto budget = std::make_shared<surface_page_budget>(0);
        REQUIRE_FALSE(budget->before_metadata(static_cast<std::size_t>(surface_page_budget::ceiling(0))));
        auto session = std::get<effective_source>(source).open(scope, {.shared_budget = budget});
        REQUIRE(std::holds_alternative<std::unique_ptr<acquisition_source>>(session));
        const auto incidents = std::get<std::unique_ptr<acquisition_source>>(session)->incidents(key);
        REQUIRE(std::holds_alternative<refusal>(incidents));
        const auto& refused = std::get<refusal>(incidents);
        CHECK(refused.reason == refusal_reason::work_capacity_exceeded);
        CHECK(refused.budget().view() == "MaxPageMetadataChecks");
        CHECK(refused.actual_count() > refused.limit());
        return;
    }
    FAIL("The managed incidence fixture is required");
}
