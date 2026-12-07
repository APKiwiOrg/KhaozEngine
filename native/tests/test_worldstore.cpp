#include "khaoz/khaoz_worldstore.h"
#include "khaoz/worlddata/read.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"

#include <doctest/doctest.h>

#include <array>
#include <atomic>
#include <concepts>
#include <cstring>
#include <exception>
#include <latch>
#include <memory>
#include <thread>

namespace khaoz::worlddata {

struct product_cache_test_access {
    struct scan_gate {
        std::latch entered{1};
        std::latch release{1};
    };

    template <class Builder, class Wait>
    static auto read(product_cache& cache, product_key key, std::span<const block_key> inputs, const version& snapshot,
                     Builder&& build, Wait&& wait) {
        return cache.read_explicit<int, &scan_generation>(key, inputs, snapshot, std::forward<Builder>(build),
                                                          std::forward<Wait>(wait));
    }

    static bool has_int_history(product_cache& cache, product_key key) {
        const std::scoped_lock lock(cache.mutex_);
        return cache.products_.contains({key, std::type_index(typeid(int))});
    }

    static std::size_t int_input_families(product_cache& cache, product_key key) {
        std::shared_ptr<product_cache::shelf> history;
        {
            const std::scoped_lock lock(cache.mutex_);
            const auto found = cache.products_.find({key, std::type_index(typeid(int))});
            if (found == cache.products_.end())
                return 0;
            history = found->second;
        }
        const std::scoped_lock lock(history->index->mutex);
        return history->index->families.size();
    }

    template <class Builder>
    static auto read_with_one_digest(product_cache& cache, product_key key, std::span<const block_key> inputs,
                                     const version& snapshot, Builder&& build) {
        return cache.read_explicit<int, product_generation, &one_digest>(key, inputs, snapshot,
                                                                         std::forward<Builder>(build));
    }

    template <class Inputs, class Builder, class Wait>
    static auto read_lazy(product_cache& cache, product_key key, uint32_t topology, const version& snapshot,
                          Inputs&& load_inputs, Builder&& build, Wait&& wait) {
        const product_cache::product_request request{snapshot, {}, topology};
        return cache.get_or_build<int, &scan_generation>(key, request, std::forward<Inputs>(load_inputs),
                                                         std::forward<Builder>(build), std::forward<Wait>(wait));
    }

    static inline thread_local scan_gate* pause_scan = nullptr;

  private:
    static uint64_t one_digest(const product_cache::product_request&) { return 7; }

