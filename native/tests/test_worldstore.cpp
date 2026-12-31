#include "abi/worldstore_document.hpp"
#include "abi/worldstore_tokens.hpp"
#include "doctest_shared_ptr.hpp"
#include "khaoz/khaoz_worldstore.h"
#include "khaoz/worlddata/read.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <barrier>
#include <concepts>
#include <cstring>
#include <exception>
#include <latch>
#include <memory>
#include <new>
#include <span>
#include <thread>

namespace khaoz::worlddata {

struct product_cache_test_access {
    static bool has_int_history(const product_cache& cache, product_key key) {
        return cache.products_.contains({key, std::type_index(typeid(int))});
    }
};

} // namespace khaoz::worlddata

namespace {

using namespace khaoz::worlddata;

static_assert(std::movable<version_lease> && !std::copy_constructible<version_lease>);

struct sample_block final : block {
    int value = 0;
};

constexpr block_key center{1, 2, -3, 4, 5};
constexpr block_key neighbour{1, 2, -2, 4, 5};
constexpr block_key unrelated{1, 3, -8, 4, 5};
constexpr product_key test_product{1, 1, -3, 4, 5};

const sample_block& sample_at(const version& snapshot, block_key key) {
    const auto* value = dynamic_cast<const sample_block*>(snapshot.find(key));
    REQUIRE(value != nullptr);
    return *value;
}

bool is_complete(const version& snapshot) {
    const auto rows = snapshot.entries();
    if (rows.size() != 2 || rows.front().key != center || std::next(rows.begin())->key != neighbour)
        return false;
    for (const auto& row : rows) {
        if (row.generation != snapshot.generation() || row.value == nullptr ||
            row.value->generation() != snapshot.generation() ||
            static_cast<const sample_block&>(*row.value).value != static_cast<int>(snapshot.generation()))
            return false;
    }
    return true;
}

TEST_SUITE("worldstore") {

    TEST_CASE("PublishAssignsMonotonicGenerations") {
        document doc;
        const auto initial = doc.lease_current();
        doc.draft<sample_block>(center, change_cause::edit).value = 8;
        const auto first = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 9;
        const auto second = doc.publish();

        CHECK(initial->generation() < first->generation());
        CHECK(first->generation() < second->generation());
        CHECK(sample_at(*first, center).generation() == first->generation());
        CHECK(sample_at(*second, center).generation() == second->generation());
        CHECK(doc.lease_current()->generation() == second->generation());
    }

    TEST_CASE("UnchangedBlocksAreSharedBetweenVersions") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto first = doc.publish();
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 3;
        const auto second = doc.publish();

        const auto& original = sample_at(*first, center);
        REQUIRE(second->find(center) == &original);
        CHECK(second->find(center)->generation() == first->generation());
    }

    TEST_CASE("DraftCopiesOnFirstWriteOnly") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 4;
        const auto original = doc.publish();

