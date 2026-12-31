#include "common/fp_scope.hpp"
#include "tiles_file_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_save_disk_model.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/region_file.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worlddata/tiles/region_things.hpp"

#include <algorithm>
#include <ostream>

namespace {

namespace test = khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using files::folder_part;

constexpr std::string_view old_west =
    R"({"rx":0,"rz":0,"planes":[null],"objects":[{"id":-9,"archetypeId":"old","x":1,"z":1,"plane":0,"rotation":0}],"markers":[]})";
constexpr std::string_view old_east =
    R"({"rx":1,"rz":0,"planes":[null],"objects":[{"id":-9,"archetypeId":"old","x":65,"z":1,"plane":0,"rotation":0}],"markers":[]})";
constexpr std::string_view new_west =
    R"({"rx":0,"rz":0,"planes":[null],"objects":[{"id":-9,"archetypeId":"new","x":1,"z":1,"plane":0,"rotation":0}],"markers":[]})";
constexpr std::string_view new_north =
    R"({"rx":0,"rz":1,"planes":[null],"objects":[{"id":-9,"archetypeId":"new","x":1,"z":65,"plane":0,"rotation":0}],"markers":[]})";
constexpr std::string_view retry_west =
    R"({"rx":0,"rz":0,"planes":[null],"objects":[{"id":-9,"archetypeId":"retry","x":1,"z":1,"plane":0,"rotation":0}],"markers":[]})";

constexpr std::u16string_view test_directory = u"model-world";
constexpr std::u16string_view manifest_file = u"world.json";
constexpr std::u16string_view west_file = u"r_0_0.json";
constexpr std::u16string_view east_file = u"r_1_0.json";
constexpr std::u16string_view north_file = u"r_0_1.json";
constexpr unsigned background_states = 32;

std::string digest_of(std::string_view text) { return digest_hex(sha256(std::as_bytes(std::span(text)))); }

std::u16string save_stage(std::u16string_view name, std::string_view bytes) {
    const auto digest = digest_of(bytes);
    return std::u16string(name) + u'.' + std::u16string(digest.begin(), digest.end()) + u".new";
}

std::string stored_manifest(bool next) {
    const auto first = next ? new_west : old_west;
    const auto second = next ? new_north : old_east;
    return std::string(R"({"formatVersion":1,"id":"model","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":")") +
           digest_of(first) + (next ? R"("},{"rx":0,"rz":1,"hash":")" : R"("},{"rx":1,"rz":0,"hash":")") +
           digest_of(second) + R"("}]})";
}

test::save_disk_image old_disk() {
    test::save_disk_image disk;
    disk.put(folder_part::root, manifest_file, stored_manifest(false));
    disk.put(folder_part::regions, west_file, old_west);
    disk.put(folder_part::regions, east_file, old_east);
    return disk;
}

test::product_input version_input(std::string_view west_id = "new") {
    auto input = test::empty_world();
    input.header.id = std::string("model");
    auto west = test::empty_region({0, 0});
    west.objects.push_back(test::stored_object(std::string(west_id), {1, 1, 0}));
    input.residents.push_back(std::move(west));
    auto north = test::empty_region({0, 1});
    north.objects.push_back(test::stored_object(std::string("new"), {1, 65, 0}));
    input.residents.push_back(std::move(north));
    return input;
}

prepared_commit prepare(const khaoz::fp::FpScope& scope, const version& world, test::save_disk_model& fs,
                        std::uint32_t flags = 0) {
    khaoz_tiles_save_version_input input{};
    input.flags = flags;
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    REQUIRE(prepare_version_save(scope, {world, test_directory, {}, files::durability::local_power_loss, input, {}, {}},
                                 fs, plan, refusal) == KHAOZ_OK);
    if (!plan)
        throw std::logic_error("Save preparation returned no plan");
    return std::move(*plan);
}

std::string read_text(auto& fs, folder_part part, std::u16string_view name) {
    const auto read = fs.read(part, engine_file_name(name), {file_limits::manifest_bytes});
    const auto* file = std::get_if<files::file_bytes>(&read);
    return file ? std::string(file_byte_text(file->bytes)) : std::string{};
}

enum class disk_world : std::uint8_t { absent, empty, previous, next, retry, incomplete };

