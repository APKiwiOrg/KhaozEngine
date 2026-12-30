#include "tiles_file_fixture.hpp"
#include "tiles_save_disk_model.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/region_file.hpp"
#include "worlddata/tiles/save_transaction.hpp"
#include "worlddata/tiles/world_file.hpp"

#include <fstream>
#include <iterator>
#include <map>
#include <ostream>
#include <utility>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

constexpr std::array<std::string_view, 2> old_bytes{"old west", "old east"};
constexpr std::array<std::string_view, 2> new_bytes{"new west", "new east"};

std::string digest(std::string_view text) { return digest_hex(sha256(std::as_bytes(std::span(text)))); }

enum class start_state : std::uint8_t {
    before,
    staged,
    half,
    leftovers,
    duplicates,
    foreign,
    damaged,
    broken,
    missing
};

struct scenario {
    start_state initial;
    khaoz_tiles_finish_mode mode;
    bool finishes;
};

struct fault {
    std::size_t at = 0;
    bool after = false;
    bool manifest_flush = false;
    bool root_directory_flush = false;
    bool directory_flush_after_change = false;
};

class injected_files final : public save_file_ops {
  public:
    injected_files(files::locked_folder& folder, fault error) : storage_(folder), fault_(error) {}

    save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept override {
        const bool hit = ++seen == fault_.at;
        if ((hit && !fault_.after) || (fault_.manifest_flush && step.kind == save_file_step::flush_file) ||
            (fault_.root_directory_flush && step.kind == save_file_step::flush_directory &&
             step.folder == files::folder_part::root) ||
            (fault_.directory_flush_after_change && changed_ && step.kind == save_file_step::flush_directory))
            return {files::rename_effect::unchanged, failure(files::operation::write)};
        auto local = step;
        local.guarantee = files::durability::process_exit;
        auto result = storage_.execute(local, bytes);
        if (!result.failure && (step.kind == save_file_step::promote_region || step.kind == save_file_step::remove))
            changed_ = true;
        if (hit && !result.failure)
            result.failure = failure(files::operation::write);
        return result;
    }

    files::result<files::file_bytes> read(files::folder_part part, const files::entry_name& name,
                                          files::read_limit limit) noexcept override {
        if (++seen == fault_.at)
            return failure(files::operation::read);
        return storage_.read(part, name, limit);
    }

    files::outcome visit(files::folder_part part,
                         const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept override {
        if (++seen == fault_.at)
            return failure(files::operation::list);
        return storage_.visit(part, entry);
    }

    std::size_t seen = 0;

  private:
    static files::error failure(files::operation operation) noexcept {
        return {files::io_reason::io, operation, 0, {}, {}};
    }

    locked_save_file_ops storage_;
    fault fault_;
    bool changed_ = false;
};

class recovery_disk {
  public:
    explicit recovery_disk(start_state state);

    bool finish(khaoz_tiles_finish_mode mode, fault error = {}, std::size_t* steps = nullptr) const;
    std::optional<std::string> selected(std::size_t index) const;
    std::map<std::filesystem::path, std::string> contents() const;
    std::filesystem::path normal(std::size_t index) const { return regions_ / normal_spelling(index); }
    std::filesystem::path staged(std::size_t index, std::string_view bytes) const {
        return regions_ / (normal_spelling(index) + "." + digest(bytes) + ".new");
    }

  private:
    static std::string normal_spelling(std::size_t index) { return "r_" + std::to_string(index) + "_0.json"; }

