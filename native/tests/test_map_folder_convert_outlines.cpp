#include "map_loose_pieces.hpp"

#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/open_map.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <memory>
#include <ostream>
#include <string>
#include <string_view>
#include <variant>

namespace {

using namespace khaoz::worlddata::map;
using namespace khaoz::worlddata::map::test_folder;

/// The pins of the outline in format 9 for its old and its new anchor.
constexpr std::string_view old_pin = "19a450f9119bc800d5c3552b0e54186ea001857ddbb5be6ae0d7843dd70cb1d8";
constexpr std::string_view new_pin = "f0c7575ffcded709fda2dcd14a2bf5d14612ff33b5fd988009bae783f504fc4e";

std::string anchored(std::string_view slot) {
    return R"("worldId":"beside-outline","anchor":{"surfaceId":"ledge","slotX":")" + std::string(slot) +
           R"(","slotZ":"0"},"ownerLocalPose":{"x":0,"y":0,"z":0,"yawRadians":0,"scale":1},"sourceDigest":")";
}

std::string outline_transform(std::string_view pin) {
    return R"({"kind":"Record","ownerId":"beside-outline","transform":{"x":12.25,"y":0.5,"z":-3.125,)"
           R"("yawRadians":0.3709999918937683,"scale":1.2000000476837158},"sourceDigest":")" +
           std::string(pin) + "\"}";
}

std::string yard() { return canonical_line(read_bytes("fixtures/map/maps/yard/whole.json")); }

/// Yard, whose unpacked building captured the outline that lies in another slot than its patch.
std::string captured_outline(std::string_view pin) {
    constexpr std::string_view local = R"({"kind":"Record","key":"deck/deck-support/outline"})";
    const auto binding =
        R"({"child":)" + std::string(local) + R"(,"worldId":"beside-outline","numericId":null,"removed":false})";
    const auto before = [](std::string text, std::string_view row, const std::string& added) {
        return changed(std::move(text), {row, added + "," + std::string(row)});
    };
    auto map = before(yard(), R"({"child":{"kind":"Record","key":"door-bottom"},"worldId":"b/door-bottom")", binding);
    map = before(std::move(map), R"({"instanceId":"b","binding":{"child":{"kind":"Record","key":"door-bottom"})",
                 R"({"instanceId":"b","binding":)" + binding + "}");
    const auto child = R"({"localChild":)" + std::string(local) + "," + anchored("0") + std::string(pin) + "\"}";
    constexpr std::string_view last = R"(667a8548d1a2b5a02d1f9754744408079878652d9ad1626c0a9afd089f571b8e"}])";
    map = changed(std::move(map), {last, std::string(last.substr(0, last.size() - 1)) + "," + child + "]"});
    return before(std::move(map), R"({"kind":"Record","ownerId":"b/door-bottom")", outline_transform(pin));
}

pin_count transform_pins(const converted_folder& folder) {
    REQUIRE(folder.checked.has_value());
    return folder.checked.value_or(check_report{}).transform_pins;
}

convert_answer convert(std::string_view text) {
    const auto source = open_map::from_memory(text);
    REQUIRE(std::holds_alternative<std::unique_ptr<open_map>>(source));
    folder_budget budget;
    return convert_folder(*std::get<std::unique_ptr<open_map>>(source), models_of("yard"), budget);
}

const converted_folder& given(const convert_answer& answer) {
    if (const auto* failure = std::get_if<convert_failure>(&answer)) {
        CAPTURE(static_cast<int>(failure->fault));
        CAPTURE(failure->kind.view());
        CAPTURE(failure->name());
        CAPTURE(failure->target.value_or(check_target{}).kind.view());
        CAPTURE(failure->target.value_or(check_target{}).name.view());
        FAIL("the map did not convert");
    }
    return std::get<converted_folder>(answer);
}

bool stands(const converted_folder& folder, std::string_view text) {
    return std::ranges::any_of(folder.files, [&](const written_file& file) {
        return file.name.kind == folder_kind::things && file.text.find(text) != std::string::npos;
    });
}

} // namespace

TEST_SUITE_BEGIN("map_folder_convert");

TEST_CASE("an attachment and its transform follow a captured outline into the patch of its slot") {
    const auto answer = convert(captured_outline(old_pin));
    const auto& folder = given(answer);
    REQUIRE(folder.moved_footprints.size() == 1);
    CHECK(transform_pins(folder) == pin_count{29, 0, 0});
    CHECK(stands(folder, anchored("-1") + std::string(new_pin)));
    CHECK(stands(folder, outline_transform(new_pin)));
    CHECK_FALSE(stands(folder, old_pin));
}

TEST_CASE("a light with the name of a moved outline keeps the digest in its own transform") {
    const std::string light_pin(64, 'c');
    auto map = with_rows(captured_outline(old_pin),
                         {"lights", R"({"payloadVersion":1,"id":"beside-outline","owner":null,)"
                                    R"("position":{"x":3,"y":2,"z":-3},"colour":{"x":1,"y":1,"z":1},"intensity":1,)"
                                    R"("radius":2,"castShadows":false})"});
    map = with_rows(std::move(map), {"nativeResourceTransforms",
                                     R"({"kind":"Light","ownerId":"beside-outline","transform":{"x":1,"y":0,"z":-2,)"
                                     R"("yawRadians":0,"scale":1},"sourceDigest":")" +
                                         light_pin + "\"}"});
    const auto answer = convert(map);
    const auto& folder = given(answer);
    CHECK(stands(folder, outline_transform(new_pin)));
    CHECK(stands(folder, light_pin));
}

TEST_CASE("a captured outline that changed before the move is refused with its attachment") {
    const std::string other(64, 'a');
    auto torn = captured_outline(old_pin);
    torn = changed(std::move(torn), {outline_transform(old_pin), outline_transform(other)});
    auto elsewhere = changed(captured_outline(old_pin), {anchored("0"), anchored("-1")});
    for (const auto& map : {captured_outline(other), torn, elsewhere}) {
        const auto answer = convert(map);
        const auto* failure = std::get_if<convert_failure>(&answer);
        REQUIRE(failure != nullptr);
        CHECK(failure->fault == convert_fault::broken_attachment);
        CHECK(failure->kind.view() == "attachment");
        CHECK(failure->name() == "b/deck");
        const auto target = failure->target.value_or(check_target{});
        CHECK(target.kind.view() == "record");
        CHECK(target.name.view() == "beside-outline");
    }
}

TEST_CASE("the pin of a moved outline that no attachment holds is made again only when it did fit") {
    const std::string other(64, 'a');
    const auto with = [](std::string_view pin) {
        constexpr std::string_view next = R"({"kind":"Record","ownerId":"b/door-bottom")";
        return convert(changed(yard(), {next, outline_transform(pin) + "," + std::string(next)}));
    };
    const auto fits = with(old_pin), stale = with(other);
    CHECK(stands(given(fits), outline_transform(new_pin)));
    CHECK(transform_pins(given(fits)) == pin_count{29, 0, 0});
    CHECK(stands(given(stale), outline_transform(other)));
    CHECK(transform_pins(given(stale)) == pin_count{28, 1, 0});
}

TEST_SUITE_END();