bool region_loads(const khaoz::fp::FpScope& scope, const test::save_disk_image& disk, const manifest_region& row,
                  std::int32_t planes, std::string_view expected_bytes) {
    const region_coord key{row.rx, row.rz};
    const auto normal = key.rz == 1 ? north_file : key.rx == 1 ? east_file : west_file;
    const auto stage = save_stage(normal, expected_bytes);
    verified_region_file selected;
    refusal_detail refusal;
    const auto attempt = [&](region_file_name candidate, verified_region_file& file, refusal_detail&) {
        const auto name = candidate == region_file_name::staged ? std::u16string_view(stage) : normal;
        auto result = disk.read(folder_part::regions, engine_file_name(name), {file_limits::region_bytes});
        auto* read = std::get_if<files::file_bytes>(&result);
        if (!read || digest_hex(sha256(read->bytes)) != file_text(*row.hash))
            return static_cast<khaoz_status>(KHAOZ_ERROR_INVALID_ARGUMENT);
        file.bytes = std::move(read->bytes);
        return static_cast<khaoz_status>(KHAOZ_OK);
    };
    if (select_region_file(true, selected, refusal, attempt) != KHAOZ_OK ||
        file_byte_text(selected.bytes) != expected_bytes)
        return false;
    region_block decoded;
    return decode_region_body(scope, {file_byte_text(selected.bytes), "model-region", key, true}, planes, decoded,
                              refusal) == KHAOZ_OK;
}

disk_world load_disk(const khaoz::fp::FpScope& scope, const test::save_disk_image& disk) {
    const auto bytes = read_text(disk, folder_part::root, manifest_file);
    if (bytes.empty())
        return disk.visible_root.entries().contains(manifest_file) ? disk_world::incomplete : disk_world::absent;
    manifest opened;
    refusal_detail refusal;
    if (parse_manifest(scope, {manifest_input_tag::original, bytes, "model-manifest", true}, opened, refusal) !=
            KHAOZ_OK ||
        !opened.id || file_text(*opened.id) != "model" || opened.plane_count != 1)
        return disk_world::incomplete;
    if (opened.known.empty())
        return disk_world::empty;
    if (opened.known.size() != 2)
        return disk_world::incomplete;
    const auto* west = opened.find_region(0, 0);
    if (!west || !west->hash)
        return disk_world::incomplete;
    const bool next = opened.find_region(0, 1) != nullptr;
    const bool retry = next && file_text(required_row(west->hash)) == digest_of(retry_west);
    const auto expected_west = retry ? retry_west : (next ? new_west : old_west);
    const auto* second = next ? opened.find_region(0, 1) : opened.find_region(1, 0);
    if (!second || !second->hash || !region_loads(scope, disk, *west, opened.plane_count, expected_west) ||
        !region_loads(scope, disk, *second, opened.plane_count, next ? new_north : old_east))
        return disk_world::incomplete;
    if (retry)
        return disk_world::retry;
    return next ? disk_world::next : disk_world::previous;
}

bool complete_world(disk_world actual, disk_world starting) noexcept {
    return actual == starting || actual == disk_world::next;
}

khaoz_tiles_save_outcome commit(const prepared_commit& plan, test::save_disk_model& fs) {
    const auto reply = commit_files(plan, fs);
    if (reply.refusal.detail)
        REQUIRE(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);
    return static_cast<khaoz_tiles_save_outcome>(reply.outcome);
}

template <class Visit> bool each_power_cut(const test::save_disk_image& disk, const Visit& visit) {
    const auto optional = disk.optional_writeback();
    for (unsigned background = 0; background < background_states; ++background) {
        if ((background & ~optional) != 0)
            continue;
        if (!visit(disk.power_cut(background)))
            return false;
        if ((background & (2U | 4U)) != 0)
            continue;
        // Test single edits and pairs without splitting a rename into independent names.
        for (std::size_t first = 0; first < disk.pending_names.size(); ++first) {
            const std::array single{first};
            if (!visit(disk.power_cut(background, std::span<const std::size_t>(single))))
                return false;
            for (std::size_t second = first + 1; second < disk.pending_names.size(); ++second) {
                const std::array pair{first, second};
                if (!visit(disk.power_cut(background, std::span<const std::size_t>(pair))))
                    return false;
            }
        }
    }
    return true;
}

bool all_power_cuts_load(const khaoz::fp::FpScope& scope, const test::save_disk_image& disk, disk_world starting) {
    return each_power_cut(disk, [&](const auto& cut) { return complete_world(load_disk(scope, cut), starting); });
}

bool published_manifest_survives(const test::save_disk_image& disk, const prepared_commit& plan) {
    test::save_disk_model persisted(disk.power_cut(0), {}, false);
    return read_text(persisted, folder_part::root, manifest_file) == file_byte_text(plan.next.capture->bytes);
}

void prove_second_save(const khaoz::fp::FpScope& scope, const version& world, test::save_disk_image disk,
                       disk_world starting, disk_world destination = disk_world::next) {
    const auto inherited = load_disk(scope, disk);
    REQUIRE(complete_world(inherited, starting));
    disk.visible_parents = 3;
    test::save_disk_model retry(std::move(disk));
    const auto plan = prepare(scope, world, retry);
    REQUIRE(commit(plan, retry) == KHAOZ_TILES_SAVE_SAVED);
    CHECK(load_disk(scope, retry.disk.power_cut(0)) == destination);
    CHECK(published_manifest_survives(retry.disk, plan));
    REQUIRE_FALSE(retry.events.empty());
    const auto accepted = [&](const auto& image) {
        const auto loaded = load_disk(scope, image);
        return loaded == starting || loaded == inherited || loaded == destination;
    };
    for (const auto& event : retry.events) {
        CHECK(accepted(event.disk));
        CHECK(each_power_cut(event.disk, accepted));
    }
}

