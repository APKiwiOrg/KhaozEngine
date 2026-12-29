#include "water_scope_witness.hpp"

#include "map_text.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <map>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::uint64_t identity_row_bytes = 64;
constexpr std::uint64_t view_row_bytes = 32;
constexpr std::uint64_t parent_owner_bytes = 16;
constexpr std::uint64_t rank_bytes = 4;
static_assert(sizeof(std::uint32_t) == rank_bytes);
static_assert(sizeof(scene_resource_identity) <= identity_row_bytes);
static_assert(sizeof(water_witness_key) <= view_row_bytes);
static_assert(sizeof(std::shared_ptr<const scene_witness>) <= parent_owner_bytes);

std::uint64_t key_bytes(const scene_resource_identity& row) noexcept {
    return identity_row_bytes + row.kind.size() + row.id.size();
}

void reserve(scene_acquisition_admission::workspace* work, std::uint64_t bytes) {
    if (work)
        work->reserve(bytes);
}

bool less(const auto& a, const auto& b) noexcept {
    const auto order = ordinal_compare(a.kind, b.kind);
    return order == 0 ? ordinal_compare(a.id, b.id) < 0 : order < 0;
}

class witness_text {
  public:
    explicit witness_text(scene_acquisition_admission::workspace* work) : work_(work) {}

    void add(std::string_view value) {
        if (value.empty())
            return;
        const auto position = values_.lower_bound(value);
        if (position != values_.end() && position->first == value)
            return;
        reserve(work_, 64);
        values_.emplace_hint(position, value, std::string_view{});
    }

    std::unique_ptr<char[]> own(const scene_witness& parent, std::size_t& bytes) {
        if (values_.empty())
            return {};
        for (const auto* rows : {&parent.required, &parent.present, &parent.known_empty, &parent.unavailable})
            for (const auto& row : *rows) {
                lend(row.kind);
                lend(row.id);
            }
        for (const auto& [source, borrowed] : values_)
            if (borrowed.empty())
                bytes += source.size();
        if (bytes == 0)
            return {};
        reserve(work_, bytes);
        auto copy = std::make_unique_for_overwrite<char[]>(bytes);
        auto* next = copy.get();
        for (auto& [source, borrowed] : values_)
            if (borrowed.empty()) {
                std::ranges::copy(source, next);
                borrowed = std::string_view(next, source.size());
                next += source.size();
            }
        return copy;
    }

    water_witness_key key(std::string_view kind, std::string_view id) const { return {get(kind), get(id)}; }

  private:
    void lend(std::string_view value) {
        if (const auto found = values_.find(value); found != values_.end())
            found->second = value;
    }

    std::string_view get(std::string_view value) const {
        return value.empty() ? std::string_view{} : values_.at(value);
    }

    scene_acquisition_admission::workspace* work_;
    std::map<std::string_view, std::string_view, ordinal_less> values_;
};

std::vector<std::uint32_t> appended(std::span<const scene_resource_identity> parent,
                                    std::span<const water_witness_key> acquired,
                                    scene_acquisition_admission::workspace* work) {
    std::vector<std::uint32_t> rows;
    const auto new_to_parent = [&](const water_witness_key& key) {
        return !std::binary_search(parent.begin(), parent.end(), key,
                                   [](const auto& a, const auto& b) { return less(a, b); });
    };
    const auto count = static_cast<std::size_t>(std::ranges::count_if(acquired, new_to_parent));
    reserve(work, rank_bytes * count);
    rows.reserve(count);
    for (std::size_t rank = 0; rank < acquired.size(); ++rank)
        if (new_to_parent(acquired[rank]))
            rows.push_back(static_cast<std::uint32_t>(rank));
    return rows;
}

} // namespace

water_scope_witness water_scope_witnesses::requested() const noexcept {
    if (!parent_)
        return {};
    return {parent_->closure_hash,
            parent_->generation,
            parent_->scope_digest,
            {{{parent_->required, rows_[0], appended_[0], true},
              {parent_->present, rows_[1], appended_[1], true},
              {complete_ ? std::span<const scene_resource_identity>{parent_->known_empty}
                         : std::span<const scene_resource_identity>{},
               {},
               {},
               false},
              {{}, rows_[3], {}, false}}},
            complete_,
            false};
}

water_scope_witness water_scope_witnesses::acquired() const noexcept {
    if (!parent_)
        return {};
    return {
        parent_->closure_hash,
        parent_->generation,
        std::string_view(digest_.data(), digest_.size()),
        {{{{}, rows_[0], {}, false}, {{}, rows_[1], {}, false}, {{}, rows_[2], {}, false}, {{}, rows_[3], {}, false}}},
        complete_,
        false};
}

std::uint64_t water_scope_witnesses::inventory() const noexcept {
    auto bytes = parent_owner_bytes + digest_.size() + text_bytes_;
    for (const auto& group : rows_)
        bytes += view_row_bytes * group.size();
    for (const auto& group : appended_)
        bytes += rank_bytes * group.size();
    return bytes;
}