        auto& draft = doc.draft<sample_block>(center, change_cause::edit);
        CHECK(draft.value == 4);
        CHECK(&draft != original->find(center));
        draft.value = 12;
        auto& same_draft = doc.draft<sample_block>(center, change_cause::edit);
        CHECK(&same_draft == &draft);
        CHECK(same_draft.value == 12);
        const auto updated = doc.publish();
        CHECK(sample_at(*original, center).value == 4);
        CHECK(sample_at(*updated, center).value == 12);
    }

    TEST_CASE("DiffListsAddedChangedRemovedWithCause") {
        document doc;
        doc.draft<sample_block>(unrelated, change_cause::edit);
        doc.draft<sample_block>(neighbour, change_cause::edit);
        const auto from = doc.publish();

        doc.remove(unrelated, change_cause::residency);
        doc.draft<sample_block>(neighbour, change_cause::residency).value = 3;
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 5;
        doc.draft<sample_block>(neighbour, change_cause::residency).value = 7;
        doc.draft<sample_block>(center, change_cause::residency);
        const auto changed = doc.publish();
        const auto to = doc.publish();
        const auto rows = diff(*from, *to);

        REQUIRE(rows.size() == 3);
        CHECK(rows[0].key == center);
        CHECK(rows[0].kind == change_kind::added);
        CHECK(rows[0].cause == change_cause::residency);
        CHECK(rows[0].generation == changed->generation());
        CHECK(rows[1].key == neighbour);
        CHECK(rows[1].kind == change_kind::changed);
        CHECK(rows[1].cause == change_cause::edit);
        CHECK(rows[1].generation == changed->generation());
        CHECK(rows[2].key == unrelated);
        CHECK(rows[2].kind == change_kind::removed);
        CHECK(rows[2].cause == change_cause::residency);
        CHECK(rows[2].generation == changed->generation());
    }

    TEST_CASE("LeaseOutlivesDocumentDestroy") {
        struct retained_block final : block {
            std::shared_ptr<const int> value;
        };
        std::weak_ptr<const int> payload;
        version_lease surviving;
        {
            document doc;
            auto& draft = doc.draft<retained_block>(center, change_cause::edit);
            draft.value = std::make_shared<const int>(19);
            payload = draft.value;
            surviving = doc.publish();
        }

        const auto* retained = dynamic_cast<const retained_block*>(surviving->find(center));
        REQUIRE(retained != nullptr);
        CHECK(*retained->value == 19);
        CHECK_FALSE(payload.expired());
        surviving = {};
        CHECK(payload.expired());
    }

    TEST_CASE("ReaderLeasesDuringPublishSeeCompleteVersions") {
        document doc;
        const auto write = [&doc](int value) {
            doc.draft<sample_block>(neighbour, change_cause::edit).value = value;
            doc.draft<sample_block>(center, change_cause::edit).value = value;
        };
        write(1);
        doc.publish();
        const auto held = doc.lease_current();
        REQUIRE(is_complete(*held));
        std::latch start(2);
        std::exception_ptr reader_error;
        bool complete = true;
        std::jthread reader([&](const std::stop_token& stop) {
            start.arrive_and_wait();
            try {
                auto previous = held->generation();
                do {
                    const auto lease = doc.lease_current();
                    const auto generation = lease->generation();
                    if (generation < previous || !is_complete(*lease) || held->generation() != 1 ||
                        !is_complete(*held)) {
                        complete = false;
                        break;
                    }
                    previous = generation;
                } while (!stop.stop_requested());
            } catch (...) {
                reader_error = std::current_exception();
            }
        });

        start.arrive_and_wait();
        uint64_t shown = 1;
        bool published = true;
        for (int round = 0; round < 2'000; ++round) {
            // No version with this value is ever complete, so a reader that gets one fails.
            write(-1);
            const auto hidden = doc.prepare();
            if (round % 2)
                doc.abandon();
            shown = doc.next_generation();
            write(static_cast<int>(shown));
            const auto checked = doc.prepare();
            published = doc.publish(*checked) && published;
        }
        reader.request_stop();
        reader.join();
        if (reader_error)
            std::rethrow_exception(reader_error);

        CHECK(complete);
        CHECK(published);
        const auto final = doc.lease_current();
        CHECK(final->generation() == shown);
        CHECK(is_complete(*final));
    }

    TEST_CASE("APreparedVersionStaysHiddenUntilItIsPublished") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto base = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto number = doc.next_generation();
        const auto prepared = doc.prepare();

        CHECK(prepared->generation() == number);
        CHECK(sample_at(*prepared, center).value == 2);
        CHECK(doc.lease_current().get() == base.get());
        CHECK(diff(*base, *doc.lease_current()).empty());
        CHECK(diff(*base, *prepared).size() == 1);
        CHECK(doc.hidden_version_waits());
        CHECK_THROWS_AS(doc.publish(), std::logic_error);
        CHECK(doc.lease_current().get() == base.get());

        REQUIRE(doc.publish(*prepared));
        CHECK_FALSE(doc.hidden_version_waits());
        CHECK(doc.lease_current().get() == prepared.get());
        CHECK(doc.publish(*prepared));
        CHECK(doc.lease_current().get() == prepared.get());
    }

    TEST_CASE("DraftsAfterAPrepareStartFromThePreparedVersion") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 1;
        const auto base = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 2;
        doc.remove(neighbour, change_cause::edit);
        const auto first = doc.prepare();

        CHECK(doc.draft<sample_block>(center, change_cause::edit).value == 2);
        CHECK(doc.draft<sample_block>(neighbour, change_cause::edit).value == 0);
        doc.discard_drafts();
        // The block to remove is only in the prepared version.
        doc.remove(unrelated, change_cause::edit);
        const auto second = doc.prepare();

        CHECK(second->find(center) == first->find(center));
        CHECK(second->find(neighbour) == nullptr);
        CHECK(second->find(unrelated) == nullptr);
        CHECK(doc.lease_current().get() == base.get());
        CHECK(doc.publish(*second));
        CHECK(doc.lease_current().get() == second.get());
    }

    TEST_CASE("AnEditKeepsItsCauseUntilAVersionIsShown") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 1;
        const auto base = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        doc.prepare();
        doc.draft<sample_block>(center, change_cause::residency).value = 3;
        doc.draft<sample_block>(neighbour, change_cause::residency).value = 3;
        doc.prepare();
        doc.remove(center, change_cause::residency);
        const auto shown = doc.prepare();
        REQUIRE(doc.publish(*shown));

        const auto rows = diff(*base, *shown);
        REQUIRE(rows.size() == 2);
        CHECK(rows[0].key == center);
        CHECK(rows[0].kind == change_kind::removed);
        CHECK(rows[0].cause == change_cause::edit);
        CHECK(rows[1].key == neighbour);
        CHECK(rows[1].cause == change_cause::residency);

        doc.draft<sample_block>(center, change_cause::residency).value = 4;
        const auto after = diff(*shown, *doc.publish());
        REQUIRE(after.size() == 1);
        CHECK(after[0].cause == change_cause::residency);
    }

    TEST_CASE("PublishCheckedAfterAnotherPrepareIsRefused") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto base = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto checked = doc.prepare();
        doc.draft<sample_block>(center, change_cause::edit).value = 3;
        const auto newer = doc.prepare();

        CHECK_FALSE(doc.publish(*checked));
        CHECK(doc.lease_current().get() == base.get());
        CHECK(sample_at(*checked, center).value == 2);
        REQUIRE(doc.publish(*newer));
        CHECK(doc.lease_current().get() == newer.get());
    }

    TEST_CASE("PublishCheckedIsRefusedAfterAnythingThatCameAfterTheCheck") {
        document doc;
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto base = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto checked = doc.prepare();
        const auto refused_and_still_hidden = [&](const version& offered) {
            const auto visible = doc.lease_current();
            return !doc.publish(offered) && doc.lease_current().get() == visible.get();
        };

        SUBCASE("A draft waits") {
            doc.draft<sample_block>(center, change_cause::edit).value = 3;
            CHECK(refused_and_still_hidden(*checked));
            CHECK_THROWS_AS(doc.publish(), std::logic_error);
            const auto newer = doc.prepare();
            REQUIRE(doc.publish(*newer));
            CHECK(sample_at(*newer, center).value == 3);
        }
        SUBCASE("A removal waits") {
            doc.remove(center, change_cause::edit);
            CHECK(refused_and_still_hidden(*checked));
            const auto newer = doc.prepare();
            REQUIRE(doc.publish(*newer));
            CHECK(newer->find(center) == nullptr);
        }
        SUBCASE("Abandoned") {
            doc.abandon();
            CHECK(refused_and_still_hidden(*checked));
            CHECK(doc.lease_current().get() == base.get());
        }
        SUBCASE("Something newer is published") {
            doc.draft<sample_block>(center, change_cause::edit).value = 3;
            const auto newer = doc.prepare();
            REQUIRE(doc.publish(*newer));
            CHECK(refused_and_still_hidden(*checked));
            CHECK(doc.lease_current().get() == newer.get());
        }
        SUBCASE("A version of another document") {
            document other;
            other.draft<sample_block>(center, change_cause::edit).value = 1;
            other.publish();
            other.draft<sample_block>(center, change_cause::edit).value = 2;
            const auto foreign = other.prepare();
            REQUIRE(foreign->generation() == checked->generation());
            CHECK(refused_and_still_hidden(*foreign));
            REQUIRE(doc.publish(*checked));
        }
    }

    TEST_CASE("AbandonFreesWhatOnlyTheThrownAwayVersionsHad") {
        struct counted_block final : block {
            std::shared_ptr<const int> value;
        };
        document doc;
        const auto write = [&doc](block_key key, int value) {
            auto& draft = doc.draft<counted_block>(key, change_cause::edit);
            draft.value = std::make_shared<const int>(value);
            return std::weak_ptr<const int>(draft.value);
        };
        const auto shared = write(neighbour, 1);
        const auto visible = write(center, 2);
        doc.publish();

        const auto older = write(center, 3);
        doc.prepare();
        const auto leased = write(center, 4);
        auto lease = doc.prepare();
        CHECK(older.expired());
        const auto waiting = write(unrelated, 5);
        doc.abandon();

        CHECK(waiting.expired());
        CHECK_FALSE(leased.expired());
        lease = {};
        CHECK(leased.expired());

        const auto unleased = write(center, 6);
        doc.prepare();
        doc.abandon();
        CHECK(unleased.expired());
        CHECK_FALSE(shared.expired());
        CHECK_FALSE(visible.expired());
        CHECK(doc.draft<counted_block>(center, change_cause::edit).value == visible.lock());
    }

    TEST_CASE("AProductOfAThrownAwayVersionIsNeverHandedOutAgain") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        constexpr product_key given_product{1, 2, 0, 0, 0};
        const auto build = [](const version& source) {
            return std::make_shared<const int>(sample_at(source, center).value);
        };
        const auto read_given = [&](const version& source) {
            return cache.get_or_build<int>(given_product, given_generation{product_generation(inputs, source)}, source,
                                           [&](const version& snapshot, uint64_t) { return build(snapshot); });
        };
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto thrown = doc.prepare();
        // Held, so the cache can still find both.
        const auto listed = cache.get_or_build<int>(test_product, inputs, *thrown, build);
        const auto given = read_given(*thrown);
        REQUIRE(*listed == 2);
        REQUIRE(*given == 2);
        doc.abandon();

        CHECK(doc.next_generation() > thrown->generation());
        doc.draft<sample_block>(center, change_cause::edit).value = 3;
        const auto next = doc.publish();
        CHECK(next->generation() > thrown->generation());
        CHECK(*cache.get_or_build<int>(test_product, inputs, *next, build) == 3);
        CHECK(*read_given(*next) == 3);
    }

    TEST_CASE("OnlyAShownVersionKeepsItsProductInTheCache") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        const auto build = [](const version& source) {
            return std::make_shared<const int>(sample_at(source, center).value);
        };
        const auto read = [&](const version& source) {
            return cache.get_or_build<int>(test_product, inputs, source, build);
        };
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto base = doc.publish();
        const std::weak_ptr<const int> visible = read(*base);
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto prepared = doc.prepare();

        auto unshown = read(*prepared);
        CHECK(read(*prepared) == unshown);
        CHECK_FALSE(visible.expired());
        const std::weak_ptr<const int> dropped = unshown;
        unshown.reset();
        CHECK(dropped.expired());

        unshown = read(*prepared);
        REQUIRE(doc.publish(*prepared));
        const std::weak_ptr<const int> shown = read(*prepared);
        unshown.reset();
        CHECK_FALSE(shown.expired());
        CHECK(visible.expired());
    }

    TEST_CASE("ProductGenerationTracksNeighbourInputs") {
        document doc;
        constexpr std::array inputs{center, neighbour};
        doc.draft<sample_block>(center, change_cause::edit);
        const auto base = doc.publish();

        doc.draft<sample_block>(neighbour, change_cause::residency);
        const auto with_neighbour = doc.publish();
        doc.draft<sample_block>(unrelated, change_cause::edit);
        const auto with_unrelated = doc.publish();

        CHECK(product_generation(inputs, *base) == base->generation());
        CHECK(product_generation(inputs, *with_neighbour) == with_neighbour->generation());
        CHECK(product_generation(inputs, *with_unrelated) == with_neighbour->generation());
    }

    TEST_CASE("ProductGenerationMovesWhenAnInputIsRemoved") {
        document doc;
        constexpr std::array inputs{center, neighbour};
        doc.draft<sample_block>(neighbour, change_cause::edit);
        const auto first = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit);
        const auto second = doc.publish();
        REQUIRE(sample_at(*second, neighbour).generation() == first->generation());

        doc.remove(neighbour, change_cause::residency);
        const auto removed = doc.publish();
        CHECK(removed->find(neighbour) == nullptr);
        REQUIRE(removed->entries().size() == 1);
        CHECK(removed->entries().front().key == center);
        CHECK(product_generation(inputs, *removed) == removed->generation());

        // Any key of a kind asks for the whole kind, a removed block included.
        doc.draft<sample_block>(unrelated, change_cause::edit);
        const auto last = doc.publish();
        CHECK(second->newest_change(neighbour) == second->generation());
        CHECK(last->newest_change(center) == removed->generation());
        CHECK(last->newest_change(unrelated) == last->generation());
        CHECK(last->newest_change({1, 1, 0, 0, 0}) == 0);
        CHECK(last->newest_change({2, 2, 0, 0, 0}) == 0);
    }

    TEST_CASE("ProductIsReusedWhenInputsUnchanged") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center, neighbour};
        const auto build = [](const version& snapshot) {
            return std::make_shared<const int>(sample_at(snapshot, center).value +
                                               sample_at(snapshot, neighbour).value);
        };
        doc.draft<sample_block>(center, change_cause::edit).value = 3;
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 4;
        const auto base = doc.publish();
        auto first = cache.get_or_build<int>(test_product, inputs, *base, build);
        REQUIRE(first.get() != nullptr);
        CHECK(*first == 7);

        doc.draft<sample_block>(unrelated, change_cause::edit).value = 100;
        const auto with_unrelated = doc.publish();
        CHECK(cache.get_or_build<int>(test_product, inputs, *with_unrelated, build).get() == first.get());

        doc.draft<sample_block>(neighbour, change_cause::edit).value = 8;
        auto changed = doc.publish();
        auto latest = cache.get_or_build<int>(test_product, inputs, *changed, build);
        REQUIRE(latest.get() != nullptr);
        CHECK(*latest == 11);
        CHECK(cache.get_or_build<int>(test_product, inputs, *base, build).get() == first.get());
        CHECK(cache.get_or_build<int>(test_product, inputs, *with_unrelated, build).get() == first.get());

        const std::weak_ptr<const int> historical = first;
        first.reset();
        CHECK(historical.expired());

        const std::weak_ptr<const int> newest = latest;
        latest.reset();
        auto rebuilt = cache.get_or_build<int>(test_product, inputs, *base, build);
        REQUIRE(rebuilt.get() != nullptr);
        CHECK(*rebuilt == 7);
        CHECK(cache.get_or_build<int>(test_product, inputs, *with_unrelated, build).get() == rebuilt.get());
        const std::weak_ptr<const int> rebuilt_history = rebuilt;
        rebuilt.reset();
        CHECK(rebuilt_history.expired());

        changed = {};
        doc.draft<sample_block>(center, change_cause::edit).value = 10;
        doc.publish();
        CHECK_FALSE(newest.expired());
    }

    TEST_CASE("ProductRetentionFollowsSnapshotsWhenInputListsChange") {
        document doc;
        product_cache cache;
        constexpr std::array primary{center};
        constexpr std::array fallback{neighbour};
        const auto read_center = [](const version& snapshot) {
            return std::make_shared<const int>(sample_at(snapshot, center).value);
        };
        const auto read_neighbour = [](const version& snapshot) {
            return std::make_shared<const int>(sample_at(snapshot, neighbour).value);
        };
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 3;
        const auto v1 = doc.publish();
        auto first = cache.get_or_build<int>(test_product, fallback, *v1, read_neighbour);
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto v2 = doc.publish();
        auto primary_value = cache.get_or_build<int>(test_product, primary, *v2, read_center);

        const auto v3 = doc.publish();
        CHECK(cache.get_or_build<int>(test_product, fallback, *v3, read_neighbour).get() == first.get());
        const std::weak_ptr<const int> obsolete = primary_value;
        primary_value.reset();
        CHECK(obsolete.expired());
        const std::weak_ptr<const int> current = first;
        first.reset();
        REQUIRE_FALSE(current.expired());

        auto historical = cache.get_or_build<int>(test_product, primary, *v2, read_center);
        CHECK(*historical == 7);
        const std::weak_ptr<const int> rebuilt = historical;
        historical.reset();
        CHECK(rebuilt.expired());
        CHECK_FALSE(current.expired());

        const auto v4 = doc.publish();
        auto newest = cache.get_or_build<int>(test_product, primary, *v4, read_center);
        CHECK(*newest == 7);
        const std::weak_ptr<const int> latest = newest;
        newest.reset();
        CHECK_FALSE(latest.expired());
        CHECK(current.expired());

        const auto v5 = doc.publish();
        auto fresh_fallback = cache.get_or_build<int>(test_product, fallback, *v5, read_neighbour);
        const std::weak_ptr<const int> fallback_latest = fresh_fallback;
        fresh_fallback.reset();
        const auto retained_fallback = fallback_latest.lock();
        REQUIRE(retained_fallback.get() != nullptr);
        CHECK(latest.expired());

        constexpr std::array extended_fallback{neighbour, unrelated};
        CHECK(cache.get_or_build<int>(test_product, extended_fallback, *v5, read_neighbour).get() !=
              retained_fallback.get());
    }

    TEST_CASE("ProductBuilderCanReadWarmHistoryOfItsOwnKey") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto previous = doc.publish();
        const auto build = [](const version& source) {
            return std::make_shared<const int>(static_cast<const sample_block&>(*source.find(center)).value);
        };
        const auto warm = cache.get_or_build<int>(test_product, inputs, *previous, build);
        doc.draft<sample_block>(center, change_cause::edit).value = 13;
        const auto current = doc.publish();

        const auto result = cache.get_or_build<int>(test_product, inputs, *current, [&](const version& source) {
            const auto historical = cache.get_or_build<int>(test_product, inputs, *previous, build);
            CHECK(historical == warm);
            return std::make_shared<const int>(*historical + *build(source));
        });
        REQUIRE(result.get() != nullptr);
        CHECK(*result == 20);
    }

    TEST_CASE("LazyBuilderCannotRewriteItsInputStamp") {
        document doc;
        product_cache cache;
        const auto initial = doc.lease_current();
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto edited = doc.publish();
        const auto load = [] { return std::vector{center}; };

        const auto current =
            cache.get_or_build<int>(test_product, 1, *edited, load, [](const version& source, auto&& stamp) {
                const auto input_generation = stamp;
                stamp = 0;
                CHECK(input_generation == source.generation());
                return std::make_shared<const int>(sample_at(source, center).value);
            });
        const auto build = [](const version& source, uint64_t) {
            return std::make_shared<const int>(static_cast<int>(source.generation()));
        };
        REQUIRE(current);
        CHECK(cache.get_or_build<int>(test_product, 1, *edited, load, build) == current);
        const auto historical = cache.get_or_build<int>(test_product, 1, *initial, load, build);
        REQUIRE(historical);
        CHECK(*historical == 0);
    }

    TEST_CASE("DocumentsSharingAKeyAndInputListKeepSeparateProducts") {
        document first_doc;
        document second_doc;
        product_cache cache;
        constexpr std::array inputs{center};
        first_doc.draft<sample_block>(center, change_cause::edit).value = 3;
        second_doc.draft<sample_block>(center, change_cause::edit).value = 5;
        const auto first = first_doc.publish();
        const auto second = second_doc.publish();
        REQUIRE(product_generation(inputs, *first) == product_generation(inputs, *second));
        const auto build = [](const version& source) {
            return std::make_shared<const int>(sample_at(source, center).value);
        };
        const auto load = [&] { return std::vector(inputs.begin(), inputs.end()); };
        const auto build_lazy = [&](const version& source, uint64_t) { return build(source); };
        std::array<std::shared_ptr<const int>, 2> listed;
        std::array<std::shared_ptr<const int>, 2> discovered;
        const std::array snapshots{first.get(), second.get()};
        for (std::size_t i = 0; i < snapshots.size(); ++i) {
            listed[i] = cache.get_or_build<int>(test_product, inputs, *snapshots[i], build);
            discovered[i] = cache.get_or_build<int>(test_product, 1, *snapshots[i], load, build_lazy);
        }
        REQUIRE(listed[0]);
        REQUIRE(listed[1]);
        REQUIRE(discovered[0]);
        REQUIRE(discovered[1]);
        CHECK(*listed[0] == 3);
        CHECK(*listed[1] == 5);
        CHECK(*discovered[0] == 3);
        CHECK(*discovered[1] == 5);
        for (std::size_t i = 0; i < snapshots.size(); ++i) {
            CHECK(cache.get_or_build<int>(test_product, inputs, *snapshots[i], build) == listed[i]);
            CHECK(cache.get_or_build<int>(test_product, 1, *snapshots[i], load, build_lazy) == discovered[i]);
        }
    }

    TEST_CASE("AGivenGenerationMatchesNoInputList") {
        document doc;
        product_cache cache;
        const auto snapshot = doc.lease_current();
        const auto build = [](const version&) { return std::make_shared<const int>(1); };
        const auto build_given = [](const version&, uint64_t generation) {
            return std::make_shared<const int>(static_cast<int>(generation) + 2);
        };
        // An empty list has the generation zero too.
        const auto read_given = [&](product_key key, const std::atomic<bool>* retired = nullptr) {
            return cache.get_or_build<int>(key, given_generation{0}, *snapshot, build_given, retired);
        };
        const auto read_listed = [&](product_key key) {
            return cache.get_or_build<int>(key, std::span<const block_key>{}, *snapshot, build);
        };
        constexpr product_key other_product{1, 2, 0, 0, 0}, retired_product{1, 3, 0, 0, 0};
        const auto given = read_given(test_product), listed = read_listed(test_product);
        const auto listed_first = read_listed(other_product), given_second = read_given(other_product);
        CHECK(*given == 2);
        CHECK(*listed == 1);
        CHECK(*listed_first == 1);
        CHECK(*given_second == 2);
        CHECK(read_given(test_product) == given);
        CHECK(read_listed(test_product) == listed);

        const std::atomic<bool> retired{true};
        CHECK(*read_given(retired_product, &retired) == 2);
        CHECK_FALSE(product_cache_test_access::has_int_history(cache, retired_product));
    }

    TEST_CASE("FailedFirstProductBuildLeavesNoHistoryAndCanRetry") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        const auto snapshot = doc.lease_current();

        SUBCASE("No product") {
            const auto empty = cache.get_or_build<int>(test_product, inputs, *snapshot,
                                                       [](const version&) { return std::shared_ptr<const int>{}; });
            CHECK(empty.get() == nullptr);
        }
        SUBCASE("Input collection fails before builder entry") {
            CHECK_THROWS_AS(cache.get_or_build<int>(
                                test_product, 0, *snapshot, []() -> std::vector<block_key> { throw std::bad_alloc{}; },
                                [](const version&, uint64_t) { return std::make_shared<const int>(7); }),
                            std::bad_alloc);
        }
        SUBCASE("Builder throws") {
            CHECK_THROWS_AS(
                cache.get_or_build<int>(test_product, inputs, *snapshot,
                                        [](const version&) -> std::shared_ptr<const int> { throw std::bad_alloc{}; }),
                std::bad_alloc);
        }

        CHECK_FALSE(product_cache_test_access::has_int_history(cache, test_product));
        const auto retry = cache.get_or_build<int>(test_product, inputs, *snapshot,
                                                   [](const version&) { return std::make_shared<const int>(7); });
        REQUIRE(retry.get() != nullptr);
        CHECK(*retry == 7);
    }

    TEST_CASE("DestroyingCacheReleasesProductsWhileVersionsLive") {
        document doc;
        constexpr std::array inputs{center};
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto snapshot = doc.publish();
        std::weak_ptr<const int> cached;
        {
            product_cache cache;
            const auto held = cache.get_or_build<int>(test_product, inputs, *snapshot, [](const version& source) {
                return std::make_shared<const int>(sample_at(source, center).value);
            });
            REQUIRE(held.get() != nullptr);
            cached = held;
        }
        CHECK(cached.expired());
        const auto successor = doc.publish();
        CHECK(product_generation(inputs, *successor) == product_generation(inputs, *snapshot));
        CHECK(cached.expired());
    }

    TEST_CASE("LeaseOwningProductReleasesWithExternalOwners") {
        struct leased_product {
            version_lease snapshot;
        };
        std::weak_ptr<const leased_product> built_product;
        {
            document doc;
            product_cache cache;
            constexpr std::array inputs{center};
            const auto snapshot = doc.lease_current();
            const auto held = cache.get_or_build<leased_product>(test_product, inputs, *snapshot, [&](const version&) {
                auto value = std::make_shared<const leased_product>(doc.lease_current());
                built_product = value;
                return value;
            });
            REQUIRE(held.get() != nullptr);
            CHECK(held->snapshot.get() == snapshot.get());
        }
        CHECK(built_product.expired());
    }

    TEST_CASE("DocumentLineagesBurnFailedReservationsAndStopAtTheLastUntaggedId") {
        constexpr uint64_t last = (uint64_t{1} << 36u) - 1;
        document_lineages sequence(last - 2);
        auto fail = [](auto&, uint64_t, const auto&) { throw std::bad_alloc{}; };
        token_table<registered_document, token_kind::document, decltype(fail)> failing(1, fail);
        khaoz_worldstore_token rejected = 17;
        CHECK_THROWS_AS(static_cast<void>(sequence.create(failing, rejected)), std::bad_alloc);
        CHECK(rejected == 0);

        token_table<registered_document, token_kind::document> documents;
        std::barrier start(2);
        khaoz_worldstore_token first{}, second{};
        khaoz_status concurrent = KHAOZ_ERROR_INTERNAL;
        std::jthread creator([&] {
            start.arrive_and_wait();
            concurrent = sequence.create(documents, first);
        });
        start.arrive_and_wait();
        const auto local = sequence.create(documents, second);
        creator.join();
        REQUIRE(concurrent == KHAOZ_OK);
        REQUIRE(local == KHAOZ_OK);
        std::shared_ptr<registered_document> a, b;
        REQUIRE(documents.acquire(first, a) == KHAOZ_OK);
        REQUIRE(documents.acquire(second, b) == KHAOZ_OK);
        CHECK(std::min(a->lineage, b->lineage) == last - 1);
        CHECK(std::max(a->lineage, b->lineage) == last);
        rejected = first;
        CHECK(sequence.create(documents, rejected) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(rejected == 0);
        CHECK(sequence.create(documents, rejected) == KHAOZ_ERROR_UNSUPPORTED);
        CHECK(rejected == 0);
    }

    TEST_CASE("DocumentOwnerChecksPreserveAliasedStorage") {
        alignas(khaoz_worldstore_token)
            khaoz_worldstore_document_desc desc{static_cast<uint32_t>(sizeof(desc)), khaoz_native_abi_version()};
        void* input = &desc;
        CHECK(khaoz_worldstore_create_document(&desc, static_cast<khaoz_worldstore_token*>(input)) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(desc.byte_size == sizeof(desc));
        CHECK(desc.abi_version == khaoz_native_abi_version());
        khaoz_worldstore_change row{};
        row.generation = 23;
        void* shared = &row.generation;
        CHECK(khaoz_worldstore_read_changes(0, 0, &row, 1, static_cast<khaoz_worldstore_change_counts*>(shared)) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(row.generation == 23);
    }

    TEST_CASE("AbiChangesShortReadReportsRequiredCount") {
        const khaoz_worldstore_document_desc desc{sizeof(desc), khaoz_native_abi_version()};
        khaoz_worldstore_token token{};
        REQUIRE(khaoz_worldstore_create_document(&desc, &token) == KHAOZ_OK);
        std::shared_ptr<document> doc;
        REQUIRE(acquire_document(token, doc) == KHAOZ_OK);

        khaoz_worldstore_lease_info from{};
        REQUIRE(khaoz_worldstore_lease_current(token, &from) == KHAOZ_OK);
        doc->draft<sample_block>(neighbour, change_cause::residency);
        doc->draft<sample_block>(center, change_cause::edit);
        const auto publication = doc->publish();
        khaoz_worldstore_lease_info to{};
        REQUIRE(khaoz_worldstore_lease_current(token, &to) == KHAOZ_OK);
        CHECK(to.generation == publication->generation());
        REQUIRE(khaoz_worldstore_destroy_document(token) == KHAOZ_OK);
        doc.reset();

        khaoz_worldstore_change row{};
        std::memset(&row, 0xA5, sizeof(row));
        std::array<unsigned char, sizeof(row)> sentinel{};
        std::memcpy(sentinel.data(), &row, sizeof(row));
        khaoz_worldstore_change_counts counts{};
        CHECK(khaoz_worldstore_read_changes(from.lease, to.lease, &row, 1, &counts) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.required == 2);
        CHECK(counts.written == 0);
        CHECK(std::memcmp(&row, sentinel.data(), sizeof(row)) == 0);

        std::array<khaoz_worldstore_change, 2> rows{};
        REQUIRE(khaoz_worldstore_read_changes(from.lease, to.lease, rows.data(), 2, &counts) == KHAOZ_OK);
        CHECK(counts.required == 2);
        CHECK(counts.written == 2);
        CHECK(rows[0].key.x == center.x);
        CHECK(rows[0].kind == KHAOZ_WORLDSTORE_ADDED);
        CHECK(rows[0].cause == KHAOZ_WORLDSTORE_EDIT);
        CHECK(rows[0].generation == to.generation);
        CHECK(rows[1].key.x == neighbour.x);
        CHECK(rows[1].cause == KHAOZ_WORLDSTORE_RESIDENCY);

        CHECK(khaoz_worldstore_release_lease(to.lease) == KHAOZ_OK);
        CHECK(khaoz_worldstore_release_lease(from.lease) == KHAOZ_OK);
    }
}

} // namespace
