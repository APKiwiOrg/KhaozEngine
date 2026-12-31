#include "tile_ground_streams.hpp"

#include "common/fp_scope.hpp"
#include "outline_normals.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstring>
#include <limits>
#include <map>

namespace khaoz::render::producers {
namespace {

/// The words of one vertex with its outline normal, which the merge compares as they stand.
using tuple_words = std::array<std::uint32_t, (sizeof(ground_mesh_vertex) + sizeof(xyz)) / sizeof(std::uint32_t)>;

tuple_words words_of(const ground_mesh_vertex& vertex, const xyz& normal) noexcept {
    tuple_words words{};
    std::memcpy(words.data(), &vertex, sizeof(vertex));
    std::memcpy(words.data() + sizeof(vertex) / sizeof(std::uint32_t), &normal, sizeof(normal));
    return words;
}

std::size_t hash_of(const tuple_words& words) noexcept {
    std::uint64_t value = UINT64_C(0xcbf29ce484222325);
    for (const auto word : words)
        value = (value ^ word) * UINT64_C(0x100000001b3);
    value = (value ^ (value >> 33U)) * UINT64_C(0xff51afd7ed558ccd);
    return static_cast<std::size_t>(value ^ (value >> 33U));
}

/// A bounded probe with an ordered overflow, so vertices made to collide cost a lookup each and not a scan.
class tuple_table {
  public:
    explicit tuple_table(std::size_t count) : slots_(std::bit_ceil(count * 2 + 1), empty) { words_.reserve(count); }

    [[nodiscard]] std::uint32_t resolve(const tuple_words& words) {
        const auto next = static_cast<std::uint32_t>(words_.size());
        const auto mask = slots_.size() - 1;
        auto bucket = hash_of(words) & mask;
        for (int probe = 0; probe < 16; ++probe) {
            auto& slot = slots_[bucket];
            if (slot == empty) {
                slot = next;
                words_.push_back(words);
                return next;
            }
            if (words_[slot] == words)
                return slot;
            bucket = (bucket + 1) & mask;
        }
        const auto [found, added] = overflow_.try_emplace(words, next);
        if (added)
            words_.push_back(words);
        return found->second;
    }

  private:
    static constexpr auto empty = std::numeric_limits<std::uint32_t>::max();

    std::vector<std::uint32_t> slots_;
    std::vector<tuple_words> words_;
    std::map<tuple_words, std::uint32_t> overflow_;
};

} // namespace

khaoz_status prepare_ground_streams(const fp::FpScope&, std::span<const ground_mesh_vertex> source,
                                    ground_streams& into) {
    into = {};
    if (source.empty())
        return KHAOZ_OK;
    std::vector<std::uint32_t> ordinals(source.size());
    for (std::uint32_t i = 0; i < ordinals.size(); ++i)
        ordinals[i] = i;
    std::vector<xyz> normals;
    if (const auto status = build_outline_normals(source, ordinals, normals); status != KHAOZ_OK)
        return status;

    tuple_table unique(source.size());
    into.indices.reserve(source.size());
    for (std::size_t i = 0; i < source.size(); ++i) {
        const auto merged = unique.resolve(words_of(source[i], normals[i]));
        into.indices.push_back(merged);
        if (merged == into.vertices.size()) {
            into.vertices.push_back(source[i]);
            into.outline_normals.push_back(normals[i]);
        }
    }
    return KHAOZ_OK;
}

} // namespace khaoz::render::producers