    static uint64_t scan_generation(std::span<const block_key> inputs, const version& snapshot) {
        if (auto* gate = std::exchange(pause_scan, nullptr)) {
            gate->entered.count_down();
            gate->release.wait();
        }
        return product_generation(inputs, snapshot);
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

constexpr product_key other_product{1, 1, -2, 4, 5};

template <std::size_t Count> class product_readers {
  public:
    ~product_readers() {
        if (!started_) {
            cancelled_ = true;
            start_.count_down();
        }
    }

    template <class Read> void launch(Read&& read) {
        workers_[launched_] = std::jthread([this, read = std::forward<Read>(read)] {
            ready_.count_down();
            start_.wait();
            if (!cancelled_)
                read();
        });
        ++launched_;
    }

    void start() {
        ready_.wait();
        started_ = true;
        start_.count_down();
    }

  private:
    std::latch ready_{Count};
    std::latch start_{1};
    std::size_t launched_ = 0;
    bool started_ = false;
    bool cancelled_ = false;
    std::array<std::jthread, Count> workers_;
};

const sample_block& sample_at(const version& snapshot, block_key key) {
    const auto* value = dynamic_cast<const sample_block*>(snapshot.find(key));
    REQUIRE(value != nullptr);
    return *value;
}

bool is_complete(const version& snapshot) {
    const auto rows = snapshot.entries();
    if (rows.size() != 2 || rows[0].key != center || rows[1].key != neighbour)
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
        auto publish = [&doc](int value) {
            doc.draft<sample_block>(neighbour, change_cause::edit).value = value;
            doc.draft<sample_block>(center, change_cause::edit).value = value;
            doc.publish();
        };
        constexpr int last = 2'000;
        publish(1);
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
                    if (generation < previous || generation > last || !is_complete(*lease) || held->generation() != 1 ||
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
        for (int value = 2; value <= last; ++value)
            publish(value);
        reader.request_stop();
        reader.join();
        if (reader_error)
            std::rethrow_exception(reader_error);

        CHECK(complete);
        const auto final = doc.lease_current();
        CHECK(final->generation() == last);
        CHECK(is_complete(*final));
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

    TEST_CASE("ProductBuilderRefusesToWaitOnItsOwnFlight") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        const auto snapshot = doc.lease_current();
        const auto build = [](const version&) { return std::make_shared<const int>(7); };
        const auto read_origin = [&](const version&) {
            return cache.get_or_build<int>(test_product, inputs, *snapshot, build);
        };

        SUBCASE("Direct reentry") {
            CHECK_THROWS_AS(cache.get_or_build<int>(test_product, inputs, *snapshot, read_origin),
                            product_dependency_cycle);
        }
        SUBCASE("Reentry through a different key") {
            CHECK_THROWS_AS(cache.get_or_build<int>(test_product, inputs, *snapshot,
                                                    [&](const version& source) {
                                                        return cache.get_or_build<int>(other_product, inputs, source,
                                                                                       read_origin);
                                                    }),
                            product_dependency_cycle);
        }

        const auto retry = cache.get_or_build<int>(test_product, inputs, *snapshot, build);
        REQUIRE(retry.get() != nullptr);
        CHECK(*retry == 7);
    }

    TEST_CASE("ReciprocalProductBuildersRefuseOneDependency") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        constexpr std::array keys{test_product, other_product};
        const auto snapshot = doc.lease_current();
        std::latch in_builders(2);
        std::array<std::shared_ptr<const int>, keys.size()> results;
        std::array<bool, keys.size()> refused{};
        {
            product_readers<keys.size()> readers;
            for (std::size_t i = 0; i < keys.size(); ++i) {
                readers.launch([&, i] {
                    results[i] = cache.get_or_build<int>(keys[i], inputs, *snapshot, [&](const version& source) {
                        in_builders.arrive_and_wait();
                        try {
                            return cache.get_or_build<int>(keys[1 - i], inputs, source, [](const version&) {
                                return std::make_shared<const int>(3);
                            });
                        } catch (const product_dependency_cycle&) {
                            refused[i] = true;
                            return std::make_shared<const int>(7);
                        }
                    });
                });
            }
            readers.start();
        }
        CHECK(refused[0] != refused[1]);
        REQUIRE(results[0].get() != nullptr);
        REQUIRE(results[1].get() != nullptr);
        CHECK(*results[0] == 7);
        CHECK(*results[1] == 7);
    }

    TEST_CASE("OverlappingHistoricalProductReadsBuildOnceWhileAnotherKeyCompletes") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        constexpr uint32_t topology = 1;
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto older = doc.publish();
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 31;
        const auto equivalent = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 13;
        const auto newer = doc.publish();
        const auto load_inputs = [&] { return std::vector(inputs.begin(), inputs.end()); };
        const auto build = [](const version& source, uint64_t) {
            return std::make_shared<const int>(static_cast<const sample_block&>(*source.find(center)).value);
        };
        const std::weak_ptr<const int> newest =
            cache.get_or_build<int>(test_product, topology, *newer, load_inputs, build);
        const auto warm = cache.get_or_build<int>(other_product, topology, *older, load_inputs, build);

        product_cache_test_access::scan_gate scanning;
        std::latch building(1);
        std::latch contender_entered(1);
        std::latch finish_build(1);
        std::latch origin_dropped(1);
        std::latch different_key_done(1);
        std::atomic<int> builds{0};
        std::weak_ptr<const int> original;
        std::shared_ptr<const int> overlapping;
        std::shared_ptr<const int> independent_hit;
        std::shared_ptr<const int> independent;
        {
            product_readers<3> readers;
            readers.launch([&] {
                product_cache_test_access::pause_scan = &scanning;
                original = product_cache_test_access::read_lazy(
                    cache, test_product, topology, *older, load_inputs,
                    [&](const version& source, uint64_t generation) {
                        ++builds;
                        building.count_down();
                        finish_build.wait();
                        return build(source, generation);
                    },
                    [] {});
                origin_dropped.count_down();
            });
            readers.launch([&] {
                building.wait();
                overlapping = product_cache_test_access::read_lazy(
                    cache, test_product, topology, *equivalent, load_inputs,
                    [&](const version& source, uint64_t generation) {
                        ++builds;
                        contender_entered.count_down();
                        return build(source, generation);
                    },
                    [&] {
                        contender_entered.count_down();
                        origin_dropped.wait();
                    });
            });
            readers.launch([&] {
                scanning.entered.wait();
                independent_hit = cache.get_or_build<int>(other_product, topology, *older, load_inputs, build);
                scanning.release.count_down();
                contender_entered.wait();
                independent = cache.get_or_build<int>(other_product, topology, *newer, load_inputs, build);
                different_key_done.count_down();
            });
            readers.start();
            different_key_done.wait();
            finish_build.count_down();
        }

        CHECK(builds.load() == 1);
        REQUIRE(warm.get() != nullptr);
        CHECK(independent_hit == warm);
        REQUIRE(independent.get() != nullptr);
        CHECK(*independent == 13);
        REQUIRE(overlapping.get() != nullptr);
        CHECK(*overlapping == 7);
        CHECK(original.lock() == overlapping);
        overlapping.reset();
        CHECK(original.expired());
        CHECK_FALSE(newest.expired());
    }

