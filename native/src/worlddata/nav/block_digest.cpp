#include "block_digest.hpp"
#include "block_walk.hpp"

#include <span>
#include <type_traits>

namespace khaoz::worlddata::nav {
namespace {

static_assert(std::endian::native == std::endian::little, "Files and digests hold little endian numbers.");
static_assert(sizeof(khaoz_nav_surface) == 12);

class facts_hash {
  public:
    template <class T> void rows(std::span<const T> values) {
        static_assert(std::has_unique_object_representations_v<T> || std::is_same_v<T, float> ||
                      std::is_same_v<T, khaoz_nav_surface>);
        value(static_cast<uint32_t>(values.size()));
        stream_.append(std::as_bytes(values));
    }
    template <class T> void value(T value) { stream_.append(std::as_bytes(std::span(&value, 1))); }
    void columns(const column_facts& facts) {
        rows(std::span(facts.counts));
        rows(std::span(facts.surfaces));
    }
    [[nodiscard]] digest256 digest() const { return stream_.digest(); }

  private:
    sha256_stream stream_;
};

std::vector<uint32_t> leading_out(const column_facts& columns, const body_facts& body, block_place place) {
    std::vector<uint32_t> facts;
    for_stands(columns, body, [&](const stand_at& at) {
        if (at.x != 0 && at.z != 0 && at.x != block_side - 1 && at.z != block_side - 1)
            return;
        for (std::size_t to = 0; to < directions.size(); ++to) {
            if (same_square(place, block_at(place, at.x + directions[to].x, at.z + directions[to].z)))
                continue;
            const auto rank = noted_rank(at.rank, body, at, to);
            facts.push_back(at.stand << 9u | (uint32_t{body.steps[at.stand]} >> to & 1u) << 8u | rank);
        }
    });
    facts.push_back(static_cast<uint32_t>(facts.size()));
    for_links(columns, body, [&](const stand_at& at, const link_facts& link) {
        if (same_square(place, block_at(place, at.x + link.dx, at.z + link.dz)))
            return;
        facts.insert(facts.end(),
                     {link.stand, std::bit_cast<uint32_t>(int32_t{link.dx}), std::bit_cast<uint32_t>(int32_t{link.dz}),
                      std::bit_cast<uint32_t>(link.landing), std::bit_cast<uint32_t>(link.price), link.areas,
                      uint32_t{link.kind} << 16u | uint32_t{link.rank} << 8u | static_cast<uint32_t>(link.terrain)});
    });
    return facts;
}

bool empty(const block_facts& facts) noexcept {
    if (!facts.ground.surfaces.empty() || !facts.water.empty())
        return false;
    for (const auto& body : facts.bodies)
        if (!body.stands.empty())
            return false;
    return true;
}

} // namespace

digest256 block_digest(const block_facts& facts, block_place place) {
    if (empty(facts))
        return {};
    facts_hash hash;
    hash.columns(facts.ground);
    hash.value(static_cast<uint32_t>(facts.water.size()));
    for (const auto& water : facts.water) {
        hash.value(uint32_t{water.column});
        hash.value(water.height);
        hash.value(water.areas);
    }
    for (std::size_t i = 0; i < facts.bodies.size(); ++i) {
        const auto& body = facts.bodies[i];
        hash.value(static_cast<uint32_t>(body.own));
        if (body.own != own_columns::none)
            hash.columns(body.columns);
        hash.rows(std::span(body.stands));
        hash.rows(std::span(body.resting));
        const auto out = leading_out(facts.columns(i), body, place);
        hash.rows(std::span(out));
    }
    return hash.digest();
}

} // namespace khaoz::worlddata::nav
