#pragma once

#include "plant_chunk_view.hpp"
#include "refusal.hpp"
#include "scene_acquisition_admission.hpp"

#include <cstdint>
#include <optional>

namespace khaoz::worlddata::map {

/// Counts the scopes and faces of one chunk on the ledger of its window, as every other acquisition and compilation.
class plant_ledger {
  public:
    plant_ledger(scene_acquisition_admission* admission, const plant_work& work, const plant_limits& limits) noexcept
        : admission_(admission), work_(work), scope_limit_(limits.prepare_scopes) {}
    plant_ledger(const plant_ledger&) = delete;
    plant_ledger& operator=(const plant_ledger&) = delete;
    ~plant_ledger() { static_cast<void>(settle()); }

    /// Counts what the chunk has done, or is about to compile, since the last call, and the faces that a compilation
    /// reserves beyond its own. False ends the chunk: its limit knows neither these nor the faces of its paint, so the
    /// ledger can be full first.
    [[nodiscard]] bool settle(std::int64_t beyond = 0) noexcept;
    /// Keeps a refusal that the ledger gave to the paint of the chunk.
    void refuse(const refusal& detail) noexcept;
    [[nodiscard]] const std::optional<refusal>& refused() const noexcept { return refused_; }

  private:
    scene_acquisition_admission* admission_;
    const plant_work& work_;
    std::int64_t scope_limit_;
    std::int64_t scopes_ = 0;
    std::int64_t faces_ = 0;
    std::optional<refusal> refused_;
};

/// Counts each compilation of a context. A refusal of the ledger ends the chunk once the context is done.
struct plant_face_count {
    std::int64_t& faces;
    plant_ledger* ledger;

    void add(std::int64_t more) const noexcept {
        faces += more;
        if (ledger != nullptr)
            static_cast<void>(ledger->settle());
    }
};

} // namespace khaoz::worlddata::map
