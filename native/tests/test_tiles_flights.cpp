#include "counted_allocations.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tiles_channel_edits.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/tiles/channel_cache.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <latch>
#include <list>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <thread>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata {

struct product_flights_test_access {
    static void observe(product_flights::observer observer) noexcept { product_flights::observer_ = observer; }
};

} // namespace khaoz::worlddata

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::worlddata::tiles::tile_channel;
namespace test = khaoz::test;
namespace channels = khaoz::test::channels;
using channels::admitted_interiors;
using channels::admitted_products;
using channels::digests_of;
using channels::every_channel;
using channels::generations_of;
using channels::handles_of;
using channels::home;
using channels::request_of;

constexpr region_coord east{1, 0}, north{0, 1};

/// Where a thread stops, and what it does there once it may go on.
struct stop {
    flight_step step;
    std::uint32_t product;
    std::function<void()> then = [] {};
};

enum class arrival : std::uint8_t { none, stopped, waiting, returned };

/// A thread that reads. It never outlives the test, whatever a check says.
class reader_thread {
  public:
    reader_thread(std::optional<stop> at, std::function<void()> read)
        : at_(std::move(at)), thread_([this, run = std::move(read)] {
              current_ = this;
              product_flights_test_access::observe(
                  // NOLINTNEXTLINE(bugprone-exception-escape): An exception here has to end the test program.
                  [](flight_step step, const product_key& key) noexcept { current_->reach(step, key.kind); });
              run();
              product_flights_test_access::observe(nullptr);
              arrive(arrival::returned);
          }) {}

    /// The first of these that happened: it stopped, it waits for another build, or it is done.
    [[nodiscard]] arrival arrived() const {
        arrived_.wait();
        return arrival_.load();
    }

    void go_on() {
        if (!std::exchange(released_, true))
            go_on_.count_down();
    }

    void join() {
        if (thread_.joinable())
            thread_.join();
    }

    /// The products that this thread has built, as their bits. Read it after the join.
    [[nodiscard]] std::uint32_t built() const noexcept { return built_; }

    /// Stops the calling reader here instead of at a step.
    static void stop_here() {
        current_->arrive(arrival::stopped);
        current_->go_on_.wait();
    }

  private:
    void arrive(arrival how) noexcept {
        auto first = arrival::none;
        if (arrival_.compare_exchange_strong(first, how))
            arrived_.count_down();
    }

    void reach(flight_step step, std::uint32_t product) {
        if (step == flight_step::building)
            built_ |= product;
        if (at_ && at_->step == step && at_->product == product) {
            // Once, because what it does then can read as well.
            const auto then = std::move(at_->then);
            at_.reset();
            stop_here();
            then();
        } else if (step == flight_step::waiting) {
            arrive(arrival::waiting);
        }
    }

    inline static thread_local reader_thread* current_ = nullptr;

    std::optional<stop> at_;
    std::uint32_t built_ = 0;
    bool released_ = false;
    std::atomic<arrival> arrival_{arrival::none};
    std::latch arrived_{1}, go_on_{1};
    std::jthread thread_;
};

struct region_answer {
    khaoz_status status = KHAOZ_ERROR_UNSUPPORTED;
    tile_region_products products;
    region_read_refusal refusal{{}, region_read_refusal_reason::InvalidMask, true, {1, 1, 1, 1, 1}};

    void read(tile_product_cache& cache, const version_lease& snapshot, const region_read_request& request) noexcept {
        status = read_region_products(cache, snapshot, request, products, refusal);
    }

    /// No slot is left, and the record is empty.
    void check_failed(khaoz_status expected) const {
        CHECK(status == expected);
        CHECK((handles_of(products) == channels::slot_values<std::shared_ptr<const void>>{}));
        CHECK((refusal.reason == region_read_refusal_reason::None));
        CHECK(refusal.request.mask == 0);
        CHECK_FALSE(refusal.has_key);
    }

    void check_refused(region_read_refusal_reason reason, const region_read_request& request) const {
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((handles_of(products) == channels::slot_values<std::shared_ptr<const void>>{}));
        CHECK((refusal.reason == reason));
        CHECK((refusal.request.region == request.region));
        CHECK(refusal.request.plane == request.plane);
        CHECK(refusal.request.mask == request.mask);
        CHECK(refusal.request.expected_lineage == request.expected_lineage);
        CHECK(refusal.request.expected_binding == request.expected_binding);
        CHECK_FALSE(refusal.has_key);
    }
};