    TEST_CASE("ColdHistoricalProductReadsShareTheResultAfterTheOriginDropsIt") {
        document doc;
        product_cache cache;
        constexpr uint32_t old_topology = 1;
        constexpr uint32_t new_topology = 2;
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto older = doc.publish();
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 31;
        const auto equivalent = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 11;
        const auto changed = doc.publish();
        const version* contender = older.get();
        SUBCASE("Same snapshot") {}
        SUBCASE("Different snapshot with equivalent inputs") { contender = equivalent.get(); }
        SUBCASE("Different snapshot with changed inputs") { contender = changed.get(); }
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 13;
        const auto newer = doc.publish();
        const std::weak_ptr<const int> newest = cache.get_or_build<int>(
            test_product, new_topology, *newer, [] { return std::vector{neighbour}; },
            [](const version& source, uint64_t) {
                return std::make_shared<const int>(sample_at(source, neighbour).value);
            });

        std::latch discovering(1);
        std::latch contender_entered(1);
        std::latch origin_dropped(1);
        std::atomic<int> builds{0};
        bool duplicate_discovery = false;
        std::weak_ptr<const int> original;
        std::shared_ptr<const int> overlapping;
        const auto build = [&](const version& source, uint64_t) {
            ++builds;
            return std::make_shared<const int>(static_cast<const sample_block&>(*source.find(center)).value);
        };
        const auto hold_contender = [&] {
            contender_entered.count_down();
            origin_dropped.wait();
        };
        {
            product_readers<2> readers;
            readers.launch([&] {
                original = cache.get_or_build<int>(
                    test_product, old_topology, *older,
                    [&] {
                        discovering.count_down();
                        contender_entered.wait();
                        return std::vector{center};
                    },
                    build);
                origin_dropped.count_down();
            });
            readers.launch([&] {
                discovering.wait();
                overlapping = product_cache_test_access::read_lazy(
                    cache, test_product, old_topology, *contender,
                    [&] {
                        duplicate_discovery = true;
                        hold_contender();
                        return std::vector{center};
                    },
                    build, hold_contender);
            });
            readers.start();
        }

        CHECK_FALSE(duplicate_discovery);
        REQUIRE(overlapping.get() != nullptr);
        if (contender == changed.get()) {
            CHECK(builds.load() == 2);
            CHECK(*overlapping == 11);
            CHECK(original.expired());
        } else {
            CHECK(builds.load() == 1);
            CHECK(*overlapping == 7);
            CHECK(original.lock() == overlapping);
        }
        overlapping.reset();
        CHECK(original.expired());
        CHECK_FALSE(newest.expired());
    }

