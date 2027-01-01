#pragma once

#include "block_facts.hpp"
#include "map.hpp"
#include "nav_retirement.hpp"
#include "row_marks.hpp"

#include <limits>
#include <memory>
#include <optional>

namespace khaoz::worlddata::nav {

struct surface_span {
    uint32_t first, count;
};

/// A stand by its column in the block and its rank there.
struct stand_place {
    int x, z;
    uint8_t rank;
};

/// The columns of a block. A surface keeps its number in the block, which names it everywhere else.
class surface_columns {
  public:
    explicit surface_columns(const column_facts& facts);

    /// The columns along X at one Z.
    struct row {
        uint32_t first{};
        const uint16_t* offsets{};

        [[nodiscard]] surface_span column(std::size_t x) const noexcept {
            if (!offsets)
                return {first + static_cast<uint32_t>(x), 1};
            return {first + offsets[x], static_cast<uint32_t>(offsets[x + 1] - offsets[x])};
        }
    };
    [[nodiscard]] row row_at(int z) const noexcept {
        if (offsets_.empty())
            return {static_cast<uint32_t>(column_index(0, z)), nullptr};
        const auto at = static_cast<std::size_t>(z);
        return {rows_[at], &offsets_[at * (block_side + 1)]};
    }
    [[nodiscard]] surface_span column(int x, int z) const noexcept {
        return row_at(z).column(static_cast<std::size_t>(x));
    }
    /// The lowest surface of a column.
    [[nodiscard]] uint32_t first(int x, int z) const noexcept {
        if (offsets_.empty())
            return static_cast<uint32_t>(column_index(x, z));
        const auto row = static_cast<std::size_t>(z);
        return rows_[row] + offsets_[row * (block_side + 1) + static_cast<std::size_t>(x)];
    }
    [[nodiscard]] std::size_t size() const noexcept { return heights_.size(); }
    [[nodiscard]] float height(uint32_t surface) const noexcept { return heights_[surface]; }
    [[nodiscard]] khaoz_nav_surface surface(uint32_t surface) const noexcept {
        if (covered_.at(surface))
            return covered(surface);
        return {heights_[surface], std::numeric_limits<float>::infinity(), 0};
    }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    struct cover {
        float headroom;
        uint32_t areas;
    };

    [[nodiscard]] khaoz_nav_surface covered(uint32_t surface) const noexcept;

    /// Each row starts anew, so that 16 bits are enough. Both are empty when every column has one surface.
    std::vector<uint32_t> rows_;
    std::vector<uint16_t> offsets_;
    std::vector<float> heights_;
    /// The few surfaces under a ceiling or in an area.
    row_marks covered_;
    std::vector<cover> covers_;
};

struct block_link {
    float landing, price;
    uint32_t areas;
    int16_t dx, dz;
    uint8_t rank, kind;
    bool terrain;

    [[nodiscard]] bool descends() const noexcept { return kind == KHAOZ_NAV_LINK_DROP && terrain; }
};

/// A stand in another block that a connected area of this one leads to, in columns from this block's first one.
struct outer_stand {
    int16_t x, z;
    uint8_t rank, component;
    friend bool operator==(outer_stand, outer_stand) = default;
};

struct outer_landing {
    stand_place target;
    float height;
};

/// The areas that the steps and links inside one block join, without a look at any other block.
struct connected_areas {
    std::vector<uint8_t> labels; ///< For each surface.
    std::vector<uint32_t> sizes; ///< The stands of each label.
    std::vector<outer_stand> outer;
    std::vector<outer_landing> landings;
    uint32_t count{};
};

class block_body;
[[nodiscard]] connected_areas connect_stands(const block_body& body);
/// The spread of each stand that has all its neighbours in the block, or nothing when none of these has any.
[[nodiscard]] std::vector<float> spread_rests(const block_body& body);

/// One body in one block.
class block_body {
  public:
    /// The label from which on small areas share one, which then says nothing about what they connect.
    static constexpr uint8_t crowded = 254;

    block_body(const body_facts& facts, const std::shared_ptr<const surface_columns>& ground);

