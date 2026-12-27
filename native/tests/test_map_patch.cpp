#include "worlddata/map/patch_limits.hpp"
#include "worlddata/map/surface_patch.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <memory_resource>
#include <ostream>
#include <string>

using namespace khaoz::worlddata::map;

namespace {

constexpr patch_key_view key{"ground", 0, 0};
constexpr std::string_view sample =
    R"({"key":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"cellMinX":0,"cellMinZ":0,"width":1,"depth":1,)"
    R"("heights":"AAAAAAAAAAAAAAAAAAAAAA==","cells":"AAAAAAAAAAA=","presence":"AQAAAAAAAAA=",)"
    R"("cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";

struct patch_edit {
    std::string_view before;
    std::string_view after;
};

std::string edit_sample(patch_edit edit) {
    std::string result(sample);
    const auto index = result.find(edit.before);
    REQUIRE(index != std::string::npos);
    result.replace(index, edit.before.size(), edit.after);
    return result;
}

class counted_storage final : public std::pmr::memory_resource {
  public:
    std::size_t outstanding = 0;
    std::size_t peak = 0;
    std::size_t budget = 0;

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        if (bytes > budget - outstanding)
            throw std::bad_alloc{};
        auto* data = std::pmr::new_delete_resource()->allocate(bytes, alignment);
        outstanding += bytes;
        peak = std::max(peak, outstanding);
        return data;
    }

    void do_deallocate(void* data, std::size_t bytes, std::size_t alignment) override {
        outstanding -= bytes;
        std::pmr::new_delete_resource()->deallocate(data, bytes, alignment);
    }

    bool do_is_equal(const memory_resource& other) const noexcept override { return this == &other; }
};

// The arena frees nothing, so it holds every capacity its record list has had, up to 4.5 times the records with
// MSVC's growth by half. Its blocks grow ahead of use and are taken to hold three times what is in them.
constexpr std::size_t arena_budget(std::size_t records) {
    constexpr std::size_t set_node = sizeof(std::pmr::string) + 4 * sizeof(void*);
    constexpr std::size_t slot_cell = sizeof(std::uint64_t);
    constexpr std::size_t first_blocks = 8192;
    return 3 * (records * 9 / 2 * sizeof(topology_record) + records * (set_node + slot_cell)) + first_blocks;
}

} // namespace

