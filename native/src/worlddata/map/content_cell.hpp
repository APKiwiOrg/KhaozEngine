#pragma once

#include <cstdint>
#include <memory>
#include <mutex>
#include <type_traits>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

enum class cell_memory : std::uint8_t {
    /// The content stays while somebody uses it.
    while_used,
    /// The content stays as long as the cell.
    always
};

/// The content of one file whose name holds its hash. Every generation that names the file shares the cell.
template <typename Value> class content_cell {
  public:
    using content = std::shared_ptr<const Value>;

    explicit content_cell(cell_memory memory = cell_memory::while_used) noexcept : memory_(memory) {}

    /// Gives the content that is there, or the answer of `read`, a variant of content and a refusal that is not kept.
    // A second thread waits here for the first one, so a file is read once.
    template <typename Read> [[nodiscard]] std::invoke_result_t<const Read&> get(const Read& read) const {
        const std::scoped_lock lock(mutex_);
        if (auto used = used_.lock())
            return used;
        auto answer = read();
        if (const auto* value = std::get_if<content>(&answer)) {
            used_ = *value;
            if (memory_ == cell_memory::always)
                kept_ = *value;
        }
        return answer;
    }

    /// Gives a cell the content that needs no reading. Nobody else may know the cell yet.
    void put(content value) {
        used_ = value;
        kept_ = std::move(value);
    }

  private:
    cell_memory memory_;
    mutable std::mutex mutex_;
    mutable std::weak_ptr<const Value> used_;
    mutable content kept_;
};

} // namespace khaoz::worlddata::map