    /// The columns in which the ranks count. Those that the footprint reads are the ground's when own_ is stands.
    [[nodiscard]] const surface_columns& columns() const noexcept { return *columns_; }
    [[nodiscard]] own_columns own() const noexcept { return own_; }
    [[nodiscard]] bool stands(uint32_t surface) const noexcept { return !closed_.at(surface); }
    [[nodiscard]] unsigned stand_count(int x, int z) const noexcept;
    /// The surface of a rank, which must be there. Only the block that a note or link leads to can tell whether it is.
    [[nodiscard]] uint32_t surface_of(stand_place at) const noexcept {
        auto surface = columns_->first(at.x, at.z);
        if (!closed_.any())
            return surface + at.rank;
        for (unsigned left = at.rank;; ++surface)
            if (!closed_.at(surface) && left-- == 0)
                return surface;
    }
    [[nodiscard]] uint8_t steps(uint32_t surface) const noexcept { return steps_[surface]; }
    [[nodiscard]] float resting(uint32_t surface) const noexcept { return resting_[surface]; }
    /// How far a body at rest in the column of this stand can be from the height in its middle. Infinite at the border
    /// of the block, because the stands beside it lie in another one.
    [[nodiscard]] float spread(uint32_t surface, direction column) const noexcept {
        if (static_cast<unsigned>(column.x - 1) >= block_side - 2 ||
            static_cast<unsigned>(column.z - 1) >= block_side - 2)
            return std::numeric_limits<float>::infinity();
        return spreads_.empty() ? 0.0F : spreads_[surface];
    }
    [[nodiscard]] bool noted(uint32_t surface) const noexcept { return noted_.at(surface); }
    /// The rank in a neighbour column that lies in the same layer as this stand, or no_rank. The surface is the
    /// stand's.
    [[nodiscard]] uint8_t same_layer(uint32_t surface, stand_place at, std::size_t to) const noexcept;
    [[nodiscard]] std::span<const block_link> links(uint32_t surface) const noexcept {
        return linked_.at(surface) ? links_from(surface) : std::span<const block_link>{};
    }
    /// Whether a view without these areas refuses anything here.
    [[nodiscard]] bool refuses(uint32_t areas) const noexcept;
    [[nodiscard]] refused_bits refused(uint32_t surface, uint32_t areas) const noexcept;
    [[nodiscard]] bool refuses_link(const block_link& link, uint32_t areas) const noexcept;
    /// The records of the drops down a slope, and which of them belongs to a link that is such a drop.
    [[nodiscard]] const descent_facts& descents() const noexcept { return *descents_; }
    [[nodiscard]] const descent_way& way_of(const block_link& link) const noexcept;

    [[nodiscard]] uint32_t component_count() const noexcept { return areas_.count; }
    [[nodiscard]] uint8_t component(uint32_t surface) const noexcept {
        return areas_.labels.empty() ? uint8_t{0} : areas_.labels[surface];
    }
    /// The labels in use. The areas beyond them share the crowded one.
    [[nodiscard]] std::size_t label_count() const noexcept { return areas_.sizes.size(); }
    /// How many stands have this label. The crowded one counts those of all the areas that share it.
    [[nodiscard]] uint32_t component_size(uint8_t label) const noexcept { return areas_.sizes[label]; }
    [[nodiscard]] std::span<const outer_stand> outer_stands() const noexcept { return areas_.outer; }
    [[nodiscard]] std::span<const outer_landing> outer_landings() const noexcept { return areas_.landings; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    struct refusal_plane {
        uint64_t view;
        std::vector<uint64_t> cells, links;
        std::vector<uint8_t> steps;
    };

    [[nodiscard]] std::span<const block_link> links_from(uint32_t surface) const noexcept;
    void add_links(const body_facts& facts);
    void add_refusals(const body_facts& facts, std::span<const uint32_t> surfaces);

    own_columns own_;
    std::shared_ptr<const surface_columns> columns_;
    row_marks closed_, noted_, linked_;
    std::vector<uint8_t> steps_;
    std::vector<float> resting_, spreads_;
    /// The first rank of each noted stand above its directions.
    std::vector<uint32_t> notes_;
    std::vector<uint8_t> note_ranks_;
    std::vector<uint32_t> first_links_;
    std::vector<block_link> links_;
    std::vector<refusal_plane> refusals_;
    connected_areas areas_;
    std::unique_ptr<const descent_facts> descents_;
};

/// The stand in a column of a block that is nearest to a height, and the lower one of two at the same distance.
struct near_stand {
    uint8_t rank{no_rank};
    float height{std::numeric_limits<float>::quiet_NaN()};
    float distance{std::numeric_limits<float>::infinity()};
};
[[nodiscard]] near_stand nearest_stand(const block_body& body, direction column, float height) noexcept;

/// What the blocks of one file share: where they are from and what the file relied on.
struct block_source {
    digest256 hash{};
    column_frame frame{};
    uint32_t rules{};
    std::vector<body_identity> bodies;
    std::vector<khaoz_nav_drop_trial> trials;
    std::vector<descent_names> names;
    std::vector<relied_block> relied;

    [[nodiscard]] std::size_t storage_bytes() const noexcept;
};

/// The unit of the path map in memory, whole and unchanging.
class block : public retired_nav {
  public:
    block(const block_facts& facts, block_place place, const digest256& digest,
          std::shared_ptr<const block_source> source);

    [[nodiscard]] block_place place() const noexcept { return place_; }
    [[nodiscard]] const digest256& digest() const noexcept { return digest_; }
    [[nodiscard]] const block_source& source() const noexcept { return *source_; }
    [[nodiscard]] const surface_columns& ground() const noexcept { return *ground_; }
    /// The columns that the footprint of a body reads. Heights that no captured surface has only carry the ranks.
    [[nodiscard]] const surface_columns& read_by(const block_body& body) const noexcept {
        return body.own() == own_columns::stands ? *ground_ : body.columns();
    }
    [[nodiscard]] std::span<const water_facts> water() const noexcept { return water_; }
    [[nodiscard]] std::span<const block_body> bodies() const noexcept { return bodies_; }
    /// Without what the blocks of one file share.
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    block_place place_;
    digest256 digest_;
    std::shared_ptr<const block_source> source_;
    std::shared_ptr<const surface_columns> ground_;
    std::vector<water_facts> water_;
    std::vector<block_body> bodies_;
};

/// The chosen blocks of a square, one bit for each. The square's facts may go afterwards.
[[nodiscard]] std::vector<std::shared_ptr<const block>> make_blocks(const square_facts& facts, uint32_t chosen);

} // namespace khaoz::worlddata::nav
