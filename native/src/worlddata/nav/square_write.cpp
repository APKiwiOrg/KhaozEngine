#include "block_walk.hpp"
#include "height_forecast.hpp"
#include "piece_refusal.hpp"
#include "square_file.hpp"

#include <algorithm>
#include <type_traits>

namespace khaoz::worlddata::nav {
namespace {

static_assert(std::endian::native == std::endian::little, "Files hold little endian numbers.");

class byte_sink {
  public:
    template <class T> void value(T value) {
        static_assert(std::is_trivially_copyable_v<T>);
        append(std::as_bytes(std::span(&value, 1)));
    }
    void append(std::span<const std::byte> bytes) { bytes_.insert(bytes_.end(), bytes.begin(), bytes.end()); }
    void bytes(std::span<const uint8_t> values) { append(std::as_bytes(values)); }
    /// All first bytes, then all second ones and so on, so that a packer finds what repeats.
    template <class T> void planes(const std::vector<T>& values) {
        for (std::size_t byte = 0; byte < sizeof(T); ++byte)
            for (const auto value : values)
                bytes_.push_back(static_cast<std::byte>(static_cast<std::make_unsigned_t<T>>(value) >> (8 * byte)));
    }
    void bits(const std::vector<uint8_t>& flags) {
        const auto first = bytes_.size();
        bytes_.resize(first + (flags.size() + 7) / 8);
        for (std::size_t i = 0; i < flags.size(); ++i)
            bytes_[first + i / 8] |= static_cast<std::byte>(flags[i] << (i % 8));
    }
    [[nodiscard]] const std::vector<std::byte>& data() const noexcept { return bytes_; }

  private:
    std::vector<std::byte> bytes_;
};

struct surface_rows {
    std::vector<uint8_t> counts;
    std::vector<uint32_t> heights, headroom, areas;
    height_forecast forecast;