void prove_first_save(const khaoz::fp::FpScope& scope, const version& world, test::save_disk_image disk,
                      const version* alternate = nullptr) {
    const auto starting = load_disk(scope, disk);
    REQUIRE(starting != disk_world::incomplete);
    disk.visible_parents = 3;
    test::save_disk_model fs(std::move(disk));
    const auto plan = prepare(scope, world, fs);
    REQUIRE(commit(plan, fs) == KHAOZ_TILES_SAVE_SAVED);
    REQUIRE_FALSE(fs.events.empty());
    CHECK(load_disk(scope, fs.disk.power_cut(0)) == disk_world::next);
    const auto& retry = alternate ? *alternate : world;
    const auto wanted = alternate ? disk_world::retry : disk_world::next;
    for (const auto& event : fs.events) {
        CAPTURE(static_cast<int>(event.kind));
        CHECK(complete_world(load_disk(scope, event.disk), starting));
        prove_second_save(scope, retry, event.disk, starting, wanted);
        CHECK(each_power_cut(event.disk, [&](auto restarted) {
            if (!complete_world(load_disk(scope, restarted), starting))
                return false;
            prove_second_save(scope, retry, std::move(restarted), starting, wanted);
            return true;
        }));
    }
}

TEST_CASE("A stop and a second stop preserve the complete revision selected by the manifest" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    REQUIRE(authored.snapshot);

    SUBCASE("A clean world has a changed region, a new region and a removal") {
        prove_first_save(scope, *authored.snapshot, old_disk());
    }
    SUBCASE("Only a stage can serve a region and a different stage is damaged") {
        auto disk = old_disk();
        disk.put(folder_part::root, manifest_file, stored_manifest(true));
        disk.put(folder_part::regions, save_stage(west_file, new_west), new_west);
        disk.put(folder_part::regions, save_stage(north_file, new_north), new_north);
        disk.put(folder_part::regions, save_stage(north_file, old_east), "bad stage");
        disk.unreadable_inodes.emplace(disk.visible_region_names.entries().at(std::u16string(west_file)));
        prove_first_save(scope, *authored.snapshot, std::move(disk));
    }
    SUBCASE("No world exists through each partial creation of its folder") {
        for (unsigned parents = 0; parents <= 3; ++parents) {
            test::save_disk_image disk;
            disk.visible_parents = disk.durable_parents = parents;
            prove_first_save(scope, *authored.snapshot, std::move(disk));
        }
    }
    SUBCASE("An existing empty world retries with different region content") {
        test::save_disk_image disk;
        disk.put(folder_part::root, manifest_file, R"({"formatVersion":1,"id":"model","planeCount":1})");
        test::product_document retry_document;
        const auto retry = retry_document.publish(version_input("retry"));
        REQUIRE(retry.snapshot);
        prove_first_save(scope, *authored.snapshot, std::move(disk), retry.snapshot.get());
    }
}

