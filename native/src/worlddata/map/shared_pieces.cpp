#include "shared_pieces.hpp"

#include <tuple>

namespace khaoz::worlddata::map {

bool shared_pieces::key_less::operator()(const typed_key& a, const typed_key& b) const noexcept {
    const auto values = [](const typed_key& key) {
        static constexpr file_ref absent{};
        const auto& [name, file, settings, companion] = key.piece;
        const auto& first = file ? *file : absent;
        const auto& second = companion ? *companion : absent;
        return std::tuple_cat(std::tuple(file.has_value(), companion.has_value()),
                              std::tie(first.sha256, first.bytes, name.kind, name.place.z, name.place.x, name.n,
                                       settings, key.type, second.sha256, second.bytes));
    };
    return values(a) < values(b);
}

shared_pieces::stored_piece::~stored_piece() { home_->remove(*this); }

shared_pieces::priced_piece shared_pieces::table::find(const typed_key& key) const {
    const std::scoped_lock lock(mutex_);
    const auto found = rows_.find(key);
    return found == rows_.end() ? priced_piece{} : priced_piece{found->second.piece.lock(), found->second.cost};
}

shared_pieces::priced_piece shared_pieces::table::add(priced_piece made) {
    const std::scoped_lock lock(mutex_);
    ++counts_.read;
    auto& row = rows_[made.piece->key_];
    if (auto earlier = row.piece.lock()) {
        ++counts_.read_twice;
        return {std::move(earlier), row.cost};
    }
    counts_.bytes += made.cost.kept;
    counts_.bytes -= row.cost.kept;
    row = {made.piece, made.piece.get(), made.cost};
    return made;
}

void shared_pieces::table::remove(const stored_piece& piece) noexcept {
    const std::scoped_lock lock(mutex_);
    const auto found = rows_.find(piece.key_);
    if (found == rows_.end() || found->second.address != &piece)
        return;
    counts_.bytes -= found->second.cost.kept;
    rows_.erase(found);
}

store_counts shared_pieces::table::counts() const noexcept {
    const std::scoped_lock lock(mutex_);
    auto counts = counts_;
    counts.pieces = rows_.size();
    return counts;
}

} // namespace khaoz::worlddata::map
