#include "folder_library.hpp"

#include "folder_refusal.hpp"

#include <utility>
#include <variant>

namespace khaoz::worlddata::map {

std::shared_ptr<const opened_folder> folder_library::newest() const {
    const std::scoped_lock lock(mutex_);
    return newest_;
}

bool folder_library::stands(const file_ref& revision, folder_budget& budget) const noexcept {
    const auto source = folder_source::open(directory_);
    const auto* folder = std::get_if<folder_source>(&source);
    if (folder == nullptr)
        return false;
    const budget_scope charged(budget);
    const auto start = folder->start(budget);
    const auto* page = std::get_if<folder_bytes>(&start);
    return page != nullptr && page->bytes.size() == revision.bytes && sha256(page->bytes) == revision.sha256;
}

folder_answer<held_piece<opened_folder>> folder_library::open(folder_budget& budget) noexcept {
    const folder_file name{folder_kind::world};
    auto answer = folder_guarded(name, [&]() -> folder_answer<held_piece<opened_folder>> {
        auto map = newest();
        if (!map || !stands(map->map().start().revision, budget)) {
            auto opened = opened_folder::open(directory_, models_, budget.left());
            if (const auto* failure = std::get_if<folder_failure>(&opened))
                return *failure;
            map = std::get<std::shared_ptr<const opened_folder>>(std::move(opened));
            // The one before goes after the lock, because it may be large.
            auto before = map;
            {
                const std::scoped_lock lock(mutex_);
                if (newest_ && newest_->map().start().revision == map->map().start().revision)
                    map = newest_;
                else
                    newest_.swap(before);
            }
        }
        return held_piece<opened_folder>(map, map->cost(), budget);
    });
    if (auto* failure = std::get_if<folder_failure>(&answer);
        failure != nullptr && failure->fault == folder_fault::over_budget)
        *failure = {folder_fault::over_budget, name};
    return answer;
}

} // namespace khaoz::worlddata::map
