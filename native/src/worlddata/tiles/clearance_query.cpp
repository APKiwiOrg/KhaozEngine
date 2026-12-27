#include "clearance_query.hpp"

#include "common/fp_scope.hpp"
#include "list_sort.hpp"
#include "tile_math.hpp"

#include <algorithm>
#include <cmath>
#include <map>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr double bucket_metres = 16.0, farthest_bucket = 0x1p40, most_buckets = 1024.0;

using bucket = std::pair<std::int64_t, std::int64_t>;

/// NaN gives zero, as its conversion does in .NET 10.
std::int64_t bucket_of(float metres) noexcept {
    const double index = std::floor(double{metres} / bucket_metres);
    return std::isnan(index) ? 0 : static_cast<std::int64_t>(std::clamp(index, -farthest_bucket, farthest_bucket));
}

/// The buckets under some bounds, both ends included.
class bucket_range {
  public:
    explicit bucket_range(const planar_bounds& bounds) noexcept
        : lowest_(bucket_of(bounds.lowest.x), bucket_of(bounds.lowest.z)),
          highest_(bucket_of(bounds.highest.x), bucket_of(bounds.highest.z)) {}

    [[nodiscard]] bool is_wide() const noexcept {
        const auto count = [](std::int64_t first, std::int64_t last) {
            return static_cast<double>(last - first) + 1.0;
        };
        return count(lowest_.first, highest_.first) * count(lowest_.second, highest_.second) > most_buckets;
    }

    template <class Visit> void for_each(const Visit& visit) const {
        for (auto z = lowest_.second; z <= highest_.second; ++z)
            for (auto x = lowest_.first; x <= highest_.first; ++x)
                visit(bucket{x, z});
    }

  private:
    bucket lowest_, highest_;
};

/// Bounds that share no more than an edge touch, and NaN never does.
bool touch(const planar_bounds& left, const planar_bounds& right) noexcept {
    return left.lowest.x <= right.highest.x && right.lowest.x <= left.highest.x && left.lowest.z <= right.highest.z &&
           right.lowest.z <= left.highest.z;
}

/// The obstacles of one rule by the buckets under them. Those under too many buckets are kept apart.
class obstacle_index {
  public:
    explicit obstacle_index(std::span<const placed_piece> obstacles)
        : obstacles_(obstacles), last_asked_by_(obstacles.size()) {
        for (std::size_t i = 0; i < obstacles.size(); ++i) {
            const bucket_range range(obstacles[i].bounds);
            if (range.is_wide())
                wide_.push_back(i);
            else
                range.for_each([&](const bucket& at) { buckets_[at].push_back(i); });
        }
    }

    /// The obstacles whose bounds touch those of the next subject, in ascending order.
    [[nodiscard]] const std::vector<std::size_t>& candidates_for(const planar_bounds& subject) {
        candidates_.clear();
        ++subject_;
        const auto consider = [&](std::size_t obstacle) {
            if (std::exchange(last_asked_by_[obstacle], subject_) != subject_ &&
                touch(subject, obstacles_[obstacle].bounds))
                candidates_.push_back(obstacle);
        };
        const bucket_range range(subject);
        if (range.is_wide()) {
            for (std::size_t i = 0; i < obstacles_.size(); ++i)
                consider(i);
            return candidates_;
        }
        range.for_each([&](const bucket& at) {
            if (const auto found = buckets_.find(at); found != buckets_.end())
                std::ranges::for_each(found->second, consider);
        });
        std::ranges::for_each(wide_, consider);
        std::ranges::sort(candidates_);
        return candidates_;
    }

  private:
    std::span<const placed_piece> obstacles_;
    std::map<bucket, std::vector<std::size_t>> buckets_;
    std::vector<std::size_t> wide_, candidates_;
    /// The number of the last subject that considered each obstacle, counted from one.
    std::vector<std::size_t> last_asked_by_;
    std::size_t subject_ = 0;
};

/// What the pieces that name one resource share.
struct prepared_resource {
    std::optional<mesh_result> mesh;
    std::optional<solid_result> solid;
    std::optional<samples_result> samples;
};

class clearance_check {
  public:
    clearance_check(const fp::FpScope& scope, const clearance_plan& plan, std::span<const clearance_mesh_input> meshes,
                    runtime_math math)
        : scope_(scope), plan_(plan), meshes_(meshes), math_(math), resources_(meshes.size()),
          is_ready_(plan.pieces.size()), placed_(plan.objects.size()) {}

    [[nodiscard]] clearance_result run() {
        add_rule_issues();
        if (!prepare_pieces() || !check_rules())
            result_.issues.clear();
        return std::move(result_);
    }

  private:
    void add_rule_issues() {
        for (std::size_t rule = 0; rule < plan_.rules.size(); ++rule) {
            if (plan_.rules[rule].subject_missing)
                result_.issues.emplace_back(rule_issue{rule, rule_side::subject});
            if (plan_.rules[rule].obstacle_missing)
                result_.issues.emplace_back(rule_issue{rule, rule_side::obstacle});
        }
    }

    [[nodiscard]] bool prepare_pieces() {
        for (std::size_t piece = 0; piece < plan_.pieces.size(); ++piece) {
            const auto fault = prepare(piece);
            if (result_.failure)
                return false;
            if (fault)
                result_.issues.emplace_back(mesh_issue{piece, *fault});
            is_ready_[piece] = !fault;
        }
        return true;
    }