struct region_reader_thread {
    region_answer answer;
    reader_thread thread;

    region_reader_thread(tile_product_cache& cache, const version_lease& snapshot, const region_read_request& request,
                         std::optional<stop> at)
        : thread(std::move(at), [this, &cache, &snapshot, request] { answer.read(cache, snapshot, request); }) {}
};

struct interiors_answer {
    khaoz_status status = KHAOZ_ERROR_UNSUPPORTED;
    std::shared_ptr<const world_interiors> interiors;
    region_read_refusal refusal{{}, region_read_refusal_reason::InvalidMask, true, {1, 1, 1, 1, 1}};

    void read(tile_product_cache& cache, const version_lease& snapshot, const world_read_request& request) noexcept {
        status = read_world_interiors(cache, snapshot, request, interiors, refusal);
    }
};

/// Lets every thread go on before it waits for one of them.
template <class Reader> class crew {
  public:
    crew() = default;
    ~crew() { finish(); }
    crew(const crew&) = delete;
    crew& operator=(const crew&) = delete;

    template <class... Arguments> Reader& start(Arguments&&... arguments) {
        return readers_.emplace_back(std::forward<Arguments>(arguments)...);
    }

    void finish() {
        for (auto& reader : readers_)
            thread_of(reader).go_on();
        for (auto& reader : readers_)
            thread_of(reader).join();
    }

  private:
    static reader_thread& thread_of(reader_thread& reader) { return reader; }
    static reader_thread& thread_of(region_reader_thread& reader) { return reader.thread; }

    std::list<Reader> readers_;
};

using region_crew = crew<region_reader_thread>;

/// Three regions with two planes. The second version has another name, so every channel keeps its generation.
struct renamed_world {
    test::product_document document;
    test::product_input world = channels::keyed_world({home, east, north});
    test::product_publication first = document.publish(world), second = publish_renamed();
    version_lease before{first.snapshot}, after{second.snapshot};
    khaoz_tiles_read_context context = first.context;

    [[nodiscard]] region_read_request ask(std::uint32_t mask, region_coord region = home,
                                          std::int32_t plane = 0) const {
        return request_of(context, region, plane, mask);
    }

  private:
    test::product_publication publish_renamed() {
        world.header.display_name = std::string("renamed");
        world.same_catalog = true;
        return document.publish(world);
    }
};

using weak_products = channels::slot_values<std::weak_ptr<const void>>;

weak_products weaken(const tile_region_products& products) {
    return channels::each_slot(products, [](const auto& slot) { return std::weak_ptr<const void>(slot); });
}

std::size_t kept_count(const weak_products& products) {
    std::size_t kept = 0;
    for (const auto& product : products)
        kept += product.expired() ? 0 : 1;
    return kept;
}

/// Empties the slots, so that only the cache can still hold a product.
weak_products let_go(tile_region_products& products) { return weaken(std::exchange(products, {})); }

/// A product that says when it ends.
struct ending_product {
    std::function<void()> at_end;

    explicit ending_product(std::function<void()> run) : at_end(std::move(run)) {}
    ending_product(const ending_product&) = delete;
    ending_product& operator=(const ending_product&) = delete;
    // NOLINTNEXTLINE(bugprone-exception-escape): An exception here has to end the test program.
    ~ending_product() { at_end(); }
};

std::shared_ptr<const ending_product> quiet_product(const version&, std::uint64_t) {
    return std::make_shared<const ending_product>([] {});
}

} // namespace

