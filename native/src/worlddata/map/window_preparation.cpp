#include "window_preparation.hpp"

#include "answer_errors.hpp"
#include "refusal_error.hpp"
#include "scene_capture_checks.hpp"

#include <array>
#include <filesystem>
#include <new>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

struct step_row {
    window_step step;
    bool reads_map;
};

constexpr std::array window_steps{
    step_row{window_step::scene, true},           step_row{window_step::plant_inputs, true},
    step_row{window_step::placement_cells, true}, step_row{window_step::placements, false},
    step_row{window_step::plant_rows, false},     step_row{window_step::window_roofs, false}};

} // namespace

template <typename Work> void window_preparation::attempt(const Work& work) noexcept {
    const auto refused = [this](window_status status, std::optional<refusal> detail) {
        auto capacity = status == window_status::capacity_exceeded ? detail : std::nullopt;
        refuse(status, std::move(detail), std::move(capacity));
    };
    try {
        work();
    } catch (const std::bad_alloc&) {
        refused(window_status::out_of_memory, refusal(refusal_reason::out_of_memory));
    } catch (const std::length_error&) {
        refused(window_status::out_of_memory, refusal(refusal_reason::out_of_memory));
    } catch (window_refused& error) {
        refuse(error.status, std::move(error.detail), std::move(error.capacity));
    } catch (scene_refused& error) {
        refused(window_status_of(error.status), std::move(error.detail));
    } catch (refusal_error& error) {
        refused(window_status_of(scene_classify(error.detail)), std::move(error.detail));
    } catch (limit_reached& error) {
        refused(window_status::capacity_exceeded, std::move(error.detail));
    } catch (const std::filesystem::filesystem_error&) {
        refused(window_status::corrupt, {});
    }
}

window_preparation::window_preparation(const open_map& map, std::shared_ptr<const scene_generation> generation,
                                       const scene_scope& scope, const scene_acquisition_limits& limits,
                                       std::span<window_product* const> products) noexcept {
    attempt([&] {
        products_.assign(products.begin(), products.end());
        inputs_ = std::make_unique<window_inputs>(map, std::move(generation), scope, limits);
        if (!seek())
            finish();
    });
}

window_preparation::~window_preparation() {
    if (state_ == window_state::working)
        discard();
}

window_state window_preparation::advance() noexcept {
    if (state_ == window_state::working)
        attempt([this] { piece(); });
    return state_;
}

scene_admission_counts window_preparation::admitted() const {
    return inputs_ ? inputs_->admitted() : scene_admission_counts{};
}

bool window_preparation::seek() noexcept {
    const std::span steps(window_steps);
    for (; row_ < steps.size(); ++row_, product_ = 0)
        for (; product_ < products_.size(); ++product_)
            if (products_[product_]->joins(steps[row_].step))
                return true;
    return false;
}

void window_preparation::piece() {
    const std::span steps(window_steps);
    const auto [step, reads] = steps[row_];
    step_ = step;
    if (!products_[product_]->advance(step, *inputs_))
        return;
    ++product_;
    const auto more = seek();
    if (reads && !(more && steps[row_].reads_map))
        inputs_->manifest().after_last_read(inputs_->generation()->lease());
    if (!more)
        finish();
}

void window_preparation::finish() noexcept {
    for (auto* product : products_)
        product->whole_ = true;
    if (inputs_) {
        inputs_->release_scene();
        // What outlives the window holds its ledger.
        inputs_->ledger().forget_names();
    }
    state_ = window_state::whole;
}

void window_preparation::refuse(window_status status, std::optional<refusal> detail,
                                std::optional<refusal> capacity) noexcept {
    discard();
    failure_.emplace(window_failure{step_, status, std::move(detail), std::move(capacity)});
    state_ = window_state::refused;
}

void window_preparation::discard() noexcept {
    for (auto* product : products_)
        product->discard();
    if (inputs_)
        inputs_->release_scene();
}

} // namespace khaoz::worlddata::map