std::uint64_t water_scope_witnesses::excluded_inventory() const noexcept {
    if (!parent_)
        return 0;
    auto bytes = 192U + parent_->closure_hash.size() + parent_->generation.size() + parent_->scope_digest.size();
    for (const auto* rows : {&parent_->required, &parent_->present, &parent_->known_empty, &parent_->unavailable})
        for (const auto& row : *rows)
            bytes += key_bytes(row);
    return bytes;
}

void water_scope_witness_inventory::insert(keys& target, scene_resource_identity row,
                                           scene_acquisition_admission::workspace& workspace, first_seen* order) {
    if (target.contains(row))
        return;
    workspace.reserve(32U + key_bytes(row) + (order ? 8U : 0U));
    const auto position = target.insert(std::move(row)).first;
    if (order)
        order->push_back(&*position);
}

void water_scope_witness_inventory::record(scene_witness witness, scene_acquisition_admission::workspace& workspace) {
    workspace.reserve(32U + witness.scope_digest.size());
    scopes_.push_back(std::move(witness.scope_digest));
    for (auto& row : witness.required)
        insert(required_, std::move(row), workspace);
    for (auto& row : witness.present)
        insert(present_, std::move(row), workspace);
    for (auto& row : witness.known_empty)
        insert(empty_, std::move(row), workspace, &empty_order_);
    for (auto& row : witness.unavailable)
        insert(unavailable_, std::move(row), workspace, &unavailable_order_);
}

void water_scope_witness_inventory::cell(std::string id, scene_acquisition_admission::workspace& workspace) {
    workspace.reserve(32U + id.size());
    cells_.push_back(std::move(id));
}

std::string water_scope_witness_inventory::scope_digest(const fp::FpScope& scope, std::string_view policy) const {
    std::vector<std::string_view> scopes(scopes_.begin(), scopes_.end());
    std::vector<std::string_view> cells(cells_.begin(), cells_.end());
    std::ranges::sort(scopes, ordinal_less{});
    std::ranges::sort(cells, ordinal_less{});
    auto hash = digest_stream("");
    std::string buffer;
    form_writer out(scope, buffer, member_order::written, hash);
    out.array([&] {
        out.text(policy);
        for (const auto id : scopes)
            out.text(id);
        for (const auto id : cells)
            out.text(id);
    });
    out.flush();
    return hex_text(hash.digest());
}

water_scope_witnesses water_scope_witness_inventory::finish(const fp::FpScope& fp,
                                                            std::shared_ptr<const scene_witness> parent,
                                                            std::string_view policy, bool complete,
                                                            scene_acquisition_admission::workspace* work) const {
    reserve(work, 512U + parent_owner_bytes + 64U + 16U * (scopes_.size() + cells_.size()));
    water_scope_witnesses result;
    result.parent_ = std::move(parent);
    result.complete_ = complete;
    std::ranges::copy(scope_digest(fp, policy), result.digest_.begin());
    witness_text text(work);
    const auto add = [&](const keys& rows) {
        for (const auto& row : rows) {
            text.add(row.kind);
            text.add(row.id);
        }
    };
    add(required_);
    add(present_);
    if (complete)
        add(empty_);
    add(unavailable_);
    if (!cells_.empty())
        text.add("WaterCell");
    for (const auto& id : cells_)
        text.add(id);
    result.text_ = text.own(*result.parent_, result.text_bytes_);
    const auto project = [&](auto& output, const keys& input, bool include_cells) {
        const auto count = input.size() + (include_cells ? cells_.size() : 0);
        reserve(work, view_row_bytes * count);
        output.reserve(count);
        for (const auto& row : input)
            output.push_back(text.key(row.kind, row.id));
        if (include_cells && !cells_.empty()) {
            for (const auto& id : cells_)
                output.push_back(text.key("WaterCell", id));
            std::ranges::sort(output, [](const auto& a, const auto& b) { return less(a, b); });
            const auto duplicate = std::ranges::unique(
                output, [](const auto& a, const auto& b) { return a.kind == b.kind && a.id == b.id; });
            if (!duplicate.empty()) {
                const auto unique = static_cast<std::size_t>(duplicate.begin() - output.begin());
                reserve(work, view_row_bytes * unique);
                std::vector<water_witness_key>(output.begin(), duplicate.begin()).swap(output);
                if (work)
                    work->release(view_row_bytes * count);
            }
        }
    };
    project(result.rows_[0], required_, true);
    project(result.rows_[1], present_, complete);
    const auto first = [&](auto& output, const first_seen& order) {
        reserve(work, view_row_bytes * order.size());
        output.reserve(order.size());
        for (const auto* row : order)
            output.push_back(text.key(row->kind, row->id));
    };
    if (complete)
        first(result.rows_[2], empty_order_);
    first(result.rows_[3], unavailable_order_);
    result.appended_[0] = appended(result.parent_->required, result.rows_[0], work);
    result.appended_[1] = appended(result.parent_->present, result.rows_[1], work);
    return result;
}

} // namespace khaoz::worlddata::map
