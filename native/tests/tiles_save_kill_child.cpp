#include "common/fp_scope.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/region_file.hpp"
#include "worlddata/tiles/save_plan.hpp"

#if defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#else
#include <csignal>
#include <unistd.h>
#endif

#include <array>
#include <charconv>
#include <cstdlib>
#include <filesystem>
#include <iostream>
#include <stdexcept>
#include <string_view>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

bool enabled(const char* name, std::string_view expected) {
#if defined(_WIN32)
    std::array<char, 16> value{};
    const auto length = GetEnvironmentVariableA(name, value.data(), static_cast<DWORD>(value.size()));
    return length != 0 && length < value.size() && std::string_view(value.data(), length) == expected;
#else
    const auto* value = std::getenv(name);
    return value && value == expected;
#endif
}

void require(bool condition, std::string_view why) {
    if (!condition)
        throw std::runtime_error(std::string(why));
}

template <class T> T take(files::result<T> answer) {
    require(std::holds_alternative<T>(answer), "The fixture could not open its file or folder");
    return std::get<T>(std::move(answer));
}

std::string hash_text(std::string_view bytes) { return digest_hex(sha256(std::as_bytes(std::span(bytes)))); }

struct region_file {
    region_coord key;
    std::string text;
};

region_file recipe_region(std::int32_t rx, std::string_view id) {
    const auto x = std::to_string(rx * 64 + 1);
    const auto text = "{\"rx\":" + std::to_string(rx) + ",\"rz\":0,\"planes\":[null],\"objects\":[{\"archetypeId\":\"" +
                      std::string(id) + "\",\"id\":1,\"x\":" + x + ",\"z\":1,\"plane\":0}],\"markers\":[]}";
    return {{rx, 0}, text};
}

std::vector<region_file> recipe(std::string_view scenario) {
    if (scenario == "seed")
        return {recipe_region(0, "old"), recipe_region(1, "retained")};
    if (scenario == "first")
        return {recipe_region(0, "first")};
    if (scenario == "one")
        return {recipe_region(0, "edited"), recipe_region(1, "retained")};
    if (scenario == "delete")
        return {recipe_region(0, "old")};
    require(scenario == "retry", "Unknown save scenario");
    return {recipe_region(0, "retried"), recipe_region(1, "retained")};
}

std::string recipe_manifest(std::span<const region_file> regions) {
    std::string text = "{\"formatVersion\":1,\"id\":\"kill-fixture\",\"planeCount\":1,\"regions\":[";
    for (const auto& region : regions) {
        if (&region != regions.data())
            text.push_back(',');
        text += "{\"rx\":" + std::to_string(region.key.rx) + ",\"rz\":0,\"hash\":\"" + hash_text(region.text) + "\"}";
    }
    text += "]}";
    return text;
}

version_lease snapshot(const khaoz::fp::FpScope& scope, std::string_view scenario) {
    document world;
    const auto regions = recipe(scenario);
    const auto text = recipe_manifest(regions);
    khaoz_tiles_publication_info info{};
    refusal_detail refusal;
    require(stage_manifest(world, scope, 1, {manifest_input_tag::original, text, "fixture"}, info, refusal) == KHAOZ_OK,
            "The fixture manifest was refused");
    for (const auto& region : regions)
        require(stage_region(world, scope, 1, {region.text, "fixture", region.key}, info, refusal) == KHAOZ_OK,
                "A fixture region was refused");
    return world.lease_current();
}

std::string_view step_name(save_file_step kind) {
    switch (kind) {
    case save_file_step::create_directory:
        return "create_directory";
    case save_file_step::create_file:
        return "create_file";
    case save_file_step::write:
        return "write";
    case save_file_step::flush_file:
        return "flush_file";
    case save_file_step::seal_file:
        return "seal_file";
    case save_file_step::abandon_file:
        return "abandon_file";
    case save_file_step::flush_directory:
        return "flush_directory";
    case save_file_step::replace_stage:
        return "replace_stage";
    case save_file_step::replace_manifest:
        return "replace_manifest";
    case save_file_step::promote_region:
        return "promote_region";
    case save_file_step::remove:
        return "remove";
    }
    return "unknown";
}

[[noreturn]] void stop_process() noexcept {
#if defined(_WIN32)
    TerminateProcess(GetCurrentProcess(), 137);
    std::_Exit(125);
#else
    static_cast<void>(::kill(::getpid(), SIGKILL));
    _exit(125);
#endif
}

class stoppable_files final : public save_file_ops {
  public:
    stoppable_files(files::locked_folder& folder, unsigned stop, bool after)
        : files_(folder), stop_(stop), after_(after) {}

    save_step_result execute(const save_step& step, std::span<const std::byte> bytes) noexcept override {
        before(step_name(step.kind), step.folder);
        const auto result = files_.execute(step, bytes);
        after();
        return result;
    }

    files::result<files::file_bytes> read(files::folder_part part, const files::entry_name& name,
                                          files::read_limit limit) noexcept override {
        before("read", part);
        auto result = files_.read(part, name, limit);
        after();
        return result;
    }

    files::outcome visit(files::folder_part part,
                         const std::function<bool(std::u16string_view, files::entry_kind)>& entry) noexcept override {
        before("visit", part);
        const auto result = files_.visit(part, entry);
        after();
        return result;
    }