TEST_SUITE("tiles_flights") {
    TEST_CASE("ReadersShareTheChannelsThatTheyBothAskFor") {
        const renamed_world world;
        tile_product_cache cache, other_cache;
        region_crew readers;
        auto& builder =
            readers.start(cache, world.before, world.ask(Height | Ground), stop{flight_step::building, Ground});
        REQUIRE(builder.thread.arrived() == arrival::stopped);

        auto& walker = readers.start(cache, world.before, world.ask(Ground | Walk), std::nullopt);
        auto& swimmer = readers.start(cache, world.before, world.ask(Ground | Water), std::nullopt);
        CHECK(walker.thread.arrived() == arrival::waiting);
        CHECK(swimmer.thread.arrived() == arrival::waiting);

        // Another version with the same stamp builds for itself, and the cache keeps one of the two.
        auto& renamed = readers.start(cache, world.after, world.ask(Ground), std::nullopt);
        CHECK(renamed.thread.arrived() == arrival::returned);
        auto& elsewhere = readers.start(other_cache, world.before, world.ask(Ground), std::nullopt);
        CHECK(elsewhere.thread.arrived() == arrival::returned);
        auto& upstairs = readers.start(cache, world.before, world.ask(Height | Ground, home, 1), std::nullopt);
        CHECK(upstairs.thread.arrived() == arrival::returned);
        auto wrong = world.ask(Ground);
        ++wrong.expected_binding;
        auto& stranger = readers.start(cache, world.before, wrong, std::nullopt);
        CHECK(stranger.thread.arrived() == arrival::returned);
        readers.finish();

        stranger.answer.check_refused(region_read_refusal_reason::WrongCatalog, wrong);
        CHECK(stranger.thread.built() == 0);
        for (const auto* reader : {&builder, &walker, &swimmer, &renamed, &elsewhere, &upstairs})
            CHECK(reader->answer.status == KHAOZ_OK);
        CHECK(builder.thread.built() == (Height | Ground));
        CHECK(walker.thread.built() == Walk);
        CHECK(swimmer.thread.built() == Water);
        CHECK(renamed.thread.built() == Ground);
        const auto ground = builder.answer.products.ground;
        REQUIRE((ground != nullptr));
        for (const auto* reader : {&walker, &swimmer, &renamed})
            CHECK((reader->answer.products.ground == ground));
        CHECK((elsewhere.answer.products.ground != ground));
        CHECK((upstairs.answer.products.ground != ground));
        CHECK((admitted_products(cache, world.before, world.ask(Ground)).ground == ground));
    }

    TEST_CASE("TwoProductTypesUnderOneKeyBuildApart") {
        const renamed_world world;
        const auto key = cache_key(Height, home);
        product_flights flights;
        flight_outcome<std::int32_t> number;
        flight_outcome<std::string> text;
        bool number_retired = false, text_retired = true;
        crew<reader_thread> readers;
        auto& counter = readers.start(std::nullopt, [&] {
            number = flights.share<std::int32_t>(key, *world.before, [&](const std::atomic<bool>& retired) {
                reader_thread::stop_here();
                number_retired = retired.load();
                return std::make_shared<const std::int32_t>(7);
            });
        });
        REQUIRE(counter.arrived() == arrival::stopped);
        auto& writer = readers.start(std::nullopt, [&] {
            text = flights.share<std::string>(key, *world.before, [&](const std::atomic<bool>& retired) {
                reader_thread::stop_here();
                text_retired = retired.load();
                return std::make_shared<const std::string>("seven");
            });
        });
        // It builds its own product and does not wait for one of the other type.
        REQUIRE(writer.arrived() == arrival::stopped);
        // A retire reaches the builds of its own type alone.
        static_cast<void>(flights.retire<std::int32_t>(key, [] { return 0; }));
        readers.finish();

        CHECK(number.status == KHAOZ_OK);
        CHECK(text.status == KHAOZ_OK);
        REQUIRE((number.product != nullptr));
        REQUIRE((text.product != nullptr));
        CHECK(*number.product == 7);
        CHECK(*text.product == "seven");
        CHECK(number_retired);
        CHECK_FALSE(text_retired);
    }

    TEST_CASE("TwoPlanesShareTheBuildOfABatch") {
        const renamed_world world;
        tile_product_cache cache;
        region_crew readers;
        auto& builder = readers.start(cache, world.before, world.ask(Cover), stop{flight_step::building, Cover});
        REQUIRE(builder.thread.arrived() == arrival::stopped);
        auto& upstairs = readers.start(cache, world.before, world.ask(Cover | CoverFlat, home, 1), std::nullopt);
        CHECK(upstairs.thread.arrived() == arrival::waiting);
        auto& flat = readers.start(cache, world.before, world.ask(CoverFlat), std::nullopt);
        CHECK(flat.thread.arrived() == arrival::returned);
        auto& beside = readers.start(cache, world.before, world.ask(Cover, east), std::nullopt);
        CHECK(beside.thread.arrived() == arrival::returned);
        bool retired = false;
        SUBCASE("which the cache keeps") {}
        SUBCASE("which a retire of either plane drops") {
            cache.retire(home, 1, Cover);
            retired = true;
        }
        readers.finish();

        const auto batch = builder.answer.products.cover;
        REQUIRE((batch != nullptr));
        CHECK((upstairs.answer.products.cover == batch));
        CHECK((upstairs.answer.products.cover_flat == flat.answer.products.cover_flat));
        CHECK(builder.thread.built() == Cover);
        CHECK(upstairs.thread.built() == 0);
        CHECK(flat.thread.built() == CoverFlat);
        CHECK((beside.answer.products.cover != batch));
        CHECK((admitted_products(cache, world.before, world.ask(Cover, home, 1)).cover == batch) == !retired);
    }

    TEST_CASE("ReadersShareTheBuildOfTheInteriors") {
        const renamed_world world;
        const auto request = channels::world_request_of(world.context);
        const stop in_build{flight_step::building, interiors_product};
        tile_product_cache cache;
        interiors_answer first, second, renamed;
        SUBCASE("and get one product") {
            crew<reader_thread> readers;
            auto& builder = readers.start(in_build, [&] { first.read(cache, world.before, request); });
            REQUIRE(builder.arrived() == arrival::stopped);
            auto& waiter = readers.start(std::nullopt, [&] { second.read(cache, world.before, request); });
            CHECK(waiter.arrived() == arrival::waiting);
            auto& other = readers.start(std::nullopt, [&] { renamed.read(cache, world.after, request); });
            CHECK(other.arrived() == arrival::returned);
            // No bit names them, so nothing here reaches the build.
            for (const auto region : {home, east})
                cache.retire(region, 0, ~std::uint32_t{0});
            readers.finish();
            CHECK(waiter.built() == 0);
            for (const auto* answer : {&first, &second, &renamed}) {
                CHECK(answer->status == KHAOZ_OK);
                CHECK((answer->interiors == first.interiors));
            }
            CHECK((admitted_interiors(cache, world.before, world.context) == first.interiors));
        }
        SUBCASE("and a failure, after which the next read builds") {
            // The builder meets short settings that the check has let pass.
            test::product_document document;
            auto input = channels::keyed_world({home, east, north});
            input.residents.at(1).planes.front().settings.emplace(1);
            const auto broken = document.publish_drafted(input);
            const version_lease snapshot(broken.snapshot);
            snapshot->remember(version_fact::interiors_sound);
            const auto asked = channels::world_request_of(broken.context);
            crew<reader_thread> readers;
            auto& builder = readers.start(in_build, [&] { first.read(cache, snapshot, asked); });
            REQUIRE(builder.arrived() == arrival::stopped);
            auto& waiter = readers.start(std::nullopt, [&] { second.read(cache, snapshot, asked); });
            CHECK(waiter.arrived() == arrival::waiting);
            readers.finish();
            auto& next = readers.start(std::nullopt, [&] { renamed.read(cache, snapshot, asked); });
            CHECK(next.arrived() == arrival::returned);
            readers.finish();
            CHECK(next.built() == interiors_product);
            for (const auto* answer : {&first, &second, &renamed}) {
                CHECK(answer->status == KHAOZ_ERROR_INTERNAL);
                CHECK((answer->interiors == nullptr));
                CHECK((answer->refusal.reason == region_read_refusal_reason::None));
                CHECK_FALSE(answer->refusal.has_key);
            }
        }
    }

    TEST_CASE("ALookupThatFoundNothingLooksAgain") {
        const renamed_world world;
        tile_product_cache cache;
        region_crew readers;
        auto& late = readers.start(cache, world.before, world.ask(Height), stop{flight_step::missed, Height});
        REQUIRE(late.thread.arrived() == arrival::stopped);
        auto stored = admitted_products(cache, world.before, world.ask(Height));
        SUBCASE("and finds what another read has stored") {
            readers.finish();
            CHECK((late.answer.products.height == stored.height));
            CHECK(late.thread.built() == 0);
        }
        SUBCASE("and builds what a retire has dropped") {
            cache.retire(home, 0, Height);
            CHECK(kept_count(let_go(stored)) == 0);
            readers.finish();
            CHECK(late.answer.status == KHAOZ_OK);
            CHECK(late.thread.built() == Height);
            CHECK(kept_count(let_go(late.answer.products)) == 1);
        }
    }

    TEST_CASE("ARetiredBuildIsNotKept") {
        const renamed_world world;
        tile_product_cache cache, twin;
        const auto rows = digests_of(admitted_products(twin, world.before, world.ask(Height)));
        const stop in_height{flight_step::building, Height};
        region_crew readers;
        // The two versions build the same key at the same time.
        auto& builder = readers.start(cache, world.before, world.ask(Height), in_height);
        auto& renamed = readers.start(cache, world.after, world.ask(Height), in_height);
        auto& upstairs = readers.start(cache, world.before, world.ask(Height, home, 1), in_height);
        REQUIRE(builder.thread.arrived() == arrival::stopped);
        REQUIRE(renamed.thread.arrived() == arrival::stopped);
        REQUIRE(upstairs.thread.arrived() == arrival::stopped);
        auto& waiter = readers.start(cache, world.before, world.ask(Height | Walk), std::nullopt);
        CHECK(waiter.thread.arrived() == arrival::waiting);
        cache.retire(home, 0, Height);
        readers.finish();

        for (const auto* reader : {&builder, &renamed}) {
            CHECK(reader->answer.status == KHAOZ_OK);
            CHECK(digests_of(reader->answer.products) == rows);
        }
        CHECK(waiter.answer.status == KHAOZ_OK);
        CHECK((waiter.answer.products.height == builder.answer.products.height));
        waiter.answer.products.height.reset();
        CHECK(kept_count(let_go(builder.answer.products)) == 0);
        CHECK(kept_count(let_go(renamed.answer.products)) == 0);
        // Another plane and another channel were not named.
        CHECK(kept_count(let_go(upstairs.answer.products)) == 1);
        CHECK(kept_count(let_go(waiter.answer.products)) == 1);
    }

    TEST_CASE("ANewReadDoesNotJoinARetiredBuild") {
        const renamed_world world;
        tile_product_cache cache;
        region_crew readers;
        auto& builder = readers.start(cache, world.before, world.ask(Height), stop{flight_step::building, Height});
        REQUIRE(builder.thread.arrived() == arrival::stopped);
        cache.retire(home, 0, Height);
        auto& next = readers.start(cache, world.before, world.ask(Height), std::nullopt);
        CHECK(next.thread.arrived() == arrival::returned);
        readers.finish();
        REQUIRE(builder.answer.status == KHAOZ_OK);
        REQUIRE(next.answer.status == KHAOZ_OK);
        CHECK(next.thread.built() == Height);
        CHECK((next.answer.products.height != builder.answer.products.height));
        CHECK(digests_of(next.answer.products) == digests_of(builder.answer.products));
        CHECK(generations_of(next.answer.products) == generations_of(builder.answer.products));
        CHECK((admitted_products(cache, world.before, world.ask(Height)).height == next.answer.products.height));
    }

    TEST_CASE("AnOlderBuildThatEndsLastKeepsTheNewerProduct") {
        renamed_world world;
        channels::raise(home, 5, 900)(world.world);
        const auto raised = world.document.publish(world.world);
        const version_lease newest(raised.snapshot);
        tile_product_cache cache;
        region_crew readers;
        auto& older = readers.start(cache, world.before, world.ask(Height), stop{flight_step::building, Height});
        REQUIRE(older.thread.arrived() == arrival::stopped);
        auto& newer = readers.start(cache, newest, world.ask(Height), std::nullopt);
        CHECK(newer.thread.arrived() == arrival::returned);
        readers.finish();
        CHECK(older.answer.products.height->generation < newer.answer.products.height->generation);
        CHECK(kept_count(let_go(newer.answer.products)) == 1);
        CHECK(kept_count(let_go(older.answer.products)) == 0);
    }

    TEST_CASE("WaitersGetTheFailureAndTheNextReadBuilds") {
        // Two channels that are built after the failing one.
        std::uint32_t failing = 0, one = Water, other = Objects;
        khaoz_status failure = KHAOZ_OK, later = KHAOZ_OK;
        std::function<void()> then = [] {};
        auto input = channels::keyed_world({home, east, north});
        bool past_the_check = false;
        SUBCASE("An allocation fails") {
            failing = Ground;
            failure = KHAOZ_ERROR_OUT_OF_MEMORY;
            then = [] { test::fail_allocation_after(0); };
        }
        SUBCASE("A builder meets a value that the check has let pass") {
            failing = Ground;
            failure = later = KHAOZ_ERROR_INTERNAL;
            input.residents.front().planes.front().overlay.emplace(1);
            past_the_check = true;
        }
        SUBCASE("The builder of a batch meets one") {
            failing = Cover;
            one = other = CoverFlat;
            failure = later = KHAOZ_ERROR_INTERNAL;
            input.residents.front().planes.at(1).underlay.emplace(1, channels::soil_key);
            past_the_check = true;
        }
        test::product_document document;
        const auto world = document.publish_drafted(input);
        const version_lease snapshot(world.snapshot);
        if (past_the_check)
            snapshot->remember(version_fact::readable);
        const auto ask = [&](std::uint32_t mask) { return request_of(world.context, home, 0, mask); };

        tile_product_cache cache;
        region_crew readers;
        auto& builder =
            readers.start(cache, snapshot, ask(Height | failing), stop{flight_step::building, failing, then});
        REQUIRE(builder.thread.arrived() == arrival::stopped);
        auto& walker = readers.start(cache, snapshot, ask(failing | one), std::nullopt);
        auto& looker = readers.start(cache, snapshot, ask(failing | other), std::nullopt);
        CHECK(walker.thread.arrived() == arrival::waiting);
        CHECK(looker.thread.arrived() == arrival::waiting);
        readers.finish();
        for (const auto* reader : {&builder, &walker, &looker})
            reader->answer.check_failed(failure);
        // Nobody goes on to the channels after the failed one.
        CHECK(((walker.thread.built() | looker.thread.built()) & (failing | one | other)) == 0);

        auto& next = readers.start(cache, snapshot, ask(Height | failing), std::nullopt);
        CHECK(next.thread.arrived() == arrival::returned);
        readers.finish();
        CHECK(next.answer.status == later);
        CHECK(next.thread.built() == failing);
    }

    TEST_CASE("TwoRetiresAndAReadDropOnlyTheCacheReference") {
        const renamed_world world;
        tile_product_cache cache;
        const auto request = world.ask(every_channel);
        const auto held = admitted_products(cache, world.before, request);
        const auto rows = digests_of(held);
        region_crew readers;

        cache.retire(home, 0, every_channel);
        auto& between = readers.start(cache, world.before, request, stop{flight_step::building, Height});
        REQUIRE(between.thread.arrived() == arrival::stopped);
        cache.retire(home, 0, every_channel);
        readers.finish();
        CHECK(between.answer.status == KHAOZ_OK);
        CHECK((between.answer.products.height != held.height));
        CHECK(digests_of(between.answer.products) == rows);
        // Only Height was being built at the second retire.
        CHECK(kept_count(let_go(between.answer.products)) == channels::region_channels.size() - 1);

        std::latch start(3);
        region_answer beside;
        {
            const auto retire = [&] {
                start.arrive_and_wait();
                cache.retire(home, 0, every_channel);
            };
            const std::jthread one(retire), two(retire);
            start.arrive_and_wait();
            beside.read(cache, world.before, request);
        }
        CHECK(beside.status == KHAOZ_OK);
        CHECK(digests_of(beside.products) == rows);
        cache.retire(home, 0, every_channel);
        CHECK(kept_count(let_go(beside.products)) == 0);
        CHECK(digests_of(held) == rows);
    }

    TEST_CASE("RetiringTheCatalogChannelsDropsThemForEveryRegion") {
        test::product_document document;
        auto input = channels::keyed_world({home, east, north});
        const auto old = document.publish(input);
        channels::catalog_of(input).materials.front().texture = std::string("soil.png");
        const auto selected = document.publish(input);
        const version_lease before(old.snapshot), after(selected.snapshot);
        tile_product_cache cache;
        for (const auto channel : {Materials, Archetypes}) {
            CAPTURE(channel);
            const auto finished = weaken(admitted_products(cache, before, request_of(old.context, home, 0, channel)));
            CHECK(kept_count(finished) == 1);
            region_crew readers;
            auto& builder = readers.start(cache, after, request_of(selected.context, east, 1, channel),
                                          stop{flight_step::building, channel});
            REQUIRE(builder.thread.arrived() == arrival::stopped);
            auto& waiter = readers.start(cache, after, request_of(selected.context, north, 0, channel), std::nullopt);
            CHECK(waiter.thread.arrived() == arrival::waiting);
            // No such region or plane exists.
            cache.retire({9, 9}, 5, channel);
            readers.finish();
            CHECK(kept_count(finished) == 0);
            CHECK(builder.answer.status == KHAOZ_OK);
            CHECK((handles_of(waiter.answer.products) == handles_of(builder.answer.products)));
            waiter.answer.products = {};
            CHECK(kept_count(let_go(builder.answer.products)) == 0);
        }
    }

    TEST_CASE("AReadFromInsideABuildIsRefused") {
        const renamed_world world;
        tile_product_cache cache, other_cache;
        const auto warm = admitted_products(cache, world.before, world.ask(Walk));
        const std::vector<region_read_request> requests{world.ask(Walk), world.ask(Ground, east, 1), world.ask(Cover),
                                                        world.ask(Height)};
        auto wrong = world.ask(Walk);
        ++wrong.expected_binding;
        std::vector<region_answer> answers;
        region_answer outside, misasked;
        khaoz_status described_status = KHAOZ_OK;
        std::shared_ptr<const world_description> described;
        region_read_refusal described_refusal{};
        interiors_answer interiors, wrong_interiors;
        const auto read_inside = [&] {
            interiors.read(cache, world.before, channels::world_request_of(world.context));
            wrong_interiors.read(cache, world.before, {world.context.expected_lineage, wrong.expected_binding});
            outside.read(other_cache, world.before, world.ask(Height));
            misasked.read(cache, world.before, wrong);
            described_status = read_world_description(cache, world.before, world.context.expected_lineage, described,
                                                      described_refusal);
            for (const auto& request : requests) {
                answers.emplace_back().read(cache, world.before, request);
                // The last one would wait for itself.
                if (answers.back().status == KHAOZ_OK)
                    return;
            }
        };
        region_crew readers;
        auto& builder =
            readers.start(cache, world.before, world.ask(Height), stop{flight_step::building, Height, read_inside});
        readers.finish();

        REQUIRE(answers.size() == requests.size());
        for (std::size_t index = 0; index < requests.size(); ++index)
            answers[index].check_refused(region_read_refusal_reason::ReentrantRead, requests[index]);
        CHECK(described_status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((described == nullptr));
        CHECK((described_refusal.reason == region_read_refusal_reason::ReentrantRead));
        CHECK(described_refusal.request.expected_lineage == world.context.expected_lineage);
        CHECK(interiors.status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK((interiors.interiors == nullptr));
        CHECK((interiors.refusal.reason == region_read_refusal_reason::ReentrantRead));
        CHECK(interiors.refusal.request.expected_binding == world.context.expected_binding);
        CHECK(interiors.refusal.request.mask == 0);
        CHECK((wrong_interiors.refusal.reason == region_read_refusal_reason::WrongCatalog));
        misasked.check_refused(region_read_refusal_reason::WrongCatalog, wrong);
        // Two builds that read each other's cache would wait for good.
        outside.check_refused(region_read_refusal_reason::ReentrantRead, world.ask(Height));
        REQUIRE(builder.answer.status == KHAOZ_OK);
        CHECK((admitted_products(cache, world.before, world.ask(Height)).height == builder.answer.products.height));
        CHECK((admitted_products(cache, world.before, world.ask(Walk)).walk == warm.walk));
    }

    TEST_CASE("ARetireReachesABuildThatHasItsRows") {
        document writer;
        const auto snapshot = writer.publish();
        channel_cache cache;
        const auto key = cache_key(Height);
        std::shared_ptr<const ending_product> built;
        khaoz_status status = KHAOZ_ERROR_UNSUPPORTED;
        crew<reader_thread> readers;
        auto& builder = readers.start(std::nullopt, [&] {
            status = cache.find_or_build<ending_product>(
                key, 1, *snapshot,
                [](const version& source, std::uint64_t generation) {
                    auto rows = quiet_product(source, generation);
                    reader_thread::stop_here();
                    return rows;
                },
                built);
        });
        REQUIRE(builder.arrived() == arrival::stopped);
        cache.retire<ending_product>(key);
        readers.finish();
        CHECK(status == KHAOZ_OK);
        const std::weak_ptr rows(built);
        CHECK_FALSE(rows.expired());
        built.reset();
        CHECK(rows.expired());
    }

    TEST_CASE("AProductCanUseTheCacheWhileItEnds") {
        document writer;
        const auto snapshot = writer.publish();
        channel_cache cache;
        const auto key = cache_key(Height), other = cache_key(Ground);
        std::atomic<int> ended = 0;
        khaoz_status inside = KHAOZ_ERROR_UNSUPPORTED;
        const auto use_cache = [&] {
            std::shared_ptr<const ending_product> next;
            inside = cache.find_or_build<ending_product>(other, 1, *snapshot, quiet_product, next);
            cache.retire<ending_product>(key);
            ++ended;
        };
        std::shared_ptr<const ending_product> held;
        REQUIRE(cache.find_or_build<ending_product>(
                    key, 1, *snapshot,
                    [&](const version&, std::uint64_t) { return std::make_shared<const ending_product>(use_cache); },
                    held) == KHAOZ_OK);
        SUBCASE("in the retire") {
            held.reset();
            CHECK(ended.load() == 0);
            cache.retire<ending_product>(key);
        }
        SUBCASE("on another thread beside the retire") {
            std::latch start(2);
            const std::jthread worker([&, last = std::exchange(held, nullptr)]() mutable {
                start.arrive_and_wait();
                last.reset();
            });
            start.arrive_and_wait();
            cache.retire<ending_product>(key);
        }
        CHECK(ended.load() == 1);
        CHECK(inside == KHAOZ_OK);
    }

    TEST_CASE("PackDropRetireReread") {
        constexpr std::array<region_coord, 9> pack{
            {{-1, -1}, {0, -1}, {1, -1}, {-1, 0}, {0, 0}, {1, 0}, {-1, 1}, {0, 1}, {1, 1}}};
        constexpr std::size_t places = pack.size() * 2;
        test::product_document document;
        const auto world = document.publish(channels::keyed_world({pack.begin(), pack.end()}));
        const version_lease snapshot(world.snapshot);
        tile_product_cache cache;

        struct packed_rows {
            std::array<channels::slot_values<std::uint64_t>, places> rows{}, generations{};
            std::size_t kept_before = 0, kept_after = 0, allocated_by_retire = 0;
            std::ptrdiff_t in_use = 0;
        };
        // One batch of the renderer. Only the numbers outlive it.
        const auto pack_and_retire = [&] {
            packed_rows packed;
            std::vector<tile_region_products> held;
            held.reserve(places);
            for (const auto region : pack)
                for (const std::int32_t plane : {0, 1}) {
                    const auto& read = held.emplace_back(
                        admitted_products(cache, snapshot, request_of(world.context, region, plane, every_channel)));
                    packed.rows.at(held.size() - 1) = digests_of(read);
                    packed.generations.at(held.size() - 1) = generations_of(read);
                }
            std::vector<weak_products> dropped;
            dropped.reserve(places);
            for (auto& products : held)
                dropped.push_back(let_go(products));
            for (const auto& products : dropped)
                packed.kept_before += kept_count(products);
            packed.in_use = test::live_allocations();
            packed.allocated_by_retire = test::scalar_allocations();
            for (const auto region : pack)
                for (const std::int32_t plane : {0, 1})
                    cache.retire(region, plane, every_channel);
            packed.allocated_by_retire = test::scalar_allocations() - packed.allocated_by_retire;
            for (const auto& products : dropped)
                packed.kept_after += kept_count(products);
            return packed;
        };
        const auto before = test::live_allocations();
        const auto first = pack_and_retire();
        const auto between = test::live_allocations();
        const auto again = pack_and_retire();
        const auto after = test::live_allocations();

        CHECK(first.kept_before == places * channels::region_channels.size());
        CHECK(first.in_use > before);
        CHECK(first.kept_after == 0);
        CHECK(first.allocated_by_retire == 0);
        CHECK(between == before);
        CHECK((again.rows == first.rows));
        CHECK((again.generations == first.generations));
        CHECK(again.kept_after == 0);
        CHECK(after == before);
    }
}