    /// The solid comes first, and without it the piece needs no samples.
    [[nodiscard]] std::optional<piece_fault> prepare(std::size_t index) {
        const auto& piece = plan_.pieces[index];
        if (!piece.resource)
            return blank_reference{};
        const auto& input = meshes_[*piece.resource];
        if (const auto* fault = std::get_if<acquisition_fault>(&input))
            return *fault;
        auto& [mesh, solid, samples] = resources_[*piece.resource];
        if (!mesh)
            mesh = validate_mesh(scope_, std::get<mesh_view>(input));
        if (!mesh->mesh)
            return refused_geometry{mesh->fault, mesh->element};
        const float cell_size = plan_.settings->cell_size;
        if ((piece.products & solid_product) != 0) {
            if (!solid)
                solid = build_solid(scope_, *mesh->mesh, cell_size);
            if (solid->fault == solid_fault::too_many_cells)
                return oversized_solid{solid->requested_cells};
            if (!solid->solid)
                result_.failure = tall_piece{index};
        }
        if (!result_.failure && (piece.products & samples_product) != 0) {
            if (!samples)
                samples = sample_mesh(scope_, *mesh->mesh, cell_size);
            if (!samples->samples)
                result_.failure = tall_piece{index};
        }
        return std::nullopt;
    }

    [[nodiscard]] bool check_rules() {
        for (std::size_t rule = 0; rule < plan_.rules.size(); ++rule) {
            const auto subjects = ready_objects(plan_.rules[rule].subjects);
            if (result_.failure)
                return false;
            const auto obstacles = ready_objects(plan_.rules[rule].obstacles);
            if (result_.failure)
                return false;
            const float tolerance = required_row(required_row(plan_.settings->rules)[rule]).tolerance;
            const auto search = find_overlaps(scope_, {placed(subjects), placed(obstacles)}, tolerance, math_);
            if (search.singular_obstacle) {
                result_.failure = singular_object{obstacles[*search.singular_obstacle]};
                return false;
            }
            for (const auto& pair : search.pairs) {
                const auto subject = subjects[pair.subject];
                const auto object = borrowed(plan_.objects[subject].object);
                result_.issues.emplace_back(
                    overlap_issue{rule, subject, obstacles[pair.obstacle], region_of(object.x, object.z), pair.depth});
            }
        }
        return true;
    }

    /// Places the objects of the ready pieces in the order of the plan, and then sorts them by id.
    [[nodiscard]] std::vector<std::size_t> ready_objects(const std::vector<std::size_t>& side) {
        std::vector<std::size_t> objects;
        for (const auto object : side) {
            if (!is_ready_[plan_.objects[object].piece])
                continue;
            if (!placed_[object])
                place(object);
            if (result_.failure)
                return {};
            objects.push_back(object);
        }
        sort_as_list(std::span(objects), [&](std::size_t left, std::size_t right) {
            return borrowed(plan_.objects[left].object).id < borrowed(plan_.objects[right].object).id;
        });
        return objects;
    }

    void place(std::size_t index) {
        const auto& [region, slot, held, piece] = plan_.objects[index];
        const auto& [archetype, products, resource] = plan_.pieces[piece];
        const auto object = borrowed(held);
        product_outcome outcome;
        const auto to_world = local_to_world(scope_, *plan_.owner, {*archetype, object}, outcome);
        if (outcome.failed()) {
            result_.failure = unplaced_object{index, outcome};
            return;
        }
        const auto& [mesh, solid, samples] = resources_[required_row(resource)];
        placed_[index] =
            placed_piece{object.id, to_world,
                         clearance_world_bounds(scope_, required_row(required_row(mesh).mesh), to_world, math_),
                         samples && samples->samples ? &*samples->samples : nullptr,
                         solid && solid->solid ? &*solid->solid : nullptr};
    }

    [[nodiscard]] std::vector<placed_piece> placed(const std::vector<std::size_t>& objects) const {
        std::vector<placed_piece> pieces;
        pieces.reserve(objects.size());
        for (const auto object : objects)
            pieces.push_back(required_row(placed_[object]));
        return pieces;
    }

    const fp::FpScope& scope_;
    const clearance_plan& plan_;
    std::span<const clearance_mesh_input> meshes_;
    runtime_math math_;
    std::vector<prepared_resource> resources_;
    std::vector<bool> is_ready_;
    std::vector<std::optional<placed_piece>> placed_;
    clearance_result result_;
};

} // namespace

overlap_search find_overlaps(const fp::FpScope& scope, const placed_sides& sides, float tolerance, runtime_math math) {
    const auto& [subjects, obstacles] = sides;
    overlap_search search;
    obstacle_index index(obstacles);
    for (std::size_t i = 0; i < subjects.size(); ++i) {
        const auto& subject = subjects[i];
        for (const auto candidate : index.candidates_for(subject.bounds)) {
            const auto& obstacle = obstacles[candidate];
            if (obstacle.id == subject.id)
                continue;
            const auto found = clearance_depth(scope, *subject.samples, subject.to_world, *obstacle.solid,
                                               obstacle.to_world, tolerance, math);
            if (found.outcome == probe_outcome::singular_obstacle)
                return {{}, candidate};
            if (found.outcome == probe_outcome::penetration)
                search.pairs.push_back({i, candidate, found.depth});
        }
    }
    return search;
}

bool has_solid_cells(const clearance_plan& plan) noexcept {
    return !plan.settings || (plan.settings->cell_size >= min_solid_cell && plan.settings->cell_size <= max_solid_cell);
}

clearance_result check_clearance(const fp::FpScope& scope, const clearance_plan& plan,
                                 std::span<const clearance_mesh_input> meshes, runtime_math math) {
    if (meshes.size() != plan.resources.size())
        throw std::logic_error("A clearance check needs one input for each resource");
    if (!has_solid_cells(plan))
        throw std::logic_error("A clearance check needs settings with a valid cell size");
    return clearance_check(scope, plan, meshes, math).run();
}

} // namespace khaoz::worlddata::tiles