TEST_CASE("A cached stage from a failed writeback is replaced by a durable fresh file" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    auto disk = old_disk();
    const auto stale = save_stage(west_file, new_west);
    disk.put(folder_part::regions, stale, new_west, "failed data block");
    test::save_disk_model fs(disk);
    const auto plan = prepare(scope, *authored.snapshot, fs);
    REQUIRE(commit(plan, fs) == KHAOZ_TILES_SAVE_SAVED);
    CHECK(load_disk(scope, fs.disk.power_cut(0)) == disk_world::next);

    const auto first_flush = std::ranges::find_if(fs.events, [](const auto& event) {
        return event.kind == save_file_step::flush_file && event.folder == folder_part::regions;
    });
    REQUIRE(first_flush != fs.events.end());
    const auto flush_at = static_cast<std::size_t>(first_flush - fs.events.begin()) + 1;
    test::save_disk_model failed_writeback(disk, {flush_at, test::save_disk_fault::effect::failed_writeback, true});
    CHECK(commit(plan, failed_writeback) == KHAOZ_TILES_SAVE_REFUSED);
    CHECK(read_text(failed_writeback, folder_part::regions, first_flush->source) == new_west);
    const auto scratch = engine_file_name(first_flush->source);
    REQUIRE_FALSE(failed_writeback
                      .execute({save_file_step::flush_file, folder_part::regions, &scratch, nullptr,
                                files::durability::process_exit},
                               {})
                      .failure);
    test::save_disk_model after_cut(failed_writeback.disk.power_cut(4));
    CHECK(read_text(after_cut, folder_part::regions, first_flush->source).empty());
    prove_second_save(scope, *authored.snapshot, std::move(failed_writeback.disk), disk_world::previous);

    const auto replace = std::ranges::find_if(fs.events, [&](const auto& event) {
        const auto& regions = event.disk.visible_region_names.entries();
        return event.kind == save_file_step::replace_stage && regions.contains(stale) &&
               regions.at(stale) != disk.visible_region_names.entries().at(stale);
    });
    REQUIRE(replace != fs.events.end());
    const auto index = static_cast<std::size_t>(replace - fs.events.begin()) + 1;
    test::save_disk_model reused(std::move(disk), {index, test::save_disk_fault::effect::reuse_stage});
    const auto name = engine_file_name(stale);
    REQUIRE_FALSE(
        reused
            .execute(
                {save_file_step::flush_file, folder_part::regions, &name, nullptr, files::durability::process_exit}, {})
            .failure);
    auto reuse_fault = reused.disk;
    test::save_disk_model faulty(std::move(reuse_fault), {index, test::save_disk_fault::effect::reuse_stage});
    REQUIRE(commit(plan, faulty) == KHAOZ_TILES_SAVE_SAVED);
    CHECK(load_disk(scope, faulty.disk.power_cut(0)) == disk_world::incomplete);
}

TEST_CASE("Save outcomes distinguish a refused write, uncertain publication and committed cleanup" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    const auto witness = old_disk();
    test::save_disk_model control(witness);
    const auto plan = prepare(scope, *authored.snapshot, control);
    REQUIRE(commit(plan, control) == KHAOZ_TILES_SAVE_SAVED);

    save_file_step operation{};
    folder_part folder = folder_part::regions;
    auto expected = KHAOZ_TILES_SAVE_REFUSED;
    auto problem = test::save_disk_fault::effect::disk_full;
    bool directory_diagnostic = false;
    SUBCASE("There is no space for an initial payload write") { operation = save_file_step::write; }
    SUBCASE("There is no space to flush a staged payload") { operation = save_file_step::flush_file; }
    SUBCASE("The refused pre-publication directory flush names that directory") {
        operation = save_file_step::flush_directory;
        directory_diagnostic = true;
    }
    SUBCASE("The staging rename took effect before reporting an error") {
        operation = save_file_step::replace_stage;
        problem = test::save_disk_fault::effect::after_rename;
    }
    SUBCASE("The published manifest cannot be flushed") {
        operation = save_file_step::flush_file;
        folder = folder_part::root;
        expected = KHAOZ_TILES_SAVE_UNCERTAIN;
    }
    SUBCASE("The manifest rename took effect before reporting an error") {
        operation = save_file_step::replace_manifest;
        folder = folder_part::root;
        problem = test::save_disk_fault::effect::after_rename;
        expected = KHAOZ_TILES_SAVE_UNCERTAIN;
    }
    SUBCASE("A Windows-style open handle prevents promotion") {
        operation = save_file_step::promote_region;
        problem = test::save_disk_fault::effect::sharing_violation;
        expected = KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS;
    }
    SUBCASE("A Windows-style open handle prevents a removal") {
        operation = save_file_step::remove;
        problem = test::save_disk_fault::effect::sharing_violation;
        expected = KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS;
    }
    const auto event = std::ranges::find_if(control.events, [&](const auto& item) {
        return item.kind == operation && item.folder == folder &&
               (operation != save_file_step::flush_file || folder != folder_part::root || item.source == manifest_file);
    });
    REQUIRE(event != control.events.end());
    const auto index = static_cast<std::size_t>(event - control.events.begin()) + 1;
    test::save_disk_model disk(witness, {index, problem});
    const auto reply = commit_files(plan, disk);
    CHECK(reply.outcome == static_cast<std::uint32_t>(expected));
    if (directory_diagnostic) {
        CHECK(reply.refusal.detail != 0);
        if (reply.refusal.detail) {
            const auto directory = std::filesystem::path(test_directory) / "regions";
            CHECK(test::file_refusal_text(reply.refusal, KHAOZ_TILES_FIELD_SOURCE) == directory.string());
        }
    }
    if (reply.refusal.detail)
        CHECK(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);
    CHECK(all_power_cuts_load(scope, disk.disk, disk_world::previous));
    if (expected == KHAOZ_TILES_SAVE_SAVED_WITH_LEFTOVERS)
        CHECK(load_disk(scope, disk.disk.power_cut(0)) == disk_world::next);
    if (expected == KHAOZ_TILES_SAVE_REFUSED) {
        CHECK(load_disk(scope, disk.disk) == disk_world::previous);
        CHECK_FALSE(disk.disk.visible_region_names.entries().contains(save_stage(west_file, new_west)));
    }
}