    TEST_CASE("ValidatingHistoricalReadersReceiveTheCompletedProduct") {
        document doc;
        product_cache cache;
        constexpr uint32_t topology = 1;
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto older = doc.publish();
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 31;
        const auto equivalent = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 13;
        const auto newer = doc.publish();
        const auto load_inputs = [] { return std::vector{center}; };
        const auto build = [](const version& source, uint64_t) {
            return std::make_shared<const int>(static_cast<const sample_block&>(*source.find(center)).value);
        };
        const std::weak_ptr<const int> newest =
            cache.get_or_build<int>(test_product, topology, *newer, load_inputs, build);

        const auto read_overlap = [&](const version& contender_snapshot, bool origin_builds_first) {
            product_cache_test_access::scan_gate scanning;
            std::latch building(1);
            std::atomic<int> builds{0};
            std::weak_ptr<const int> original;
            std::shared_ptr<const int> overlapping;
            {
                product_readers<2> readers;
                readers.launch([&] {
                    if (!origin_builds_first)
                        scanning.entered.wait();
                    original = cache.get_or_build<int>(test_product, topology, *older, load_inputs,
                                                       [&](const version& source, uint64_t generation) {
                                                           ++builds;
                                                           if (origin_builds_first) {
                                                               building.count_down();
                                                               scanning.entered.wait();
                                                           }
                                                           return build(source, generation);
                                                       });
                    scanning.release.count_down();
                });
                readers.launch([&] {
                    if (origin_builds_first)
                        building.wait();
                    product_cache_test_access::pause_scan = &scanning;
                    overlapping = product_cache_test_access::read_lazy(
                        cache, test_product, topology, contender_snapshot, load_inputs,
                        [&](const version& source, uint64_t generation) {
                            ++builds;
                            return build(source, generation);
                        },
                        [] {});
                });
                readers.start();
            }

            CHECK(builds.load() == 1);
            REQUIRE(overlapping.get() != nullptr);
            CHECK(*overlapping == 7);
            CHECK(original.lock() == overlapping);
            overlapping.reset();
            CHECK(original.expired());
            CHECK_FALSE(newest.expired());
        };

        SUBCASE("Identical snapshot validates before a flight is reserved") { read_overlap(*older, false); }
        SUBCASE("Equivalent snapshot validates during a stamped flight") { read_overlap(*equivalent, true); }
    }

    TEST_CASE("ExplicitHistoricalValidationSharesThePublishedProduct") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto older = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto newer = doc.publish();
        const auto build = [](const version& source) {
            return std::make_shared<const int>(sample_at(source, center).value);
        };
        const std::weak_ptr<const int> latest = cache.get_or_build<int>(test_product, inputs, *newer, build);
        product_cache_test_access::scan_gate scanning;
        std::atomic<int> builds{0};
        const auto historical = [&](const version& source) {
            ++builds;
            return build(source);
        };
        std::shared_ptr<const int> result;
        std::weak_ptr<const int> original;
        {
            std::jthread reader([&] {
                product_cache_test_access::pause_scan = &scanning;
                result = product_cache_test_access::read(cache, test_product, inputs, *older, historical, [] {});
            });
            scanning.entered.wait();
            original = cache.get_or_build<int>(test_product, inputs, *older, historical);
            scanning.release.count_down();
        }
        CHECK(builds.load() == 1);
        REQUIRE(result);
        CHECK(result == original.lock());
        result.reset();
        CHECK(original.expired());
        CHECK_FALSE(latest.expired());
    }