TEST_SUITE("map_patch") {

    TEST_CASE("packed patch round-trips through the canonical writer") {
        const auto result = decode_surface_patch(sample, key);
        const auto* patch = std::get_if<surface_patch>(&result);
        REQUIRE(patch != nullptr);
        CHECK(patch->data().heights.size() == 4);
        CHECK(patch->data().cells.size() == 1);
        REQUIRE(patch->data().presence.size() == 1);
        CHECK(patch->data().presence[0] == 1);
        CHECK(std::get<std::string>(encode_surface_patch(*patch)) == sample);
    }

    TEST_CASE("writer enforces the list limit at item 64") {
        constexpr std::size_t tag_size = 2750;
        constexpr std::string_view record =
            R"({"type":"space","id":"room","kind":0,"parent":null,"aliasOf":null,"domainTags":[)";
        constexpr auto bytes_at_64 = sample.size() - 2 + record.size() + 64 * (tag_size * 6 + 3) - 1;
        const std::string tag(tag_size, '+');
        std::array<std::string_view, 65> tags;
        tags.fill(tag);
        for (const auto count : {63U, 64U, 65U}) {
            CAPTURE(count);
            const topology_record record_input{
                "room", space_record{space_kind::cave, {}, {}, std::span(tags).first(count), {}, {}, {}}};
            const auto result = surface_record_digest(key, record_input);
            const auto* error = std::get_if<refusal>(&result);
            if (count == 63) {
                CHECK(error == nullptr);
                continue;
            }
            REQUIRE(error != nullptr);
            CHECK(error->reason == refusal_reason::work_capacity_exceeded);
            REQUIRE(error->has(refusal_field::actual_byte_count));
            CHECK(error->actual_byte_count() == static_cast<std::int64_t>(bytes_at_64));
        }
    }

    TEST_CASE("unknown boundary side is refused before a blank reference") {
        constexpr std::uint8_t invalid_side = 255;
        const std::array invalid{boundary_ref{record_ref{"", key}, static_cast<boundary_side>(invalid_side)}};
        const std::span<const boundary_ref> entries(invalid);
        const std::span<const boundary_ref> empty;
        for (const bool walls : {true, false}) {
            CAPTURE(walls);
            const topology_record record{
                "room",
                space_record{space_kind::cave, {}, {}, {}, walls ? entries : empty, walls ? empty : entries, {}}};
            const auto result = surface_record_digest(key, record);
            const auto* error = std::get_if<refusal>(&result);
            REQUIRE(error != nullptr);
            CHECK(error->reason == refusal_reason::schema_enum_unsupported);
            CHECK(error->field_path().view() == "side");
            CHECK(error->enum_type().view() == "MapSide");
            REQUIRE(error->has(refusal_field::actual_integer));
            CHECK(error->actual_integer() == invalid_side);
        }
    }

    TEST_CASE("rectangle validation precedes the packed value checks") {
        const auto bytes = edit_sample(
            {R"("width":1,"depth":1,"heights":"AAAAAAAAAAAAAAAAAAAAAA==")", R"("width":65,"depth":1,"heights":false)"});
        const auto result = decode_surface_patch(bytes, key);
        const auto* error = std::get_if<patch_error>(&result);
        REQUIRE(error != nullptr);
        CHECK(error->first.reason == refusal_reason::bounds_invalid);
        CHECK(error->first.has(refusal_field::patch));
        CHECK(error->first.has(refusal_field::width));
        CHECK(error->first.width() == 65);
        CHECK(error->first.depth() == 1);
        CHECK(error->first.field_path().view() == "rectangle");
    }

    TEST_CASE("malformed JSON currently retains the expected key and omits JSON coordinates") {
        const auto result = decode_surface_patch(R"({"key":[})", key);
        const auto* error = std::get_if<patch_error>(&result);
        REQUIRE(error != nullptr);
        CHECK(error->first.reason == refusal_reason::schema_malformed);
        REQUIRE(error->first.has(refusal_field::patch));
        CHECK(error->first.patch().surface_id.view() == key.surface_id);
        CHECK_FALSE(error->first.has(refusal_field::field_path));
    }

    TEST_CASE("strict patch depth accepts sixteen containers and rejects seventeen before schema checks") {
        const auto nested = [](std::size_t depth) { return std::string(depth, '[') + "0" + std::string(depth, ']'); };
        const auto within = decode_surface_patch(nested(16), key);
        const auto over = decode_surface_patch(nested(17), key);
        CHECK(std::get<patch_error>(within).first.reason == refusal_reason::schema_object_required);
        CHECK(std::get<patch_error>(over).first.reason == refusal_reason::schema_malformed);
    }

    TEST_CASE("record order uses UTF-16 ordinal units") {
        constexpr std::string_view high_bmp =
            R"({"type":"opening","id":"\uE000","patch":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"slotCells":[0]})";
        constexpr std::string_view supplementary =
            R"({"type":"opening","id":"\uD800\uDC00","patch":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"slotCells":[0]})";
        const auto source = edit_sample({R"("records":[])", std::string(R"("records":[)") + std::string(high_bmp) +
                                                                "," + std::string(supplementary) + "]"});
        const auto canonical =
            edit_sample({R"("records":[])", std::string(R"("records":[)") + std::string(supplementary) + "," +
                                                std::string(high_bmp) + "]"});
        const auto parsed = decode_surface_patch(source, key);
        REQUIRE(std::holds_alternative<surface_patch>(parsed));
        CHECK(std::get<std::string>(encode_surface_patch(std::get<surface_patch>(parsed))) == canonical);
    }

    TEST_CASE("patch arena allocations are released and exhaustion is typed") {
        counted_storage memory;
        memory.budget = arena_budget(0);
        {
            const auto patch = decode_surface_patch(sample, key, memory);
            REQUIRE(std::holds_alternative<surface_patch>(patch));
            CHECK(memory.peak > 0);
            CHECK(memory.peak <= memory.budget);
        }
        CHECK(memory.outstanding == 0);
        memory.budget = 0;
        const auto exhausted = decode_surface_patch(sample, key, memory);
        REQUIRE(std::holds_alternative<patch_error>(exhausted));
        CHECK(std::get<patch_error>(exhausted).first.reason == refusal_reason::out_of_memory);
        CHECK(memory.outstanding == 0);
    }
    TEST_CASE("a patch with many records shares text and stays within the arena budget") {
        constexpr std::size_t count = 2048;
        std::string records = R"("records":[)";
        for (std::size_t i = 0; i < count; ++i) {
            if (i != 0)
                records += ',';
            records.append(R"({"type":"opening","id":"r)")
                .append(std::to_string(i))
                .append(R"(","patch":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"slotCells":[0]})");
        }
        records += ']';
        const auto bytes = edit_sample({R"("records":[])", records});
        counted_storage memory;
        memory.budget = arena_budget(count);
        // Under the product's own limit, or the budget would hold nothing back.
        REQUIRE(memory.budget < 128 * bytes.size());
        {
            const auto result = decode_surface_patch(bytes, key, memory);
            const auto* patch = std::get_if<surface_patch>(&result);
            REQUIRE(patch != nullptr);
            REQUIRE(patch->data().records.size() == count);
            const auto* shared = patch->data().key.surface_id.data();
            for (const auto& record : patch->data().records)
                CHECK(std::get<horizontal_opening>(record.value).patch.surface_id.data() == shared);
            CHECK(memory.peak <= memory.budget);
        }
        CHECK(memory.outstanding == 0);
    }
    TEST_CASE("many members in one record keep the first duplicate refusal") {
        constexpr std::string_view member = R"(,"id":"r")";
        std::string record = R"("records":[{"type":"opening","id":"r")";
        record.reserve(record.size() + 49'152 * member.size() + 128);
        for (std::size_t i = 0; i < 49'152; ++i)
            record.append(member);
        record.append(R"(,"patch":{"surfaceId":"ground","slotX":"0","slotZ":"0"},"slotCells":[0]}])");
        const auto bytes = edit_sample({R"("records":[])", record});
        REQUIRE(bytes.size() < max_patch_encoded_bytes);
        const auto result = decode_surface_patch(bytes, key);
        const auto* error = std::get_if<patch_error>(&result);
        REQUIRE(error != nullptr);
        CHECK(error->first.reason == refusal_reason::schema_member_duplicate);
        CHECK(error->first.has(refusal_field::field_path));
        CHECK(error->first.field_path().view() == "id");
    }
}