  private:
    void before(std::string_view action, files::folder_part folder) {
        ++ordinal_;
        std::cout << "step " << ordinal_ << ' ' << action << ' ' << static_cast<unsigned>(folder) << '\n' << std::flush;
        if (stop_ == ordinal_ && !after_)
            stop_process();
    }

    void after() const noexcept {
        if (stop_ == ordinal_ && after_)
            stop_process();
    }

    locked_save_file_ops files_;
    unsigned stop_;
    bool after_;
    unsigned ordinal_ = 0;
};

unsigned step_number(std::string_view text) {
    unsigned result = 0;
    const auto parsed = std::from_chars(text.data(), text.data() + text.size(), result);
    require(parsed.ec == std::errc{} && parsed.ptr == text.data() + text.size(), "Invalid stop ordinal");
    return result;
}

void save(const std::filesystem::path& path, std::string_view scenario, unsigned stop, bool after,
          const std::filesystem::path& baseline_path) {
    const khaoz::fp::FpScope scope;
    auto folder = take(files::locked_folder::acquire(path, true));
    stoppable_files fs(folder, stop, after);
    const auto version = snapshot(scope, scenario);
    const auto spelling = path.u16string();
    khaoz_tiles_save_version_input request{};
    manifest baseline;
    const manifest* previous = nullptr;
    if (!baseline_path.empty()) {
        world_capture old, current;
        refusal_detail refusal;
        require(capture_world(baseline_path.u16string(), old, refusal) == KHAOZ_OK, "The original fixture is missing");
        require(capture_world(spelling, current, refusal) == KHAOZ_OK, "The published fixture is missing");
        require(parse_manifest(scope, {manifest_input_tag::original, file_byte_text(old.bytes), "baseline"}, baseline,
                               refusal) == KHAOZ_OK,
                "The original fixture was refused");
        request.flags =
            std::uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN} | std::uint32_t{KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN};
        request.baseline = old.revision;
        request.uncertain = current.revision;
        previous = &baseline;
    }
    const auto identity = folder.identity();
    const save_plan_request input{
        *version, spelling, {identity.volume, identity.file_id_low, identity.file_id_high}, folder.guarantee(), request,
        previous, nullptr};
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    require(prepare_version_save(scope, input, fs, plan, refusal) == KHAOZ_OK && plan.has_value(),
            "The fixture save plan was refused");
    const auto reply = commit_files(required_row(plan), fs);
    if (reply.refusal.detail)
        khaoz_tiles_release_refusal(reply.refusal.detail);
    std::cout << "outcome " << reply.outcome << ' ' << reply.refusal.reason << '\n';
}

void check(const std::filesystem::path& path) {
    if (!std::filesystem::exists(path / "world.json")) {
        std::cout << "absent\n";
        return;
    }
    const khaoz::fp::FpScope scope;
    const auto spelling = path.u16string();
    world_capture capture;
    refusal_detail refusal;
    require(capture_world(spelling, capture, refusal) == KHAOZ_OK, "An interrupted save lost the manifest");
    manifest selected;
    require(parse_manifest(scope, {manifest_input_tag::original, file_byte_text(capture.bytes), "published"}, selected,
                           refusal) == KHAOZ_OK,
            "An interrupted save left an invalid manifest");
    std::cout << "manifest " << hash_text(file_byte_text(capture.bytes)) << '\n';
    for (const auto& slot : required_row(selected.regions)) {
        const auto& row = required_row(slot);
        const region_coord key{row.rx, row.rz};
        const auto hash = file_text(required_row(row.hash));
        const std::u16string expected(hash.begin(), hash.end());
        verified_region_file region;
        require(read_region_file(spelling, key, expected, region, refusal) == KHAOZ_OK,
                "The published manifest selects an unavailable region");
        region_block decoded;
        require(decode_region_body(scope, {file_byte_text(region.bytes), "published region", key, true},
                                   selected.plane_count, decoded, refusal) == KHAOZ_OK,
                "An interrupted save left an invalid region");
        std::cout << key.rx << ' ' << key.rz << ' ' << hash_text(file_byte_text(region.bytes)) << '\n';
    }
}

#if defined(_WIN32)
void hold(const std::filesystem::path& path) {
    const auto handle = CreateFileW(path.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, 0, nullptr);
    require(handle != INVALID_HANDLE_VALUE, "The Windows fixture could not hold the region");
    std::cout << "held\n" << std::flush;
    static_cast<void>(std::cin.get());
    CloseHandle(handle);
}
#endif

} // namespace

int main(int argc, char** argv) {
    if (!enabled("KE_SAVE_KILLS", "1") || !enabled("GITHUB_ACTIONS", "true")) {
        std::cout << "Hosted save process stops are disabled\n";
        return 77;
    }
    try {
        require(argc >= 3, "Missing command or path");
        const std::string_view command(argv[1]);
        const std::filesystem::path path(argv[2]);
        if (command == "check") {
            check(path);
#if defined(_WIN32)
        } else if (command == "hold") {
            hold(path);
#endif
        } else {
            require(command == "save" && argc >= 6, "Expected save path scenario stop-position before-or-after");
            save(path, argv[3], step_number(argv[4]), std::string_view(argv[5]) == "after",
                 argc == 7 ? std::filesystem::path(argv[6]) : std::filesystem::path{});
        }
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
    return 0;
}
