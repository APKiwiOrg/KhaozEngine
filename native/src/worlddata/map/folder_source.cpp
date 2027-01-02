#include "folder_source.hpp"

#include "folder_refusal.hpp"
#include "root_surfaces.hpp"

#include "../files/folder_os.hpp"

#include <algorithm>
#include <array>
#include <new>
#include <string>
#include <system_error>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

using files::io_reason;

folder_fault fault_of(io_reason reason) noexcept {
    switch (reason) {
    case io_reason::file_missing:
    case io_reason::directory_missing:
        return folder_fault::missing;
    case io_reason::limit_exceeded:
        return folder_fault::over_limit;
    case io_reason::read_changed:
        return folder_fault::wrong_length;
    case io_reason::unsafe_path:
    case io_reason::not_regular:
        return folder_fault::not_a_plain_file;
    case io_reason::out_of_memory:
        return folder_fault::out_of_memory;
    default:
        return folder_fault::unreadable;
    }
}

/// Opens one plain file below a folder. A link in the place of the file or of its folder is refused, wherever it leads.
files::result<files::opened_file> open_plain(const files::opened_file& folder, const std::filesystem::path& name) {
    const auto parent = name.parent_path();
    const auto wanted = parent.empty() ? files::node_kind::regular : files::node_kind::directory;
    const auto& first = parent.empty() ? name : parent;
    const auto kind = files::inspect_child(folder, first);
    if (const auto* failure = std::get_if<files::error>(&kind))
        return *failure;
    if (std::get<files::node_kind>(kind) != wanted)
        return files::path_error(files::operation::open_file, io_reason::not_regular);
    if (parent.empty())
        return files::open_child_payload(folder, name);
    const auto child = files::open_child_directory(folder, parent);
    if (const auto* failure = std::get_if<files::error>(&child))
        return *failure;
    return open_plain(std::get<files::opened_file>(child), name.filename());
}

/// Charges the length of an open file and then reads it.
files::result<files::file_bytes> read_charged(const files::opened_file& file, std::uint64_t limit,
                                              folder_budget& budget) {
    auto measured = files::read_payload(file, {0});
    const auto* longer = std::get_if<files::error>(&measured);
    if (longer == nullptr || longer->reason != io_reason::limit_exceeded || !longer->actual || *longer->actual > limit)
        return measured;
    if (!budget.charge(*longer->actual))
        throw budget_exceeded{};
    return files::read_payload(file, {*longer->actual});
}

/// Whether the disk spells the name of a file and of its folder as the format does. A system that does not tell capital
/// letters apart opens another spelling too, and the same map would then be damaged on every other system.
bool spelled_exactly(const std::filesystem::path& root, const std::filesystem::path& name) {
    std::error_code failure;
    const auto real = std::filesystem::canonical(root / name, failure);
    if (ran_out_of_memory(failure))
        throw std::bad_alloc();
    if (failure)
        return true;
    return real.filename() == name.filename() &&
           (!name.has_parent_path() || real.parent_path().filename() == name.parent_path());
}

} // namespace

folder_answer<folder_source> folder_source::open(std::string_view directory) noexcept {
    const folder_file start{folder_kind::world};
    return folder_guarded(start, [&]() -> folder_answer<folder_source> {
        const std::u8string path(directory.begin(), directory.end());
        auto root = files::absolute_path(std::filesystem::path(path));
        const auto opened = files::open_directory(root);
        if (const auto* failure = std::get_if<files::error>(&opened))
            return folder_failure{fault_of(failure->reason), start};
        return folder_source(std::move(root));
    });
}

folder_answer<folder_bytes> folder_source::read_path(const folder_file& file, std::string_view path,
                                                     std::uint64_t limit, folder_budget* unmeasured) const {
    const std::filesystem::path name(path);
    auto read = [&]() -> files::result<files::file_bytes> {
        const auto folder = files::open_directory(root_);
        if (const auto* failure = std::get_if<files::error>(&folder))
            return *failure;
        const auto opened = open_plain(std::get<files::opened_file>(folder), name);
        if (const auto* failure = std::get_if<files::error>(&opened))
            return *failure;
        const auto& plain = std::get<files::opened_file>(opened);
        if (unmeasured != nullptr)
            return read_charged(plain, limit, *unmeasured);
        return files::read_payload(plain, {limit});
    }();
    folder_failure answer{folder_fault::missing, file};
    if (const auto* failure = std::get_if<files::error>(&read)) {
        answer.fault = fault_of(failure->reason);
        // No caller may take this for something about the file.
        if (answer.fault == folder_fault::out_of_memory)
            throw std::bad_alloc();
        answer.found_bytes = failure->actual;
        return answer;
    }
    counts_->files.fetch_add(1, std::memory_order_relaxed);
    counts_->bytes.fetch_add(std::get<files::file_bytes>(read).bytes.size(), std::memory_order_relaxed);
    if (!spelled_exactly(root_, name))
        return answer;
    return folder_bytes{std::get<files::file_bytes>(std::move(read)).bytes};
}

