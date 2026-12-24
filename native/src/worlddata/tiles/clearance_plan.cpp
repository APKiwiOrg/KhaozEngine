#include "clearance_plan.hpp"

#include "clearance_solid.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <map>
#include <string_view>
#include <unordered_map>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

/// Ordinal equality. The variant alone does not decide it, because raw units can hold well-formed text too.
bool same_text(const nullable_manifest_text& left, const nullable_manifest_text& right) {
    if (!left || !right)
        return !left && !right;
    return left->index() == right->index() ? *left == *right : ordinal_key(*left) == ordinal_key(*right);
}

bool contains(const manifest_text_rows& tags, const nullable_manifest_text& wanted) {
    return std::ranges::any_of(tags, [&](const auto& tag) { return same_text(tag, wanted); });
}

bool has_any(const std::optional<manifest_text_rows>& tags, const manifest_text_rows& wanted) {
    return tags && std::ranges::any_of(wanted, [&](const auto& tag) { return contains(*tags, tag); });
}

/// The units that Char.IsWhiteSpace accepts.
bool is_white_space(char16_t unit) noexcept {
    return (unit >= u'\t' && unit <= u'\r') || unit == u' ' || unit == u'\x0085' || unit == u'\x00a0' ||
           unit == u'\x1680' || (unit >= u'\x2000' && unit <= u'\x200a') || unit == u'\x2028' || unit == u'\x2029' ||
           unit == u'\x202f' || unit == u'\x205f' || unit == u'\x3000';
}

/// A piece before the rules decide whether anything needs it.
struct candidate {
    const catalog_archetype* archetype;
    std::uint8_t products = 0;
    std::size_t place = 0;
};

class scheduler {
  public:
    scheduler(const product_view& view, clearance_plan& plan) : view_(view), plan_(plan) {}

    /// False when the scan cannot finish.
    [[nodiscard]] bool scan(product_outcome& outcome) {
        for (const auto region : view_.order) {
            const auto* body = view_.resident(region);
            for (std::size_t slot = 0; body && slot < body->objects.size(); ++slot) {
                const auto* object = object_at(*body, slot, outcome);
                if (!object)
                    return false;
                const auto* archetype = find_archetype(*view_.catalog, object->archetype_id);
                if (!archetype || is_waived(*object))
                    continue;
                if (!archetype->id)
                    return false;
                const auto [found, added] =
                    groups_.try_emplace(required_row(ordinal_key(*archetype->id)), candidates_.size());
                if (added)
                    candidates_.push_back({archetype});
                placed_.push_back({region, slot, object, found->second});
            }
        }
        return true;
    }

    void apply_rules() {
        for (const auto& authored : required_row(plan_.settings->rules)) {
            const auto& rule = required_row(authored);
            const auto& subjects = required_row(rule.subject_tags);
            const auto& obstacles = required_row(rule.obstacle_tags);
            auto& planned = plan_.rules.emplace_back();
            planned.subject_missing = !is_in_catalog(subjects);
            planned.obstacle_missing = !is_in_catalog(obstacles);
            auto& sides = sides_.emplace_back(candidates_.size());
            if (planned.subject_missing || planned.obstacle_missing)
                continue;
            for (std::size_t i = 0; i < candidates_.size(); ++i) {
                const auto& tags = candidates_[i].archetype->tags;
                if (has_any(tags, subjects))
                    sides[i] = samples_product;
                if (has_any(tags, obstacles))
                    sides[i] = static_cast<std::uint8_t>(sides[i] | solid_product);
                candidates_[i].products = static_cast<std::uint8_t>(candidates_[i].products | sides[i]);
            }
        }
    }

    void order_pieces() {
        std::unordered_map<std::u16string, std::size_t> resources;
        for (const auto& [id, index] : groups_) {
            auto& piece = candidates_[index];
            if (piece.products == 0)
                continue;
            piece.place = plan_.pieces.size();
            plan_.pieces.push_back({piece.archetype, piece.products, std::nullopt});
            const auto& mesh = piece.archetype->mesh_ref;
            auto reference = mesh ? required_row(ordinal_key(*mesh)) : std::u16string{};
            if (std::ranges::all_of(reference, is_white_space))
                continue;
            const auto [found, added] = resources.try_emplace(reference, plan_.resources.size());
            if (added)
                plan_.resources.push_back({std::move(reference), 0});
            auto& demanded = plan_.resources[found->second].products;
            demanded = static_cast<std::uint8_t>(demanded | piece.products);
            plan_.pieces.back().resource = found->second;
        }
    }

    void list_sides() {
        for (auto object : placed_) {
            const auto index = object.piece;
            if (candidates_[index].products == 0)
                continue;
            for (std::size_t rule = 0; rule < sides_.size(); ++rule) {
                if ((sides_[rule][index] & samples_product) != 0)
                    plan_.rules[rule].subjects.push_back(plan_.objects.size());
                if ((sides_[rule][index] & solid_product) != 0)
                    plan_.rules[rule].obstacles.push_back(plan_.objects.size());
            }
            object.piece = candidates_[index].place;
            plan_.objects.push_back(object);
        }
    }

  private:
    [[nodiscard]] bool is_waived(const region_object& object) const {
        const auto& waiver = plan_.settings->waiver_tag;
        return waiver && object.tags && contains(*object.tags, waiver);
    }

    [[nodiscard]] bool is_in_catalog(const manifest_text_rows& wanted) const {
        return std::ranges::any_of(view_.catalog->archetypes,
                                   [&](const auto& archetype) { return has_any(archetype.tags, wanted); });
    }

    const product_view& view_;
    clearance_plan& plan_;
    std::map<std::u16string, std::size_t> groups_;
    std::vector<candidate> candidates_;
    std::vector<planned_object> placed_;
    /// The products that each rule asks of each candidate.
    std::vector<std::vector<std::uint8_t>> sides_;
};

} // namespace

std::optional<clearance_plan> plan_clearance(const fp::FpScope&, std::shared_ptr<const version> owner,
                                             product_outcome& outcome) {
    const auto view = product_view_of(*owner, product_need::clearance);
    clearance_plan plan;
    plan.owner = std::move(owner);
    if (!view.clearance || !view.clearance->rules || view.clearance->rules->empty())
        return plan;
    plan.settings = view.clearance;
    scheduler schedule(view, plan);
    if (!schedule.scan(outcome))
        return std::nullopt;
    schedule.apply_rules();
    schedule.order_pieces();
    schedule.list_sides();
    return plan;
}

} // namespace khaoz::worlddata::tiles
