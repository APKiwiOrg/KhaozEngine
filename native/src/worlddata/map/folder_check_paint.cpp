#include "folder_check_paint.hpp"

#include <cstddef>
#include <limits>
#include <map>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map::check {
namespace {

class spreading {
  public:
    spreading(std::span<const linked_paint> paints, const painted_ground& ground, std::pmr::memory_resource* memory)
        : paints_(paints), ground_(ground), by_id_(memory), under_(paints.size(), no_paint, memory), painters_(memory),
          homes_(paints.size(), std::nullopt, memory), settled_(paints.size(), false, memory) {
        for (std::size_t at = 0; at < paints_.size(); ++at)
            by_id_.emplace(paints_[at].paint.id, at);
        for (std::size_t at = 0; at < paints_.size(); ++at)
            if (const auto under = by_id_.find(paints_[at].floor.id); under != by_id_.end()) {
                under_[at] = under->second;
                painters_.emplace(under->second, at);
            }
    }

    std::pmr::vector<std::optional<square_place>> find() {
        for (std::size_t at = 0; at < paints_.size(); ++at)
            if (under_[at] == no_paint)
                spread_from(at, ground_.floor(paints_[at].floor));
        const auto circles = in_circles();
        for (const bool spans : {true, false})
            for (const auto& [id, at] : by_id_)
                if (circles[at] && !settled_[at] && paints_[at].spans == spans)
                    spread_from(at, std::nullopt);
        return std::move(homes_);
    }

  private:
    static constexpr auto no_paint = std::numeric_limits<std::size_t>::max();

    void spread_from(std::size_t first, std::optional<square_place> home) {
        std::pmr::vector<std::pair<std::size_t, std::optional<square_place>>> next(homes_.get_allocator());
        next.emplace_back(first, home);
        while (!next.empty()) {
            auto [at, square] = next.back();
            next.pop_back();
            if (settled_[at])
                continue;
            settled_[at] = true;
            if (!square && paints_[at].spans)
                square = ground_.span(paints_[at].paint);
            homes_[at] = square;
            for (auto [painter, end] = painters_.equal_range(at); painter != end; ++painter)
                next.emplace_back(painter->second, square);
        }
    }

    /// What is left after the paint that nobody paints is taken away, again and again.
    [[nodiscard]] std::pmr::vector<bool> in_circles() const {
        std::pmr::vector<std::size_t> painters(paints_.size(), 0, homes_.get_allocator());
        for (const auto under : under_)
            if (under != no_paint)
                ++painters[under];
        std::pmr::vector<std::size_t> bare(homes_.get_allocator());
        for (std::size_t at = 0; at < painters.size(); ++at)
            if (painters[at] == 0)
                bare.push_back(at);
        std::pmr::vector<bool> left(paints_.size(), true, homes_.get_allocator());
        while (!bare.empty()) {
            const auto at = bare.back();
            bare.pop_back();
            left[at] = false;
            if (const auto under = under_[at]; under != no_paint && --painters[under] == 0)
                bare.push_back(under);
        }
        return left;
    }

    std::span<const linked_paint> paints_;
    const painted_ground& ground_;
    std::pmr::map<std::string_view, std::size_t, ordinal_less> by_id_;
    /// The paint that each one paints, by its place in the rows.
    std::pmr::vector<std::size_t> under_;
    std::pmr::multimap<std::size_t, std::size_t> painters_;
    std::pmr::vector<std::optional<square_place>> homes_;
    std::pmr::vector<bool> settled_;
};

} // namespace

std::pmr::vector<std::optional<square_place>>
spread_paint(std::span<const linked_paint> paints, const painted_ground& ground, std::pmr::memory_resource* memory) {
    return spreading(paints, ground, memory).find();
}

} // namespace khaoz::worlddata::map::check