    void column(std::size_t at, std::span<const khaoz_nav_surface> surfaces) {
        counts.push_back(static_cast<uint8_t>(surfaces.size()));
        for (unsigned i = 0; i < surfaces.size(); ++i) {
            const auto bits = std::bit_cast<uint32_t>(surfaces[i].height);
            heights.push_back(folded(bits - forecast.next({at, i})));
            forecast.saw({at, i}, bits);
            headroom.push_back(std::bit_cast<uint32_t>(surfaces[i].headroom));
            areas.push_back(surfaces[i].areas);
        }
    }
    void write(byte_sink& sink) const {
        sink.bytes(counts);
        sink.planes(heights);
        sink.planes(headroom);
        sink.planes(areas);
    }
};

template <class Visit> void for_columns(const column_facts& facts, Visit visit) {
    std::size_t first = 0;
    for (std::size_t column = 0; column < facts.counts.size(); ++column) {
        visit(column, std::span(facts.surfaces).subspan(first, facts.counts[column]));
        first += facts.counts[column];
    }
}

byte_sink blocks_section(const square_facts& facts) {
    byte_sink sink;
    for (const auto& digest : facts.digests)
        sink.value(digest);
    sink.value(static_cast<uint32_t>(facts.relied.size()));
    for (const auto& block : facts.relied)
        sink.value(block.place);
    for (const auto& block : facts.relied)
        sink.value(block.digest);
    return sink;
}

byte_sink ground_section(const square_facts& facts) {
    byte_sink sink;
    surface_rows rows;
    std::vector<uint8_t> wet;
    std::vector<uint32_t> levels, areas;
    uint32_t last = 0;
    for (const auto& block : facts.blocks) {
        for_columns(block.ground, [&](std::size_t column, auto surfaces) { rows.column(column, surfaces); });
        const auto first = wet.size();
        wet.resize(first + block_columns);
        for (const auto& water : block.water) {
            wet[first + water.column] = 1;
            const auto bits = std::bit_cast<uint32_t>(water.height);
            levels.push_back(folded(bits - last));
            last = bits;
            areas.push_back(water.areas);
        }
    }
    rows.write(sink);
    sink.bits(wet);
    sink.planes(levels);
    sink.planes(areas);
    return sink;
}

byte_sink body_section(const square_facts& facts, std::size_t body) {
    byte_sink sink;
    const auto& [numbers, source] = facts.bodies[body];
    sink.value(numbers.radius);
    sink.value(numbers.height);
    sink.value(numbers.surface_reach);
    sink.value(numbers.step);
    sink.value(numbers.required_areas);
    sink.value(numbers.excluded_areas);
    sink.value(uint32_t{numbers.checks_headroom});
    sink.value(source);

    std::vector<uint8_t> stands, steps, noted, notes, counts, kinds, ranks, denied;
    std::vector<uint32_t> resting, landings, prices, areas;
    std::vector<int16_t> along_x, along_z;
    const auto append = [](auto& to, const auto& from) { to.insert(to.end(), from.begin(), from.end()); };
    for (std::size_t i = 0; i < facts.blocks.size(); ++i) {
        const auto& block = facts.blocks[i];
        const auto& own = block.bodies[body];
        const auto& columns = block.columns(body);
        sink.value(own.own);
        append(stands, own.stands);
        append(steps, own.steps);
        append(noted, own.noted);
        append(notes, own.notes);
        const auto first = counts.size();
        counts.resize(first + own.steps.size());
        for_stands(columns, own, [&](const stand_at& at) {
            resting.push_back(folded(std::bit_cast<uint32_t>(own.resting[at.stand]) -
                                     std::bit_cast<uint32_t>(columns.surfaces[at.surface].height)));
        });
        for_links(columns, own, [&](const stand_at& at, const link_facts& link) {
            ++counts[first + link.stand];
            kinds.push_back(
                static_cast<uint8_t>(unsigned{link.kind} | (link.terrain ? unsigned{link_terrain_bit} : 0U)));
            along_x.push_back(link.dx);
            along_z.push_back(link.dz);
            ranks.push_back(link.rank);
            prices.push_back(std::bit_cast<uint32_t>(link.price));
            if (link.terrain)
                areas.push_back(link.areas);
            const auto place = facts.place(i);
            if (!same_square(place, block_at(place, at.x + link.dx, at.z + link.dz)))
                landings.push_back(std::bit_cast<uint32_t>(link.landing));
        });
    }
    sink.bits(stands);
    sink.bytes(steps);
    sink.bytes(noted);
    sink.bytes(notes);
    sink.planes(resting);
    sink.bytes(counts);
    sink.bytes(kinds);
    sink.planes(along_x);
    sink.planes(along_z);
    sink.bytes(ranks);
    sink.planes(prices);
    sink.planes(areas);
    sink.planes(landings);

    byte_sink planes;
    uint8_t views = 0;
    for (uint8_t view = 0; view <= every_view; ++view) {
        std::vector<uint8_t> cells, refused;
        denied.clear();
        bool any = false;
        for (const auto& block : facts.blocks) {
            const auto& own = block.bodies[body];
            const auto plane = std::ranges::find(own.refusals, view, &refusal_facts::view);
            const bool there = plane != own.refusals.end();
            any |= there;
            if (there) {
                append(cells, plane->cells);
                append(refused, plane->steps);
                append(denied, plane->links);
            } else {
                cells.resize(cells.size() + own.steps.size());
                refused.resize(refused.size() + own.steps.size());
                denied.resize(denied.size() + own.links.size());
            }
        }
        if (!any)
            continue;
        ++views;
        planes.value(view);
        planes.bits(cells);
        planes.bytes(refused);
        planes.bits(denied);
    }
    sink.value(views);
    sink.append(planes.data());
    return sink;
}

byte_sink own_section(const square_facts& facts, std::size_t body) {
    byte_sink sink;
    std::vector<uint8_t> changed;
    surface_rows rows;
    for (const auto& block : facts.blocks) {
        const auto& own = block.bodies[body];
        const auto first = changed.size();
        changed.resize(first + block_columns);
        if (own.own == own_columns::none)
            continue;
        std::size_t captured = 0;
        for_columns(own.columns, [&](std::size_t column, auto surfaces) {
            const auto ground = std::span(block.ground.surfaces).subspan(captured, block.ground.counts[column]);
            captured += ground.size();
            if (same_columns(surfaces, ground))
                return;
            changed[first + column] = 1;
            rows.column(column, surfaces);
        });
    }
    if (rows.counts.empty())
        return sink;
    sink.bits(changed);
    rows.write(sink);
    return sink;
}

byte_sink descents_section(const square_facts& facts, std::size_t body) {
    byte_sink sink;
    const auto& [slice_seconds, slices, live_faces] = facts.trials[body];
    sink.value(slice_seconds);
    sink.value(slices);
    sink.value(live_faces);
    return sink;
}

} // namespace

digest256 square_hash(std::span<const std::byte> bytes) {
    sha256_stream stream;
    stream.append(bytes.first(hash_offset));
    stream.append(bytes.subspan(lengths_offset));
    return stream.digest();
}

std::vector<std::byte> write_square(const square_facts& facts) {
    // What the bake read has a place here and no form yet.
    std::vector<byte_sink> sections;
    sections.push_back(blocks_section(facts));
    sections.emplace_back();
    sections.push_back(ground_section(facts));
    for (std::size_t body = 0; body < facts.bodies.size(); ++body) {
        sections.push_back(body_section(facts, body));
        sections.push_back(own_section(facts, body));
        sections.push_back(descents_section(facts, body));
    }
    std::size_t length = lengths_offset + sections.size() * sizeof(uint32_t);
    for (const auto& section : sections)
        length += section.data().size();
    if (length > square_bytes_limit)
        refuse_piece(KHAOZ_NAV_PIECE_REASON_COUNT,
                     {KHAOZ_NAV_PIECE_MAP, 0, facts.x * square_side, facts.z * square_side});

    byte_sink head;
    head.value(square_magic);
    head.value(square_version);
    head.value(static_cast<uint16_t>(square_side));
    head.value(facts.x);
    head.value(facts.z);
    head.value(facts.frame);
    head.value(facts.rules);
    head.value(static_cast<uint32_t>(facts.bodies.size()));
    head.value(static_cast<uint32_t>(length));
    auto bytes = head.data();
    bytes.reserve(length);
    bytes.resize(lengths_offset);
    for (const auto& section : sections) {
        const auto size = static_cast<uint32_t>(section.data().size());
        const auto from = std::as_bytes(std::span(&size, 1));
        bytes.insert(bytes.end(), from.begin(), from.end());
    }
    for (const auto& section : sections)
        bytes.insert(bytes.end(), section.data().begin(), section.data().end());
    std::ranges::copy(square_hash(bytes), bytes.begin() + hash_offset);
    return bytes;
}

} // namespace khaoz::worlddata::nav