class manifest_replaced_while_staging final : public save_file_ops {
  public:
    explicit manifest_replaced_while_staging(test::save_disk_image initial) : model(std::move(initial), {}, false) {}

    save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept override {
        const auto answer = model.execute(step, bytes);
        try {
            if (!answer.failure && step.kind == save_file_step::seal_file && step.folder == folder_part::root)
                model.disk.put(folder_part::root, manifest_file, external);
        } catch (...) {
            return {files::rename_effect::unchanged,
                    files::error{files::io_reason::out_of_memory, files::operation::write, 0, {}, {}}};
        }
        return answer;
    }

    files::result<files::file_bytes> read(folder_part part, const files::entry_name& name,
                                          files::read_limit limit) noexcept override {
        return model.read(part, name, limit);
    }

    files::outcome visit(folder_part part,
                         const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept override {
        return model.visit(part, entry);
    }

    const std::string external = stored_manifest(false) + "\n";
    test::save_disk_model model;
};

TEST_CASE("The publication recheck catches a manifest replaced while payloads were staged" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    manifest_replaced_while_staging fs(old_disk());
    const auto plan = prepare(scope, *authored.snapshot, fs.model);
    const auto reply = commit_files(plan, fs);
    REQUIRE(reply.refusal.detail != 0);
    CHECK(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_REFUSED));
    CHECK(reply.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK));
    CHECK(test::file_refusal_text(reply.refusal, KHAOZ_TILES_FIELD_EXPECTED_HASH) == digest_of(stored_manifest(false)));
    CHECK(test::file_refusal_text(reply.refusal, KHAOZ_TILES_FIELD_ACTUAL_HASH) == digest_of(fs.external));
    CHECK(read_text(fs.model, folder_part::root, manifest_file) == fs.external);
    CHECK_FALSE(fs.model.disk.visible_root.entries().contains(plan.manifest_scratch.text()));
    CHECK(read_text(fs.model, folder_part::regions, save_stage(west_file, new_west)) == new_west);
    CHECK(read_text(fs.model, folder_part::regions, save_stage(north_file, new_north)) == new_north);
    CHECK(load_disk(scope, fs.model.disk) == disk_world::previous);
    CHECK(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);
}

TEST_CASE("An uncertain replacement can retain a home region only when both candidates agree" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    const auto initial = old_disk();
    test::save_disk_model control(initial);
    constexpr auto replace_flags = std::uint32_t{KHAOZ_TILES_SAVE_HOME} | std::uint32_t{KHAOZ_TILES_SAVE_REPLACE} |
                                   std::uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN};
    const auto first = prepare(scope, *authored.snapshot, control, replace_flags);
    REQUIRE(commit(first, control) == KHAOZ_TILES_SAVE_SAVED);
    const auto publication = std::ranges::find_if(
        control.events, [](const auto& event) { return event.kind == save_file_step::replace_manifest; });
    REQUIRE(publication != control.events.end());
    const auto position = static_cast<std::size_t>(publication - control.events.begin()) + 1;

    auto fault = test::save_disk_fault::effect::unknown_unapplied;
    auto selected = disk_world::previous;
    SUBCASE("The attempt never became visible") {}
    SUBCASE("The attempted manifest already selects the new regions") {
        fault = test::save_disk_fault::effect::unknown_applied;
        selected = disk_world::next;
    }
    test::save_disk_model interrupted(initial, {position, fault});
    REQUIRE(commit(first, interrupted) == KHAOZ_TILES_SAVE_UNCERTAIN);
    REQUIRE(load_disk(scope, interrupted.disk) == selected);

    khaoz_tiles_save_version_input retry{};
    retry.flags = std::uint32_t{KHAOZ_TILES_SAVE_HOME} | std::uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN} |
                  std::uint32_t{KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN};
    retry.baseline = first.previous.revision;
    retry.uncertain = first.next.revision;
    const save_plan_request input{*authored.snapshot,
                                  test_directory,
                                  {},
                                  files::durability::local_power_loss,
                                  retry,
                                  &required_row(first.previous.content),
                                  &required_row(first.next.content)};
    test::save_disk_model resumed(std::move(interrupted.disk));
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    REQUIRE(prepare_version_save(scope, input, resumed, plan, refusal) == KHAOZ_OK);
    const auto& prepared = required_row(plan);
    REQUIRE(commit(prepared, resumed) == KHAOZ_TILES_SAVE_SAVED);
    CHECK(load_disk(scope, resumed.disk.power_cut(0)) == disk_world::next);
    const auto wrote_west = std::ranges::any_of(resumed.events, [](const auto& event) {
        return event.kind == save_file_step::write && event.source.starts_with(u"r_0_0.json.");
    });
    CHECK(wrote_west == (selected == disk_world::previous));
}

