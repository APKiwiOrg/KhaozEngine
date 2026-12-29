#include "tiles_save_disk_model.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::test {
namespace {

using save_files::folder_part;
using save_files::io_reason;
using save_files::rename_effect;
using save_tiles::save_file_step;
using save_tiles::save_step_result;

constexpr unsigned parent_depth = 3;

save_disk_image::names& visible_names(save_disk_image& disk, folder_part part) {
    return part == folder_part::root ? disk.visible_root : disk.visible_region_names;
}

bool accessible(const save_disk_image& disk, folder_part part) noexcept {
    return disk.visible_parents == parent_depth && (part != folder_part::regions || disk.visible_regions);
}

save_files::error fault_error(io_reason reason, save_files::operation step = save_files::operation::write) noexcept {
    return {reason, step, static_cast<std::uint32_t>(reason) + 1, {}, {}};
}

save_step_result failed(io_reason reason) noexcept { return {rename_effect::unchanged, fault_error(reason)}; }

std::vector<std::byte> copy_bytes(std::string_view text) {
    const auto bytes = std::as_bytes(std::span(text));
    return {bytes.begin(), bytes.end()};
}

} // namespace

unsigned save_disk_image::optional_writeback() const {
    unsigned bits = 0;
    if (visible_parents != durable_parents)
        bits |= 1U;
    if (visible_root != durable_root)
        bits |= 2U;
    if (visible_region_names != durable_region_names)
        bits |= 4U;
    if (std::ranges::any_of(payloads,
                            [](const payload& bytes) { return bytes.dirty && bytes.cached != bytes.durable; }))
        bits |= 8U;
    if (visible_regions != durable_regions)
        bits |= 16U;
    return bits;
}

save_disk_image save_disk_image::power_cut(unsigned background,
                                           std::optional<std::span<const std::size_t>> edits) const {
    auto recovered = *this;
    recovered.visible_parents = (background & 1U) != 0 ? visible_parents : durable_parents;
    recovered.visible_regions = (background & 16U) != 0 ? visible_regions : durable_regions;
    recovered.visible_root = (background & 2U) != 0 ? visible_root : durable_root;
    recovered.visible_region_names = (background & 4U) != 0 ? visible_region_names : durable_region_names;
    if (edits) {
        recovered.visible_root = durable_root;
        recovered.visible_region_names = durable_region_names;
        for (const auto index : *edits) {
            const auto& edit = pending_names.at(index);
            auto& directory = visible_names(recovered, edit.part);
            const auto origin = directory.find(edit.source);
            if (origin != directory.end() && origin->second == edit.inode)
                directory.erase(origin);
            if (!edit.destination.empty())
                directory.insert_or_assign(edit.destination, edit.inode);
        }
    }
    if (recovered.visible_parents != parent_depth) {
        recovered.visible_regions = false;
        recovered.visible_root.clear();
    }
    if (!recovered.visible_regions)
        recovered.visible_region_names.clear();
    recovered.durable_parents = recovered.visible_parents;
    recovered.durable_regions = recovered.visible_regions;
    recovered.durable_root = recovered.visible_root;
    recovered.durable_region_names = recovered.visible_region_names;
    recovered.pending_names.clear();
    for (auto& content : recovered.payloads) {
        if ((background & 8U) != 0 && content.dirty)
            content.durable = content.cached;
        content.cached = content.durable;
        content.dirty = false;
    }
    return recovered;
}

void save_disk_image::put(folder_part folder, std::u16string_view name, std::string_view bytes,
                          std::optional<std::string_view> stale) {
    visible_parents = durable_parents = parent_depth;
    if (folder == folder_part::regions)
        visible_regions = durable_regions = true;
    auto& current = visible_names(*this, folder);
    auto& persisted = folder == folder_part::root ? durable_root : durable_region_names;
    current.insert_or_assign(std::u16string(name), payloads.size());
    persisted.insert_or_assign(std::u16string(name), payloads.size());
    payloads.push_back({copy_bytes(bytes), copy_bytes(stale.value_or(bytes)), false});
}

save_step_result save_disk_model::execute(const save_tiles::save_step& step,
                                          std::span<const std::byte> bytes) noexcept {
    try {
        ++step_;
        const auto mode = fault_.at == step_ ? fault_.mode : save_disk_fault::effect::none;
        const auto result = failed_ && fault_.block_refusal_removal && step.kind == save_file_step::remove
                                ? failed(io_reason::sharing_violation)
                                : operate(step, bytes, mode);
        failed_ = failed_ || result.failure.has_value();
        if (trace_)
            events.push_back(
                {step.kind, step.folder, step.source ? std::u16string(step.source->text()) : std::u16string{}, disk});
        return result;
    } catch (...) {
        return failed(io_reason::out_of_memory);
    }
}