    TEST_CASE("HistoricalValidatorReleasesDisplacedProductsWithNewerStamps") {
        document doc;
        product_cache cache;
        const auto initial = doc.lease_current();
        const auto load = [] { return std::vector{center}; };
        const auto build = [](const version&, uint64_t generation) {
            return std::make_shared<const int>(static_cast<int>(generation));
        };
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto first = doc.publish();
        const std::weak_ptr<const int> newest = cache.get_or_build<int>(test_product, 1, *first, load, build);
        uint32_t parked_topology = 1;
        SUBCASE("The parked reader holds an older snapshot of the same inputs") {}
        SUBCASE("The parked reader uses other inputs") { parked_topology = 2; }
        product_cache_test_access::scan_gate scanning;
        std::shared_ptr<const int> historical;
        {
            const std::jthread reader([&] {
                product_cache_test_access::pause_scan = &scanning;
                historical = product_cache_test_access::read_lazy(cache, test_product, parked_topology, *initial, load,
                                                                  build, [] {});
            });
            scanning.entered.wait();
            auto displaced = newest;
            for (const int value : {2, 3, 4}) {
                doc.draft<sample_block>(center, change_cause::edit).value = value;
                const auto snapshot = doc.publish();
                const std::weak_ptr<const int> next = cache.get_or_build<int>(test_product, 1, *snapshot, load, build);
                CHECK(displaced.expired());
                displaced = next;
            }
            const auto later = doc.publish();
            const auto unrelated_inputs =
                cache.get_or_build<int>(test_product, 3, *later, [] { return std::vector{unrelated}; }, build);
            CHECK(displaced.expired());
            scanning.release.count_down();
        }
        REQUIRE(historical);
        CHECK(*historical == 0);
    }

    TEST_CASE("ParkedReaderRetainsOnlyTheNewestProductItCanStillMatch") {
        document doc;
        product_cache cache;
        std::array<version_lease, 3> edits;
        for (auto& edit : edits) {
            doc.draft<sample_block>(center, change_cause::edit).value = 1;
            edit = doc.publish();
        }
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 31;
        const auto current = doc.publish();
        std::atomic<int> builds{0};
        const auto load = [] { return std::vector{center}; };
        const auto build = [&](const version&, uint64_t generation) {
            ++builds;
            return std::make_shared<const int>(static_cast<int>(generation));
        };
        const auto other_inputs = cache.get_or_build<int>(
            test_product, 2, *current, [] { return std::vector{unrelated}; },
            [](const version&, uint64_t) { return std::make_shared<const int>(0); });
        product_cache_test_access::scan_gate scanning;
        std::weak_ptr<const int> retained;
        std::shared_ptr<const int> parked;
        {
            const std::jthread reader([&] {
                product_cache_test_access::pause_scan = &scanning;
                parked = product_cache_test_access::read_lazy(cache, test_product, 1, *current, load, build, [] {});
            });
            scanning.entered.wait();
            for (const auto& edit : edits) {
                const std::weak_ptr<const int> next = cache.get_or_build<int>(test_product, 1, *edit, load, build);
                CHECK(retained.expired());
                CHECK_FALSE(next.expired());
                retained = next;
            }
            scanning.release.count_down();
        }
        CHECK(builds.load() == 3);
        REQUIRE(parked);
        CHECK(parked == retained.lock());
    }

    TEST_CASE("ReaderReleasesRetentionWhileAnotherCallPublishes") {
        // A relaxed flag orders the resume after the second publication without handing TSan a
        // happens-before edge that the cache itself did not create.
        struct parking_number {
            int number;
            std::latch* releasing;
            const std::atomic<bool>* resume;
            ~parking_number() {
                releasing->count_down();
                while (!resume->load(std::memory_order_relaxed))
                    std::this_thread::yield();
            }
        };
        document doc;
        product_cache cache;
        std::array<version_lease, 4> edits;
        for (auto& edit : edits) {
            doc.draft<sample_block>(center, change_cause::edit).value = 1;
            edit = doc.publish();
        }
        const auto load = [] { return std::vector{center}; };
        const auto build = [](const version&, uint64_t generation) {
            return std::make_shared<const int>(static_cast<int>(generation));
        };
        std::latch releasing(1);
        std::atomic<bool> resume{false};
        cache.get_or_build<int>(test_product, 1, *edits[0], load, [&](const version&, uint64_t generation) {
            const auto holder = std::make_shared<parking_number>(static_cast<int>(generation), &releasing, &resume);
            return std::shared_ptr<const int>(holder, &holder->number);
        });
        product_cache_test_access::scan_gate scanning;
        std::shared_ptr<const int> resumed;
        {
            const std::jthread reader([&] {
                product_cache_test_access::pause_scan = &scanning;
                resumed = product_cache_test_access::read_lazy(cache, test_product, 1, *edits[1], load, build, [] {});
            });
            scanning.entered.wait();
            const auto displacing = cache.get_or_build<int>(test_product, 1, *edits[2], load, build);
            scanning.release.count_down();
            releasing.wait();
            const auto published =
                cache.get_or_build<int>(test_product, 2, *edits[3], [] { return std::vector{neighbour}; }, build);
            resume.store(true, std::memory_order_relaxed);
            REQUIRE(displacing);
            REQUIRE(published);
            CHECK(*displacing == 3);
            CHECK(*published == 0);
        }
        REQUIRE(resumed);
        CHECK(*resumed == 2);
    }

