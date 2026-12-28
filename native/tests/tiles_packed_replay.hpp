#pragma once

#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/tiles/manifest_text.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {

/// By its place among the answers of a step, each one that the frozen rows fail on an empty object slot.
inline std::span<const unsigned> packed_skips(std::uint32_t step) {
    static constexpr std::array<unsigned, 1> bake{6}, field{1}, dirty{8}, placement{7}, last_ray{13}, physics{2};
    static constexpr std::array<unsigned, 5> rebake{3, 5, 6, 7, 11};
    static constexpr std::array<unsigned, 2> surfaces{2, 3}, plan{2, 3};
    static constexpr std::array<unsigned, 3> walk_neighbours{7, 8, 10}, rays{12, 13, 14}, boxes{12, 13, 14};
    switch (step) {
    case 16203:
        return bake;
    case 16209:
        return field;
    case 16301:
        return rebake;
    case 16304:
        return dirty;
    case 18009:
        return placement;
    case 19005:
        return surfaces;
    case 19102:
        return walk_neighbours;
    case 19104:
        return last_ray;
    case 19105:
        return rays;
    case 20105:
        return boxes;
    case 20205:
        return physics;
    case 22300:
        return plan;
    default:
        return {};
    }
}

class packed_answers {
  public:
    explicit packed_answers(const tile_command& step) : step_(step), skipped_(packed_skips(step.input.step)) {}

    template <class Answer> void add(const Answer& answer) {
        if (skipped_.empty()) {
            answer(rows_);
            return;
        }
        manifest_frame output;
        answer(output);
        if (seen_ < skipped_.size() && ordinal_ == skipped_[seen_]) {
            REQUIRE(count_ + 2U <= step_.expected.fields.size());
            const auto fields = std::span(step_.expected.fields).subspan(count_, 2);
            REQUIRE(fields[0].bytes.size() == 1);
            const auto kind = std::to_integer<unsigned>(fields[0].bytes.front());
            REQUIRE((fields[0].id == 900 && fields[1].id == 901 && kind == KHAOZ_TILES_OUTCOME_NULL_REFERENCE));
            std::string failure;
            for (const auto& field : fields) {
                write_little(failure, field.id);
                failure.push_back(static_cast<char>(field.type));
                failure.push_back(field.present ? '\1' : '\0');
                write_little(failure, static_cast<std::uint32_t>(field.bytes.size()));
                if (!field.bytes.empty())
                    failure.append(data(field.bytes), field.bytes.size());
            }
            // An answer that fails as recorded without an empty slot has no place in the table.
            CAPTURE(step_.input.step);
            CAPTURE(ordinal_);
            const bool needs_an_empty_slot = output.encode(step_.input.step).substr(8) != failure;
            CHECK(needs_an_empty_slot);
            encoded_ += failure;
            count_ += 2;
            ++seen_;
        } else {
            const auto bytes = output.encode(step_.input.step);
            row_reader read(std::as_bytes(std::span(bytes)));
            static_cast<void>(read.word());
            count_ += read.word();
            encoded_.append(bytes, 8, std::string::npos);
        }
        ++ordinal_;
    }

    [[nodiscard]] std::string finish() const {
        if (skipped_.empty())
            return rows_.encode(step_.input.step);
        REQUIRE(seen_ == skipped_.size());
        std::string header;
        write_little(header, step_.input.step);
        write_little(header, count_);
        return header + encoded_;
    }

  private:
    static const char* data(byte_span input) noexcept {
        const void* bytes = input.data();
        return static_cast<const char*>(bytes);
    }

    const tile_command& step_;
    std::span<const unsigned> skipped_;
    manifest_frame rows_;
    std::string encoded_;
    std::uint32_t count_ = 0;
    std::size_t ordinal_ = 0, seen_ = 0;
};

} // namespace khaoz::worlddata::tiles::trace