    files::test::temporary_folder root_;
    std::filesystem::path regions_ = root_.path / "regions";
    std::optional<std::array<std::string_view, 2>> named_;
};

recovery_disk::recovery_disk(start_state state) {
    std::filesystem::create_directory(regions_);
    auto normal_data = old_bytes;
    auto stage_data = new_bytes;
    named_ = new_bytes;
    switch (state) {
    case start_state::before:
        named_ = old_bytes;
        break;
    case start_state::staged:
        break;
    case start_state::half:
        normal_data[0] = new_bytes[0];
        stage_data[0] = {};
        break;
    case start_state::leftovers:
        normal_data = new_bytes;
        stage_data = old_bytes;
        files::test::put_file(regions_ / "r_8_0.json", "unlisted normal");
        break;
    case start_state::duplicates:
        normal_data = new_bytes;
        break;
    case start_state::foreign:
        normal_data[0] = new_bytes[0];
        stage_data[0] = {};
        files::test::put_file(regions_ / (normal_spelling(0) + "." + digest(new_bytes[0]) + ".NEW"), new_bytes[0]);
        break;
    case start_state::damaged:
        normal_data[1] = new_bytes[1];
        stage_data = {};
        files::test::put_file(staged(0, new_bytes[0]), "bad stage");
        break;
    case start_state::broken:
        files::test::put_file(root_.path / "world.json", "{");
        named_.reset();
        break;
    case start_state::missing:
        named_.reset();
        break;
    }
    for (std::size_t index = 0; index < normal_data.size(); ++index) {
        files::test::put_file(normal(index), normal_data[index]);
        if (!stage_data[index].empty())
            files::test::put_file(staged(index, stage_data[index]), stage_data[index]);
    }
    if (named_) {
        const auto row = [&](std::size_t index) {
            return "{\"rx\":" + std::to_string(index) + ",\"rz\":0,\"hash\":\"" + digest((*named_)[index]) + "\"}";
        };
        files::test::put_file(root_.path / "world.json",
                              "{\"formatVersion\":1,\"id\":\"recovery\",\"planeCount\":1,\"regions\":[" + row(0) + "," +
                                  row(1) + "]}");
    }
}

bool recovery_disk::finish(khaoz_tiles_finish_mode mode, fault error, std::size_t* steps) const {
    auto opened = files::locked_folder::acquire(root_.path, false);
    REQUIRE(std::holds_alternative<files::locked_folder>(opened));
    injected_files ops(std::get<files::locked_folder>(opened), error);
    khaoz_status status = KHAOZ_OK;
    const auto source = root_.path.u16string();
    const auto reply = finish_recovery({source, files::durability::local_power_loss, status}, mode, ops);
    if (reply.refusal.detail != 0)
        CHECK(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);
    if (steps)
        *steps = ops.seen;
    return status == KHAOZ_OK && reply.outcome == KHAOZ_TILES_SAVE_SAVED;
}

std::optional<std::string> recovery_disk::selected(std::size_t index) const {
    if (!named_)
        return {};
    const auto hash = digest((*named_)[index]);
    const std::u16string expected(hash.begin(), hash.end());
    verified_region_file file;
    refusal_detail refusal;
    if (read_region_file(root_.path.u16string(), {static_cast<std::int32_t>(index), 0}, expected, file, refusal) !=
        KHAOZ_OK)
        return {};
    return std::string(file_byte_text(file.bytes));
}

std::map<std::filesystem::path, std::string> recovery_disk::contents() const {
    std::map<std::filesystem::path, std::string> result;
    for (const auto& entry : std::filesystem::recursive_directory_iterator(root_.path)) {
        if (!entry.is_regular_file())
            continue;
        std::ifstream input(entry.path(), std::ios::binary);
        result.emplace(entry.path().lexically_relative(root_.path),
                       std::string(std::istreambuf_iterator<char>(input), std::istreambuf_iterator<char>()));
    }
    return result;
}

TEST_CASE("Recovery failures preserve selected bytes and can be retried" * doctest::test_suite("tiles_save_recovery")) {
    constexpr scenario cases[]{
        {start_state::before, KHAOZ_TILES_FINISH_VERIFY, true},
        {start_state::staged, KHAOZ_TILES_FINISH_REPAIR, true},
        {start_state::half, KHAOZ_TILES_FINISH_VERIFY, true},
        {start_state::leftovers, KHAOZ_TILES_FINISH_VERIFY, true},
        {start_state::duplicates, KHAOZ_TILES_FINISH_VERIFY, true},
        {start_state::foreign, KHAOZ_TILES_FINISH_VERIFY, true},
        {start_state::damaged, KHAOZ_TILES_FINISH_VERIFY, false},
        {start_state::broken, KHAOZ_TILES_FINISH_REPAIR, true},
        {start_state::missing, KHAOZ_TILES_FINISH_REPAIR, true},
    };
    for (const auto& item : cases) {
        CAPTURE(static_cast<int>(item.initial));
        recovery_disk control(item.initial);
        std::size_t steps = 0;
        REQUIRE(control.finish(item.mode, {}, &steps) == item.finishes);
        REQUIRE(steps > 0);
        const auto expected = control.contents();
        if (item.initial == start_state::leftovers)
            CHECK(expected.contains("regions/r_8_0.json"));
        if (item.initial == start_state::foreign)
            CHECK(expected.contains("regions/r_0_0.json." + digest(new_bytes[0]) + ".NEW"));
        for (std::size_t cut = 1; cut <= steps; ++cut) {
            for (bool after : {false, true}) {
                CAPTURE(cut);
                CAPTURE(after);
                recovery_disk disk(item.initial);
                const std::array readable{disk.selected(0), disk.selected(1)};
                CHECK_FALSE(disk.finish(item.mode, {cut, after}));
                for (std::size_t index = 0; index < readable.size(); ++index)
                    if (readable[index])
                        CHECK(disk.selected(index) == readable[index]);
                CHECK(disk.finish(item.mode) == item.finishes);
                CHECK(disk.contents() == expected);
            }
        }
    }
}

TEST_CASE("A refused manifest or root directory barrier leaves selected staging files in place" *
          doctest::test_suite("tiles_save_recovery")) {
    for (const fault barrier : {fault{.manifest_flush = true}, fault{.root_directory_flush = true}}) {
        recovery_disk disk(start_state::staged);
        CHECK_FALSE(disk.finish(KHAOZ_TILES_FINISH_VERIFY, barrier));
        CHECK(std::filesystem::exists(disk.staged(0, new_bytes[0])));
        CHECK(std::filesystem::exists(disk.staged(1, new_bytes[1])));
        CHECK(disk.selected(0) == new_bytes[0]);
        CHECK(disk.selected(1) == new_bytes[1]);
        CHECK(disk.finish(KHAOZ_TILES_FINISH_VERIFY));
    }
}

TEST_CASE("Repair retains stages when the barrier before removal fails" * doctest::test_suite("tiles_save_recovery")) {
    recovery_disk duplicates(start_state::duplicates);
    recovery_disk leftovers(start_state::leftovers);
    const auto duplicate = duplicates.staged(0, new_bytes[0]);
    const auto obsolete = leftovers.staged(0, old_bytes[0]);

    CHECK_FALSE(duplicates.finish(KHAOZ_TILES_FINISH_REPAIR, {.manifest_flush = true}));
    CHECK(std::filesystem::exists(duplicate));
    CHECK(duplicates.finish(KHAOZ_TILES_FINISH_REPAIR));
    CHECK_FALSE(std::filesystem::exists(duplicate));

    CHECK_FALSE(leftovers.finish(KHAOZ_TILES_FINISH_REPAIR, {.manifest_flush = true}));
    CHECK(std::filesystem::exists(obsolete));
    CHECK(leftovers.finish(KHAOZ_TILES_FINISH_REPAIR));
    CHECK_FALSE(std::filesystem::exists(obsolete));
}

TEST_CASE("Recovery reports a failed final flush and verify still flushes on a retry without stages" *
          doctest::test_suite("tiles_save_recovery")) {
    recovery_disk disk(start_state::staged);
    CHECK_FALSE(disk.finish(KHAOZ_TILES_FINISH_REPAIR, {.directory_flush_after_change = true}));
    CHECK_FALSE(std::filesystem::exists(disk.staged(0, new_bytes[0])));
    CHECK_FALSE(std::filesystem::exists(disk.staged(1, new_bytes[1])));
    CHECK(disk.selected(0) == new_bytes[0]);
    CHECK(disk.selected(1) == new_bytes[1]);
    CHECK_FALSE(disk.finish(KHAOZ_TILES_FINISH_VERIFY, {.manifest_flush = true}));
    CHECK(disk.finish(KHAOZ_TILES_FINISH_VERIFY));
}

TEST_CASE("Recovery names the world directory when its root cannot be listed" *
          doctest::test_suite("tiles_save_recovery")) {
    constexpr std::string_view text = R"({"formatVersion":1,"id":"recovery","planeCount":1})";
    const auto manifest_name = engine_file_name(u"world.json");
    khaoz::test::save_disk_image disk;
    disk.put(files::folder_part::root, manifest_name.text(), text);
    khaoz::test::save_disk_model fs(std::move(disk), {.deny_root_listing = true});
    khaoz_status status = KHAOZ_OK;
    const auto reply = finish_recovery({u"save-directory", files::durability::local_power_loss, status},
                                       KHAOZ_TILES_FINISH_VERIFY, fs);
    CHECK(status == KHAOZ_OK);
    CHECK(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_REFUSED));
    CHECK(reply.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED));
    CHECK(khaoz::test::file_refusal_text(reply.refusal, KHAOZ_TILES_FIELD_SOURCE) == "save-directory");
    CHECK(khaoz_tiles_release_refusal(reply.refusal.detail) == KHAOZ_OK);

    const auto read = fs.read(files::folder_part::root, manifest_name, {text.size()});
    const auto* unchanged = std::get_if<files::file_bytes>(&read);
    REQUIRE(unchanged);
    CHECK(file_byte_text(unchanged->bytes) == text);
    CHECK(fs.disk.visible_root.size() == 1);
    CHECK_FALSE(fs.disk.visible_regions);
}

TEST_CASE("A writer acquires a lease in a newly created long path" * doctest::test_suite("tiles_save_recovery")) {
    files::test::temporary_folder root;
    auto target = root.path;
    target /= std::string(112, 'a');
    target /= std::string(112, 'b');
    target /= std::string(112, 'c');
    auto opened = files::locked_folder::acquire(target, true);
    REQUIRE(std::holds_alternative<files::locked_folder>(opened));
    auto& folder = std::get<files::locked_folder>(opened);
    CHECK(std::holds_alternative<std::monostate>(folder.ensure_regions()));
}

} // namespace
