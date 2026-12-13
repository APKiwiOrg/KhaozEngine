#include "abi/abi_guard.hpp"
#include "abi/tiles_handles.hpp"
#include "doctest_shared_ptr.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"
#include "worldstore_test_document.hpp"

#include <barrier>
#include <cstdint>
#include <memory>
#include <new>
#include <thread>

namespace {

using namespace khaoz::worlddata;

constexpr int sentinel = 17;

template <class Table> khaoz_worldstore_token insert_sentinel(Table& table) {
    khaoz_worldstore_token token{};
    REQUIRE(table.insert(std::make_shared<const int>(sentinel), token) == KHAOZ_OK);
    return token;
}

struct fail_next_emplace {
    bool& fail;

    void operator()(auto& live, uint64_t id, const auto& value) const {
        if (fail)
            throw std::bad_alloc();
        live.emplace(id, value);
    }
};

} // namespace

TEST_SUITE("tiles_handles") {
    TEST_CASE("TileHandleKindsRejectForeignTokensAtTheSameId") {
        tiles::detail_handle_table<const int> details;
        tiles::collision_handle_table<const int> collisions;
        tiles::clearance_plan_handle_table<const int> plans;
        tiles::clearance_result_handle_table<const int> results;
        const auto detail = insert_sentinel(details);
        const auto collision = insert_sentinel(collisions);
        const auto plan = insert_sentinel(plans);
        const auto result = insert_sentinel(results);

        CHECK(detail == 0x570000a000000001ULL);
        CHECK(collision == 0x570000b000000001ULL);
        CHECK(plan == 0x570000c000000001ULL);
        CHECK(result == 0x570000d000000001ULL);

        std::shared_ptr<const int> value;
        CHECK(details.acquire(collision, value) == KHAOZ_ERROR_WRONG_KIND);
        CHECK_FALSE(value);
        CHECK(collisions.erase(plan) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(plans.erase(result) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(results.erase(detail) == KHAOZ_ERROR_WRONG_KIND);
        REQUIRE(details.acquire(detail, value) == KHAOZ_OK);
        REQUIRE(value);
        CHECK(*value == sentinel);
        value.reset();
        const auto foreign_detail = detail ^ (uint64_t{1} << 56u);
        CHECK(details.acquire(foreign_detail, value) == KHAOZ_ERROR_WRONG_KIND);
        CHECK_FALSE(value);
        CHECK(details.erase(foreign_detail) == KHAOZ_ERROR_WRONG_KIND);
        CHECK(details.erase(detail) == KHAOZ_OK);
        CHECK(collisions.erase(collision) == KHAOZ_OK);
        CHECK(plans.erase(plan) == KHAOZ_OK);
        CHECK(results.erase(result) == KHAOZ_OK);
    }

    TEST_CASE("ErasedHandlesStayStaleAndAcquiredValuesSurvive") {
        tiles::detail_handle_table<const int> table;
        const auto token = insert_sentinel(table);
        std::shared_ptr<const int> borrowed;
        REQUIRE(table.acquire(token, borrowed) == KHAOZ_OK);
        REQUIRE(table.erase(token) == KHAOZ_OK);
        CHECK(table.erase(token) == KHAOZ_ERROR_STALE_HANDLE);

        const auto replacement = insert_sentinel(table);
        CHECK(replacement > token);
        std::shared_ptr<const int> absent;
        CHECK(table.acquire(token, absent) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(table.acquire(0, absent) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(table.erase(0) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK_FALSE(absent);
        REQUIRE(borrowed);
        CHECK(*borrowed == sentinel);
        REQUIRE(table.acquire(replacement, absent) == KHAOZ_OK);
        REQUIRE(absent);
        CHECK(*absent == sentinel);
    }

    TEST_CASE("ConcurrentAcquireAndEraseLeaveAnAcquiredValueAlive") {
        tiles::detail_handle_table<const int> table;
        const auto token = insert_sentinel(table);
        std::shared_ptr<const int> borrowed;
        khaoz_status acquisition = KHAOZ_ERROR_INTERNAL;
        std::barrier start(2);
        std::jthread reader([&] {
            start.arrive_and_wait();
            acquisition = table.acquire(token, borrowed);
        });
        start.arrive_and_wait();
        const auto erased = table.erase(token);
        reader.join();

        REQUIRE(erased == KHAOZ_OK);
        REQUIRE((acquisition == KHAOZ_OK || acquisition == KHAOZ_ERROR_STALE_HANDLE));
        if (acquisition == KHAOZ_OK) {
            REQUIRE(borrowed);
            CHECK(*borrowed == sentinel);
        } else {
            CHECK_FALSE(borrowed);
        }
        std::shared_ptr<const int> absent;
        CHECK(table.acquire(token, absent) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("WorldstoreLeaseBorrowSurvivesDocumentAndLeaseRelease") {
        khaoz::test::RetainedLease lease;
        khaoz_worldstore_lease_info info{};
        {
            const khaoz::test::OwnedWorldDocument document;
            REQUIRE(khaoz_worldstore_lease_current(document.token, &info) == KHAOZ_OK);
            lease.token = info.lease;
        }
        const auto token = lease.token;
        std::shared_ptr<const version> borrowed;
        REQUIRE(acquire_leased_version(token, borrowed) == KHAOZ_OK);
        REQUIRE(lease.release() == KHAOZ_OK);
        std::shared_ptr<const version> absent;
        CHECK(acquire_leased_version(token, absent) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK_FALSE(absent);
        REQUIRE(borrowed);
        CHECK(borrowed->generation() == info.generation);
    }

    TEST_CASE("WorldstoreChangesRejectLeasesFromDifferentDocumentsAtEqualGeneration") {
        const khaoz::test::OwnedWorldDocument first;
        const khaoz::test::OwnedWorldDocument second;
        khaoz::test::RetainedLease from;
        khaoz::test::RetainedLease to;
        khaoz_worldstore_lease_info first_info{};
        khaoz_worldstore_lease_info second_info{};
        REQUIRE(khaoz_worldstore_lease_current(first.token, &first_info) == KHAOZ_OK);
        from.token = first_info.lease;
        REQUIRE(khaoz_worldstore_lease_current(second.token, &second_info) == KHAOZ_OK);
        to.token = second_info.lease;
        REQUIRE(first_info.generation == second_info.generation);

        khaoz_worldstore_change_counts counts{1, 1};
        CHECK(khaoz_worldstore_read_changes(from.token, to.token, nullptr, 0, &counts) == KHAOZ_ERROR_WRONG_OWNER);
        CHECK(counts.written == 0);
        CHECK(counts.required == 0);
        CHECK(khaoz_worldstore_read_changes(from.token, from.token, nullptr, 0, &counts) == KHAOZ_OK);
    }

    TEST_CASE("FailedHandleInsertClearsOutputAndLeavesTheFinalIdAvailable") {
        constexpr uint64_t last_id = (uint64_t{1} << 36u) - 1u;
        constexpr khaoz_worldstore_token last_token = 0x570000a000000000ULL | last_id;
        constexpr int final_value = 23;
        bool fail = false;
        token_table<const int, token_kind::detail, fail_next_emplace> table(last_id - 1u, {fail});
        const auto first = insert_sentinel(table);
        REQUIRE(first == last_token - 1u);
        const auto pending = std::make_shared<const int>(final_value);
        khaoz_worldstore_token token = first;

        fail = true;
        CHECK(khaoz::abi::guard([&] { return table.insert(pending, token); }) == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(token == 0);
        std::shared_ptr<const int> value;
        CHECK(table.acquire(last_token, value) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK_FALSE(value);

        fail = false;
        REQUIRE(table.insert(pending, token) == KHAOZ_OK);
        REQUIRE(token == last_token);
        CHECK(khaoz::abi::guard([&] { return table.insert(pending, token); }) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(token == 0);

        REQUIRE(table.acquire(first, value) == KHAOZ_OK);
        REQUIRE(value);
        CHECK(*value == sentinel);
        REQUIRE(table.acquire(last_token, value) == KHAOZ_OK);
        REQUIRE(value);
        CHECK(*value == final_value);
    }
}