    TEST_CASE("ExplicitAdmissionReleasesOtherEqualLengthFamilies") {
        document doc;
        product_cache cache;
        const auto base = doc.lease_current();
        const auto build = [](const version&) { return std::make_shared<const int>(7); };
        const std::array target{center, neighbour};
        const std::array reversed{neighbour, center};
        const std::array other{center, unrelated};
        auto reversed_alias = cache.get_or_build<int>(test_product, reversed, *base, build);
        auto other_alias = cache.get_or_build<int>(test_product, other, *base, build);
        const std::array replacement{unrelated, neighbour};
        std::shared_ptr<const int> prior;
        SUBCASE("A build displaces the matching latest value") {}
        SUBCASE("A completed hit displaces the matching latest value") {
            prior = cache.get_or_build<int>(test_product, replacement, *base, build);
        }
        const std::weak_ptr<const int> expected = cache.get_or_build<int>(test_product, target, *base, build);
        const std::weak_ptr<const int> reversed_value = reversed_alias;
        const std::weak_ptr<const int> other_value = other_alias;
        const auto current = doc.publish();
        product_cache_test_access::scan_gate admission;
        std::shared_ptr<const int> result;
        {
            std::jthread reader([&] {
                product_cache_test_access::pause_scan = &admission;
                result = product_cache_test_access::read(cache, test_product, target, *current, build, [] {});
            });
            admission.entered.wait();
            reversed_alias.reset();
            other_alias.reset();
            CHECK(reversed_value.expired());
            CHECK(other_value.expired());
            auto promoted = cache.get_or_build<int>(test_product, replacement, *current, build);
            if (prior)
                CHECK(promoted == prior);
            CHECK_FALSE(expected.expired());
            admission.release.count_down();
        }
        REQUIRE(result);
        CHECK(result == expected.lock());
    }

    TEST_CASE("LazyBuilderCannotRewriteItsInputStamp") {
        document doc;
        product_cache cache;
        const auto initial = doc.lease_current();
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto edited = doc.publish();
        const auto load = [] { return std::vector{center}; };
        const auto value_of = [](const version& source) {
            return std::make_shared<const int>(static_cast<int>(source.generation()));
        };
        std::latch rewritten(1);
        std::latch joined(1);
        std::atomic<int> builds{0};
        std::shared_ptr<const int> built;
        std::shared_ptr<const int> shared;
        {
            product_readers<2> readers;
            readers.launch([&] {
                built = cache.get_or_build<int>(test_product, 1, *edited, load,
                                                [&](const version& source, uint64_t& stamp) {
                                                    ++builds;
                                                    stamp = 0;
                                                    rewritten.count_down();
                                                    joined.wait();
                                                    return value_of(source);
                                                });
            });
            readers.launch([&] {
                rewritten.wait();
                shared = product_cache_test_access::read_lazy(
                    cache, test_product, 1, *edited, load,
                    [&](const version& source, uint64_t) {
                        ++builds;
                        joined.count_down();
                        return value_of(source);
                    },
                    [&] { joined.count_down(); });
            });
            readers.start();
        }
        CHECK(builds.load() == 1);
        REQUIRE(built);
        CHECK(shared == built);
        const auto historical = cache.get_or_build<int>(
            test_product, 1, *initial, load, [&](const version& source, uint64_t) { return value_of(source); });
        REQUIRE(historical);
        CHECK(*historical == 0);
    }