save_step_result save_disk_model::operate(const save_tiles::save_step& step, std::span<const std::byte> bytes,
                                          save_disk_fault::effect fault) {
    using effect = save_disk_fault::effect;
    if (fault == effect::disk_full)
        return failed(io_reason::disk_full);
    if (fault == effect::sharing_violation)
        return failed(io_reason::sharing_violation);
    if (fault == effect::unknown_unapplied)
        return {rename_effect::unknown, fault_error(io_reason::io)};
    if (fault == effect::no_flush || fault == effect::reuse_stage)
        return {};
    auto& names = visible_names(disk, step.folder);
    const auto source = step.source ? step.source->text() : std::u16string_view{};
    const auto found = names.find(source);
    switch (step.kind) {
    case save_file_step::create_directory:
        disk.visible_regions = true;
        break;
    case save_file_step::create_file:
        if (found != names.end())
            return failed(io_reason::already_exists);
        disk.pending_names.push_back({step.folder, {}, std::u16string(source), disk.payloads.size()});
        open_ = names.emplace(source, disk.payloads.size()).first->second;
        disk.payloads.emplace_back();
        break;
    case save_file_step::write:
        if (found == names.end() || open_ != found->second)
            return failed(io_reason::invalid_state);
        disk.payloads[*open_].cached.assign(bytes.begin(), bytes.end());
        disk.payloads[*open_].dirty = true;
        break;
    case save_file_step::flush_file: {
        if (found == names.end())
            return failed(io_reason::file_missing);
        auto& content = disk.payloads[found->second];
        if (fault == effect::failed_writeback) {
            content.dirty = false;
            return failed(io_reason::io);
        }
        if (content.dirty)
            content.durable = content.cached;
        content.dirty = false;
        break;
    }
    case save_file_step::seal_file:
        if (found == names.end() || open_ != found->second)
            return failed(io_reason::invalid_state);
        sealed_ = std::exchange(open_, std::nullopt);
        break;
    case save_file_step::abandon_file:
        open_.reset();
        sealed_.reset();
        break;
    case save_file_step::flush_directory:
        if (step.folder == folder_part::created_parents)
            disk.durable_parents = disk.visible_parents;
        else if (step.folder == folder_part::root) {
            disk.durable_root = disk.visible_root;
            disk.durable_regions = disk.visible_regions;
        } else {
            disk.durable_region_names = disk.visible_region_names;
        }
        std::erase_if(disk.pending_names, [&](const auto& edit) { return edit.part == step.folder; });
        break;
    case save_file_step::replace_manifest:
    case save_file_step::replace_stage:
    case save_file_step::promote_region: {
        if (found == names.end())
            return failed(io_reason::file_missing);
        const auto selected = found->second;
        if (step.kind != save_file_step::promote_region && std::exchange(sealed_, std::nullopt) != selected)
            return failed(io_reason::invalid_state);
        disk.pending_names.push_back(
            {step.folder, std::u16string(source), std::u16string(step.destination->text()), selected});
        names.erase(found);
        names.insert_or_assign(std::u16string(step.destination->text()), selected);
        if (fault == effect::after_rename)
            return {rename_effect::replaced, fault_error(io_reason::io)};
        if (fault == effect::unknown_applied)
            return {rename_effect::unknown, fault_error(io_reason::io)};
        return {rename_effect::replaced, {}};
    }
    case save_file_step::remove:
        if (found != names.end()) {
            disk.pending_names.push_back({step.folder, std::u16string(source), {}, found->second});
            names.erase(found);
        }
        break;
    }
    return {};
}

save_files::result<save_files::file_bytes> save_disk_model::read(folder_part part, const save_files::entry_name& name,
                                                                 save_files::read_limit limit) noexcept {
    try {
        if (trace_)
            reads.emplace_back(part, name.text());
        if (!accessible(disk, part))
            return fault_error(io_reason::directory_missing);
        const auto& names = visible_names(disk, part);
        const auto found = names.find(name.text());
        if (found == names.end())
            return fault_error(io_reason::file_missing);
        if (disk.unreadable_inodes.contains(found->second))
            return fault_error(io_reason::access_denied);
        const auto& bytes = disk.payloads[found->second].cached;
        if (bytes.size() > limit.max_bytes)
            return save_files::error{io_reason::limit_exceeded, save_files::operation::measure, 0, limit.max_bytes,
                                     bytes.size()};
        return save_files::file_bytes{bytes};
    } catch (...) {
        return fault_error(io_reason::out_of_memory);
    }
}

save_files::outcome
save_disk_model::visit(folder_part part,
                       const std::function<bool(std::u16string_view, save_files::entry_kind)>& entry) noexcept {
    try {
        if (part == folder_part::root && fault_.deny_root_listing)
            return fault_error(io_reason::access_denied, save_files::operation::list);
        if (!accessible(disk, part))
            return fault_error(io_reason::directory_missing);
        if (part == folder_part::root && disk.visible_regions && !entry(u"regions", save_files::entry_kind::folder))
            return {};
        for (const auto& [name, inode] : visible_names(disk, part))
            if (!entry(name, save_files::entry_kind::file))
                break;
        return {};
    } catch (...) {
        return fault_error(io_reason::out_of_memory);
    }
}

} // namespace khaoz::test