TEST_CASE("A home save writes only the edited region and reads the retained raw payload once" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    auto input = version_input();
    auto east = test::empty_region({1, 0});
    east.objects.push_back(test::stored_object(std::string("old"), {65, 1, 0}));
    input.residents.back() = std::move(east);
    test::product_document document;
    const auto authored = document.publish(input);

    auto initial = old_disk();
    const auto raw_east = std::string(old_east) + '\n';
    initial.put(folder_part::regions, east_file, raw_east);
    auto manifest_bytes = stored_manifest(false);
    const auto old_hash = digest_of(old_east);
    const auto east_hash_at = manifest_bytes.find(old_hash);
    REQUIRE(east_hash_at != std::string::npos);
    manifest_bytes.replace(east_hash_at, old_hash.size(), digest_of(raw_east));
    initial.put(folder_part::root, manifest_file, manifest_bytes);

    const khaoz_tiles_region_coord changed{0, 0};
    khaoz_tiles_save_version_input save{};
    save.flags = std::uint32_t{KHAOZ_TILES_SAVE_HOME} | std::uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN};
    save.changed = &changed;
    save.changed_count = 1;
    save.baseline.state = KHAOZ_TILES_REVISION_PRESENT;
    const auto hash = sha256(std::as_bytes(std::span(manifest_bytes)));
    std::ranges::transform(hash, save.baseline.digest.bytes,
                           [](std::byte byte) { return std::to_integer<std::uint8_t>(byte); });
    test::save_disk_model fs(std::move(initial));
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    REQUIRE(prepare_version_save(
                scope, {*authored.snapshot, test_directory, {}, files::durability::local_power_loss, save, {}, {}}, fs,
                plan, refusal) == KHAOZ_OK);
    const auto& prepared = required_row(plan);
    REQUIRE(commit(prepared, fs) == KHAOZ_TILES_SAVE_SAVED);

    const auto retained_reads = std::ranges::count_if(
        fs.reads, [](const auto& read) { return read.first == folder_part::regions && read.second == east_file; });
    const auto payload_writes = std::ranges::count_if(fs.events, [](const auto& event) {
        return event.kind == save_file_step::write && event.folder == folder_part::regions;
    });
    CHECK(retained_reads == 1);
    CHECK(payload_writes == 1);
    CHECK(read_text(fs, folder_part::regions, east_file) == raw_east);
    CHECK(read_text(fs, folder_part::regions, west_file) == new_west);
    CHECK(published_manifest_survives(fs.disk, prepared));
}

TEST_CASE("A copy reuses byte-identical target regions even when all resident regions are listed" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    auto input = version_input();
    auto east = test::empty_region({1, 0});
    east.objects.push_back(test::stored_object(std::string("old"), {65, 1, 0}));
    input.residents.back() = std::move(east);
    test::product_document document;
    const auto authored = document.publish(input);
    auto target = old_disk();
    bool damaged = false;
    SUBCASE("The unchanged region's file matches its manifest") {}
    SUBCASE("The unchanged region's file is damaged") {
        target.put(folder_part::regions, east_file, "damaged bytes");
        damaged = true;
    }
    const std::array<khaoz_tiles_region_coord, 2> changed{{{0, 0}, {1, 0}}};
    khaoz_tiles_save_version_input save{};
    save.changed = changed.data();
    save.changed_count = static_cast<std::uint32_t>(changed.size());
    test::save_disk_model fs(std::move(target));
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    REQUIRE(prepare_version_save(
                scope, {*authored.snapshot, test_directory, {}, files::durability::local_power_loss, save, {}, {}}, fs,
                plan, refusal) == KHAOZ_OK);
    REQUIRE(commit(required_row(plan), fs) == KHAOZ_TILES_SAVE_SAVED);
    const auto payload_writes = std::ranges::count_if(fs.events, [](const auto& event) {
        return event.kind == save_file_step::write && event.folder == folder_part::regions;
    });
    const auto manifest_writes = std::ranges::count_if(fs.events, [](const auto& event) {
        return event.kind == save_file_step::write && event.folder == folder_part::root;
    });
    CHECK(payload_writes == (damaged ? 2 : 1));
    CHECK(manifest_writes == 1);
    CHECK(read_text(fs, folder_part::regions, west_file) == new_west);
    CHECK(read_text(fs, folder_part::regions, east_file) == old_east);
}