    TEST_CASE("PublicationRunsNoScanForAValidatingPeer") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        doc.draft<sample_block>(center, change_cause::edit).value = 1;
        const auto older = doc.publish();
        doc.draft<sample_block>(unrelated, change_cause::edit).value = 31;
        const auto equivalent = doc.publish();
        doc.draft<sample_block>(center, change_cause::edit).value = 2;
        const auto newer = doc.publish();
        const auto build = [](const version& source) {
            return std::make_shared<const int>(sample_at(source, center).value);
        };
        const auto latest = cache.get_or_build<int>(test_product, inputs, *newer, build);
        product_cache_test_access::scan_gate validating;
        product_cache_test_access::scan_gate peer_scan;
        std::shared_ptr<const int> validated;
        std::shared_ptr<const int> published;
        {
            const std::jthread reader([&] {
                product_cache_test_access::pause_scan = &validating;
                validated = product_cache_test_access::read(cache, test_product, inputs, *equivalent, build, [] {});
            });
            validating.entered.wait();
            published = product_cache_test_access::read(
                cache, test_product, inputs, *older,
                [&](const version& source) {
                    product_cache_test_access::pause_scan = &peer_scan;
                    return build(source);
                },
                [] {});
            CHECK(std::exchange(product_cache_test_access::pause_scan, nullptr) == &peer_scan);
            validating.release.count_down();
        }
        REQUIRE(published);
        CHECK(validated == published);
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

    TEST_CASE("InputListsSharingADigestNeverShareProducts") {
        document doc;
        product_cache cache;
        constexpr std::array listed{center};
        constexpr std::array colliding{neighbour};
        doc.draft<sample_block>(center, change_cause::edit).value = 3;
        doc.draft<sample_block>(neighbour, change_cause::edit).value = 5;
        const auto snapshot = doc.publish();
        const auto fetch = [&](std::span<const block_key> inputs) {
            return product_cache_test_access::read_with_one_digest(
                cache, test_product, inputs, *snapshot,
                [&](const version& source) { return std::make_shared<const int>(sample_at(source, inputs[0]).value); });
        };
        const auto first = fetch(listed);
        const auto other = fetch(colliding);
        REQUIRE(first);
        REQUIRE(other);
        CHECK(*first == 3);
        CHECK(*other == 5);
        CHECK(fetch(listed) == first);
        const auto again = fetch(colliding);
        REQUIRE(again);
        CHECK(*again == 5);
        CHECK(fetch(listed) == first);
    }

    TEST_CASE("ReleasedInputListsLeaveNoFamilyMetadata") {
        document doc;
        product_cache cache;
        const auto snapshot = doc.lease_current();
        const auto build = [](const version&) { return std::make_shared<const int>(7); };
        constexpr std::array retained{center};
        constexpr std::array<std::array<block_key, 1>, 2> released{{{neighbour}, {unrelated}}};
        std::array<std::shared_ptr<const int>, released.size()> aliases;
        for (std::size_t i = 0; i < released.size(); ++i)
            aliases[i] = cache.get_or_build<int>(test_product, released[i], *snapshot, build);
        const auto kept = cache.get_or_build<int>(test_product, retained, *snapshot, build);
        aliases = {};
        CHECK(cache.get_or_build<int>(test_product, retained, *snapshot, build) == kept);
        CHECK(product_cache_test_access::int_input_families(cache, test_product) == 1);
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

    TEST_CASE("ProductFlightFailureReachesJoinedReaders") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        const auto snapshot = doc.lease_current();
        std::latch building(1);
        std::latch joined(1);
        bool builder_failed = false;
        bool joined_reader_failed = false;
        {
            product_readers<2> readers;
            readers.launch([&] {
                try {
                    cache.get_or_build<int>(test_product, inputs, *snapshot,
                                            [&](const version&) -> std::shared_ptr<const int> {
                                                building.count_down();
                                                joined.wait();
                                                throw std::bad_alloc{};
                                            });
                } catch (const std::bad_alloc&) {
                    builder_failed = true;
                }
            });
            readers.launch([&] {
                building.wait();
                try {
                    product_cache_test_access::read(
                        cache, test_product, inputs, *snapshot,
                        [&](const version&) {
                            joined.count_down();
                            return std::make_shared<const int>(7);
                        },
                        [&] { joined.count_down(); });
                } catch (const std::bad_alloc&) {
                    joined_reader_failed = true;
                }
            });
            readers.start();
        }
        CHECK(builder_failed);
        CHECK(joined_reader_failed);
        CHECK_FALSE(product_cache_test_access::has_int_history(cache, test_product));
    }