folder_answer<folder_bytes> folder_source::start(folder_budget& budget) const noexcept {
    const folder_file file{folder_kind::world};
    return folder_guarded(file, [&]() -> folder_answer<folder_bytes> {
        const auto most = folder_limit(file.kind);
        budget_scope charged(budget);
        auto found = read_path(file, "world.jsonl", std::min(most, budget.left()), &budget);
        if (const auto* content = std::get_if<folder_bytes>(&found)) {
            charged.keep(content->bytes.capacity());
            return found;
        }
        auto& failure = std::get<folder_failure>(found);
        if (failure.fault == folder_fault::over_limit && failure.found_bytes <= most)
            failure.fault = folder_fault::over_budget;
        if (failure.fault != folder_fault::missing)
            return found;
        // The settings tell a map without its start page from a folder that holds no map. Their length is enough.
        const auto settings = read_path(file, "map.json", 0);
        const auto* gone = std::get_if<folder_failure>(&settings);
        if (gone == nullptr || gone->fault != folder_fault::missing)
            failure.fault = folder_fault::rebuild_needed;
        return found;
    });
}

folder_answer<folder_bytes> folder_source::read(const folder_file& file, const file_ref& expected,
                                                folder_budget& budget) const noexcept {
    return folder_guarded(file, [&]() -> folder_answer<folder_bytes> {
        folder_failure answer{folder_fault::missing, file, expected};
        const auto path = folder_path(file);
        if (!path) {
            answer.fault = folder_fault::out_of_range;
            return answer;
        }
        if (expected.bytes == 0 || expected.bytes > folder_limit(file.kind)) {
            answer.fault = folder_fault::over_limit;
            return answer;
        }
        budget_scope charged(budget);
        if (!budget.charge(expected.bytes)) {
            answer.fault = folder_fault::over_budget;
            return answer;
        }
        const auto staged = *path + "." + hex_text(expected.sha256) + ".new";
        // The last try catches a save that renamed the file between the first two.
        const std::array<std::string_view, 3> tries{*path, staged, *path};
        for (std::size_t at = 0; at < tries.size(); ++at) {
            auto found = read_path(file, tries[at], expected.bytes);
            if (const auto* failure = std::get_if<folder_failure>(&found)) {
                if (failure->fault == folder_fault::missing)
                    continue;
                // The page has said how long the file is, so a longer one is another file.
                answer.fault = failure->fault == folder_fault::over_limit ? folder_fault::wrong_length : failure->fault;
                answer.found_bytes = failure->found_bytes;
                answer.found_sha256.reset();
                if (answer.fault != folder_fault::wrong_length)
                    return answer;
                continue;
            }
            auto& content = std::get<folder_bytes>(found);
            answer.found_bytes = content.bytes.size();
            answer.found_sha256.reset();
            if (content.bytes.size() != expected.bytes) {
                answer.fault = folder_fault::wrong_length;
                continue;
            }
            const auto hash = sha256(content.bytes);
            if (hash == expected.sha256) {
                content.staged = at == 1;
                counts_->staged.fetch_add(at == 1 ? 1U : 0U, std::memory_order_relaxed);
                charged.keep(expected.bytes);
                return std::move(content);
            }
            answer.fault = folder_fault::wrong_hash;
            answer.found_sha256 = hash;
        }
        return answer;
    });
}

folder_answer<bool> folder_source::start_changed(const file_ref& opened, folder_budget& budget) const noexcept {
    const folder_file file{folder_kind::world};
    return folder_guarded(file, [&]() -> folder_answer<bool> {
        const budget_scope charged(budget);
        if (!budget.charge(opened.bytes))
            throw budget_exceeded{};
        const auto now = read_path(file, "world.jsonl", opened.bytes);
        if (const auto* failure = std::get_if<folder_failure>(&now))
            return failure->fault == folder_fault::over_limit || failure->fault == folder_fault::missing;
        const auto& bytes = std::get<folder_bytes>(now).bytes;
        return bytes.size() != opened.bytes || sha256(bytes) != opened.sha256;
    });
}

} // namespace khaoz::worlddata::map