TEST_CASE("A forced equal-content rewrite keeps the verified region throughout stage replacement" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    test::save_disk_image initial;
    initial.put(folder_part::root, manifest_file, stored_manifest(true));
    initial.put(folder_part::regions, west_file, new_west);
    initial.put(folder_part::regions, north_file, new_north);
    initial.put(folder_part::regions, save_stage(west_file, new_west), new_west, "failed data block");
    test::save_disk_model fs(initial);
    const auto plan = prepare(scope, *authored.snapshot, fs, KHAOZ_TILES_SAVE_FORCE);
    REQUIRE(commit(plan, fs) == KHAOZ_TILES_SAVE_SAVED);
    REQUIRE_FALSE(fs.events.empty());
    CHECK(read_text(fs, folder_part::regions, west_file) == new_west);
    CHECK(published_manifest_survives(fs.disk, plan));
    for (const auto& event : fs.events)
        CHECK(all_power_cuts_load(scope, event.disk, disk_world::next));

    const auto seal = std::ranges::find_if(fs.events, [](const auto& event) {
        return event.folder == folder_part::root && event.kind == save_file_step::seal_file;
    });
    REQUIRE(seal != fs.events.end());
    const auto index = static_cast<std::size_t>(seal - fs.events.begin()) + 1;
    test::save_disk_model refused(std::move(initial), {index, test::save_disk_fault::effect::disk_full});
    CHECK(commit(plan, refused) == KHAOZ_TILES_SAVE_REFUSED);
    CHECK_FALSE(refused.disk.visible_root.entries().contains(plan.manifest_scratch.text()));
    CHECK(read_text(refused, folder_part::regions, save_stage(west_file, new_west)) == new_west);
    CHECK(all_power_cuts_load(scope, refused.disk, disk_world::next));
}

using visible_files = std::map<std::u16string, std::vector<std::byte>>;

visible_files visible_contents(const test::save_disk_image& disk) {
    visible_files files;
    for (const auto& [name, inode] : disk.visible_root.entries())
        files.emplace(name, disk.payloads.at(inode).cached_bytes());
    for (const auto& [name, inode] : disk.visible_region_names.entries())
        files.emplace(u"regions/" + name, disk.payloads.at(inode).cached_bytes());
    return files;
}

TEST_CASE("A refused save removes its own scratch files and unselected stages" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    auto initial = old_disk();
    auto recovered = visible_contents(initial);
    SUBCASE("A complete world") {}
    SUBCASE("The first save has no prior manifest") {
        initial = {};
        initial.visible_parents = 3;
        recovered.clear();
    }
    SUBCASE("A selected stage needed recovery") {
        initial.put(folder_part::regions, west_file, "damaged normal file");
        initial.put(folder_part::regions, save_stage(west_file, old_west), old_west);
    }

    const auto original = visible_contents(initial);
    test::save_disk_model control(initial);
    const auto plan = prepare(scope, *authored.snapshot, control);
    REQUIRE(commit(plan, control) == KHAOZ_TILES_SAVE_SAVED);
    REQUIRE_FALSE(control.events.empty());

    std::size_t refused = 0;
    for (std::size_t index = 1; index <= control.events.size(); ++index) {
        CAPTURE(index);
        test::save_disk_model faulted(initial, {index, test::save_disk_fault::effect::disk_full});
        if (commit(plan, faulted) == KHAOZ_TILES_SAVE_REFUSED) {
            ++refused;
            const auto after = visible_contents(faulted.disk);
            CHECK((after == original || after == recovered));
            CHECK(complete_world(load_disk(scope, faulted.disk), load_disk(scope, initial)));
        }
    }
    CHECK(refused > 0);

    const auto manifest_seal = std::ranges::find_if(control.events, [](const auto& event) {
        return event.folder == folder_part::root && event.kind == save_file_step::seal_file;
    });
    REQUIRE(manifest_seal != control.events.end());
    const auto sealed_at = static_cast<std::size_t>(manifest_seal - control.events.begin()) + 1;
    auto restarting = initial;
    for (unsigned attempt = 0; attempt < 3; ++attempt) {
        test::save_disk_model fs(restarting);
        const auto prepared = prepare(scope, *authored.snapshot, fs);
        REQUIRE(commit(prepared, fs) == KHAOZ_TILES_SAVE_SAVED);
        const auto seal = std::ranges::find_if(fs.events, [](const auto& event) {
            return event.folder == folder_part::root && event.kind == save_file_step::seal_file;
        });
        REQUIRE(seal != fs.events.end());
        const auto seal_at = static_cast<std::size_t>(seal - fs.events.begin()) + 1;
        test::save_disk_model failed_attempt(std::move(restarting),
                                             {seal_at, test::save_disk_fault::effect::disk_full});
        REQUIRE(commit(prepared, failed_attempt) == KHAOZ_TILES_SAVE_REFUSED);
        CHECK(visible_contents(failed_attempt.disk) == recovered);
        restarting = std::move(failed_attempt.disk);
    }

    test::save_disk_model blocked(initial, {sealed_at, test::save_disk_fault::effect::disk_full, true});
    const auto reply = commit_files(plan, blocked);
    REQUIRE(reply.refusal.detail);
    CHECK(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_REFUSED));
    const auto disk_full_code = static_cast<std::int64_t>(files::io_reason::disk_full) + 1;
    CHECK(test::file_refusal_number<std::int64_t>(reply.refusal, KHAOZ_TILES_FIELD_FILE_SYSTEM_ERROR) ==
          disk_full_code);
    CHECK(test::file_refusal_text(reply.refusal, KHAOZ_TILES_FIELD_SOURCE).ends_with(".tmp"));
    CHECK(blocked.disk.visible_root.entries().contains(plan.manifest_scratch.text()));
    CHECK(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);
}

