#include "leased_ground.hpp"

#include "answer_errors.hpp"
#include "surface_scope.hpp"

#include <utility>

namespace khaoz::worlddata::map {
namespace {

std::string_view native_digest(const map_lease& lease) noexcept {
    const auto* digest = std::get_if<std::string>(&lease.picture().root->native_digest());
    return digest ? std::string_view(*digest) : std::string_view{};
}

class leased_session final : public acquisition_source {
  public:
    leased_session(std::unique_ptr<surface_session> session, std::string digest,
                   const paint_window_search* paint) noexcept
        : session_(std::move(session)), scope_digest_(std::move(digest)), paint_(paint) {}

    std::string_view snapshot_id() const noexcept override { return session_->lease().picture().snapshot_id; }
    std::string_view root_sha256() const noexcept override { return native_digest(session_->lease()); }
    acquisition_observation<acquisition_discovery> find() noexcept override {
        const auto before = pages_read();
        auto found = paint_ != nullptr ? session_->find(*paint_) : session_->find();
        const auto pages = pages_read() - before;
        if (auto* patches = std::get_if<found_patches>(&found))
            return {acquisition_discovery{std::move(*patches), snapshot_id(), scope_digest_}, pages};
        if (auto* error = std::get_if<refusal>(&found))
            return {std::move(*error), pages};
        if (const auto* exact = std::get_if<exact_status>(&found))
            return {*exact, pages};
        return {refusal(refusal_reason::out_of_memory), pages};
    }
    acquisition_observation<patch_answer> read(patch_key_view key) noexcept override {
        const auto before = pages_read();
        auto value = session_->read(key);
        return {std::move(value), pages_read() - before};
    }
    lattice_result<std::optional<effective_surface>> surface(std::string_view id) noexcept override {
        return native_acquisition_surface(*session_, id);
    }
    lattice_result<std::optional<std::span<const surface_incident_record>>>
    incidents(patch_key_view key) noexcept override {
        return session_->incidents(key);
    }
    lattice_result<bool> meets(const surface_patch& patch) noexcept override {
        return native_patch_meets(*session_, patch);
    }
    const acquisition_reservations& reserved() const noexcept override { return session_->reserved(); }
    std::int32_t pages_read() const noexcept override { return session_->pages_read(); }
    bool vouches_for_patch_digests() const noexcept override { return true; }

  private:
    std::unique_ptr<surface_session> session_;
    std::string scope_digest_;
    const paint_window_search* paint_;
};

} // namespace

std::string_view leased_ground::root_sha256() const noexcept { return native_digest(*lease_); }

std::vector<const map_surface*> leased_ground::every_floor() const {
    const auto& surfaces = lease_->picture().surfaces;
    std::vector<const map_surface*> floors;
    floors.reserve(surfaces.size());
    for (const auto& surface : surfaces)
        floors.push_back(&surface);
    return floors;
}

ground_session leased_ground::open(const space_scope& scope, const ground_options& options) const noexcept {
    try {
        std::vector<std::size_t> rows;
        rows.reserve(options.floors.size());
        for (const auto* floor : options.floors)
            rows.push_back(static_cast<std::size_t>(floor - lease_->picture().surfaces.data()));
        auto opened = surface_session::open(map_lease::of(lease_), scope,
                                            {options.shared_budget, std::span<const std::size_t>(rows),
                                             options.charge_skipped, options.scene_admission, options.payloads});
        if (auto* error = std::get_if<refusal>(&opened))
            return std::move(*error);
        auto digest = scope_digest(scope);
        if (auto* error = std::get_if<refusal>(&digest))
            return std::move(*error);
        return std::make_unique<leased_session>(std::get<std::unique_ptr<surface_session>>(std::move(opened)),
                                                std::get<std::string>(std::move(digest)), options.paint);
    } catch (...) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