    TEST_CASE("FailedDiscoveryReachesJoinedReadersAndCanRetryOnTheSameHistory") {
        document doc;
        product_cache cache;
        const auto first = doc.lease_current();
        const auto later = doc.publish();
        constexpr std::array inputs{center};
        const auto explicit_value = cache.get_or_build<int>(
            test_product, inputs, *later, [](const version&) { return std::make_shared<const int>(3); });
        const auto build = [](const version&, uint64_t) { return std::make_shared<const int>(7); };
        std::latch discovering(1);
        std::latch joined(1);
        bool owner_failed = false;
        bool waiter_failed = false;
        {
            product_readers<2> readers;
            readers.launch([&] {
                try {
                    cache.get_or_build<int>(
                        test_product, 0, *first,
                        [&]() -> std::vector<block_key> {
                            discovering.count_down();
                            joined.wait();
                            throw std::bad_alloc{};
                        },
                        build);
                } catch (const std::bad_alloc&) {
                    owner_failed = true;
                }
            });
            readers.launch([&] {
                discovering.wait();
                try {
                    product_cache_test_access::read_lazy(
                        cache, test_product, 0, *later,
                        [&] {
                            joined.count_down();
                            return std::vector{center};
                        },
                        build, [&] { joined.count_down(); });
                } catch (const std::bad_alloc&) {
                    waiter_failed = true;
                }
            });
            readers.start();
        }
        CHECK(owner_failed);
        CHECK(waiter_failed);
        const auto retry = cache.get_or_build<int>(test_product, 0, *later, [] { return std::vector{center}; }, build);
        REQUIRE(retry);
        CHECK(*retry == 7);
        CHECK(retry != explicit_value);
    }

    TEST_CASE("RetiringAnInFlightProductDetachesItsRetention") {
        document doc;
        product_cache cache;
        constexpr std::array inputs{center};
        doc.draft<sample_block>(center, change_cause::edit).value = 7;
        const auto snapshot = doc.publish();
        constexpr std::array other_inputs{neighbour};
        const std::weak_ptr<const int> primed = cache.get_or_build<int>(
            test_product, other_inputs, *snapshot, [](const version&) { return std::make_shared<const int>(3); });
        std::latch entered(1);
        std::latch finish(1);
        std::shared_ptr<const int> retired;
        std::shared_ptr<const int> replacement;
        {
            const std::jthread worker([&] {
                retired = cache.get_or_build<int>(test_product, inputs, *snapshot, [&](const version& source) {
                    entered.count_down();
                    finish.wait();
                    return std::make_shared<const int>(static_cast<const sample_block&>(*source.find(center)).value);
                });
            });
            entered.wait();
            cache.retire<int>(test_product);
            CHECK(primed.expired());
            finish.count_down();
            replacement = cache.get_or_build<int>(test_product, inputs, *snapshot, [](const version& source) {
                return std::make_shared<const int>(sample_at(source, center).value);
            });
        }
        REQUIRE(retired.get() != nullptr);
        REQUIRE(replacement.get() != nullptr);
        CHECK(*retired == 7);
        CHECK(*replacement == 7);
        CHECK(retired.get() != replacement.get());
        CHECK(cache
                  .get_or_build<int>(test_product, inputs, *snapshot,
                                     [](const version& source) {
                                         return std::make_shared<const int>(sample_at(source, center).value);
                                     })
                  .get() == replacement.get());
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

    TEST_CASE("AbiChangesShortReadReportsRequiredCount") {
        const khaoz_worldstore_document_desc desc{sizeof(desc), KHAOZ_NATIVE_ABI_VERSION};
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