bool completed_cleanup_survives(const khaoz::fp::FpScope& scope, const test::save_disk_image& disk, bool removes_east) {
    test::save_disk_model persisted(disk.power_cut(0), {}, false);
    return load_disk(scope, persisted.disk) == disk_world::next &&
           read_text(persisted, folder_part::regions, west_file) == new_west &&
           read_text(persisted, folder_part::regions, north_file) == new_north &&
           (!removes_east || read_text(persisted, folder_part::regions, east_file).empty());
}

TEST_CASE("Removing each save barrier produces a power-cut witness or a redundant barrier" *
          doctest::test_suite("tiles_save_model")) {
    const khaoz::fp::FpScope scope;
    test::product_document document;
    const auto authored = document.publish(version_input());
    test::save_disk_image initial;
    auto starting = disk_world::previous;
    bool recovering = false;
    SUBCASE("Replace a clean world") { initial = old_disk(); }
    SUBCASE("Publish the first manifest in a new folder") {
        initial.visible_parents = 3;
        starting = disk_world::absent;
    }
    SUBCASE("Finish a published generation after a stop before its manifest barrier") {
        initial = old_disk();
        auto before = initial.durable_root;
        initial.put(folder_part::root, manifest_file, stored_manifest(true));
        initial.put(folder_part::regions, save_stage(west_file, new_west), new_west);
        initial.put(folder_part::regions, save_stage(north_file, new_north), new_north);
        initial.durable_root = std::move(before);
        recovering = true;
    }
    test::save_disk_model control(initial);
    const auto plan = prepare(scope, *authored.snapshot, control);
    REQUIRE(commit(plan, control) == KHAOZ_TILES_SAVE_SAVED);
    REQUIRE(load_disk(scope, control.disk.power_cut(0)) == disk_world::next);

    bool published = false;
    bool staged = false;
    bool recovered = false;
    std::size_t checked = 0;
    for (std::size_t index = 0; index < control.events.size(); ++index) {
        const auto& event = control.events[index];
        published = published || event.kind == save_file_step::replace_manifest;
        staged = staged || event.kind == save_file_step::replace_stage;
        recovered = recovered || event.kind == save_file_step::promote_region;
        if (event.kind != save_file_step::flush_file && event.kind != save_file_step::flush_directory)
            continue;
        CAPTURE(index);
        CAPTURE(static_cast<int>(event.kind));
        CAPTURE(static_cast<int>(event.folder));
        ++checked;
        test::save_disk_model faulty(initial, {index + 1, test::save_disk_fault::effect::no_flush});
        REQUIRE(commit(plan, faulty) == KHAOZ_TILES_SAVE_SAVED);
        const bool broken_world = std::ranges::any_of(
            faulty.events, [&](const auto& cut) { return !all_power_cuts_load(scope, cut.disk, starting); });
        const bool lost_commit = !published_manifest_survives(faulty.disk, plan);
        const bool lost_cleanup = !completed_cleanup_survives(scope, faulty.disk, !recovering);
        const bool payload = event.kind == save_file_step::flush_file && event.source != manifest_file;
        const bool published_root =
            published && event.kind == save_file_step::flush_directory && event.folder == folder_part::root;
        const bool stage_names = !published && staged && event.kind == save_file_step::flush_directory &&
                                 event.folder == folder_part::regions;
        const bool first_directories = starting == disk_world::absent && !published &&
                                       event.kind == save_file_step::flush_directory &&
                                       event.folder != folder_part::regions;
        const bool recovery_root = recovering && !recovered && !published &&
                                   event.kind == save_file_step::flush_directory && event.folder == folder_part::root;
        const bool recovery_cleanup = recovering && recovered && !published &&
                                      event.kind == save_file_step::flush_directory &&
                                      event.folder == folder_part::regions;
        const bool cleanup = !recovering && published && event.kind == save_file_step::flush_directory &&
                             event.folder == folder_part::regions;
        const bool needed = payload || published_root || stage_names || first_directories || recovery_root ||
                            recovery_cleanup || cleanup;
        CHECK((broken_world || lost_commit || lost_cleanup) == needed);
    }
    CHECK(checked > 0);
}

} // namespace
