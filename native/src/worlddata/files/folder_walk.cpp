#include "folder_walk.hpp"

#include <iterator>
#include <utility>

namespace khaoz::worlddata::files {
namespace {

constexpr std::size_t max_links = 40;
// Each folder below the start keeps a system handle open for the length of the walk.
constexpr std::size_t max_folders = 64;

std::filesystem::path trim_separator(std::filesystem::path path) {
    while (path.has_relative_path() && !path.has_filename())
        path = path.parent_path();
    return path;
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The first path is the prefix to strip from the second.
std::optional<path_components> suffix_under(const std::filesystem::path& prefix, const std::filesystem::path& path) {
    auto component = path.begin();
    for (const auto& expected : prefix) {
        if (component == path.end() || !same_path_component(*component, expected))
            return {};
        ++component;
    }
    return path_components(component, path.end());
}

struct prefix_match {
    std::filesystem::path trusted_prefix;
    std::filesystem::path::iterator rest;
};

bool ordinary_component(const std::filesystem::path& part) { return !part.empty() && part != "." && part != ".."; }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Only trusted ancestors can be opened for the comparison.
prefix_match match_trusted_prefix(const std::filesystem::path& trusted, const std::filesystem::path& target) {
    const auto anchor = path_anchor(trusted);
    const auto candidate_anchor = path_anchor(target);
    if (anchor.empty() || !suffix_under(anchor, candidate_anchor) || !suffix_under(candidate_anchor, anchor))
        return {{}, target.begin()};
    auto expected = trusted.begin();
    auto candidate = target.begin();
    for (auto part = anchor.begin(); part != anchor.end(); ++part) {
        ++expected;
        ++candidate;
    }
    auto matched = anchor;
    for (; expected != trusted.end() && candidate != target.end(); ++expected, ++candidate) {
        if (!same_path_component(*expected, *candidate)) {
            if (!ordinary_component(*expected) || !ordinary_component(*candidate))
                break;
            auto opened = open_directory(matched);
            const auto* ancestor = std::get_if<opened_file>(&opened);
            if (!ancestor || !same_directory_entry(*ancestor, *expected, *candidate))
                break;
        }
        matched /= *expected;
    }
    return {std::move(matched), candidate};
}

error missing_component(error failure, bool final, bool dangling_leaf) noexcept {
    if (failure.reason == io_reason::file_missing && !final && !dangling_leaf)
        failure.reason = io_reason::directory_missing;
    return failure;
}

} // namespace

folder_walk::folder_walk(std::filesystem::path spelling, folder_identity identity, opened_file&& root)
    : spelling_(std::move(spelling)), identity_(identity) {
    parents_.push_back({std::move(root), {}});
}

result<folder_walk> folder_walk::open(const std::filesystem::path& path) {
    if (path.empty())
        return path_error(operation::open_folder, io_reason::directory_missing);
    auto spelling = trim_separator(absolute_path(path).make_preferred());
    auto root = open_directory(spelling);
    if (const auto* failure = std::get_if<error>(&root))
        return *failure;
    auto& handle = std::get<opened_file>(root);
    auto identity = identify_directory(handle);
    if (const auto* failure = std::get_if<error>(&identity))
        return *failure;
    return folder_walk(std::move(spelling), std::get<folder_identity>(identity), std::move(handle));
}

outcome folder_walk::enter_caller_directory(const std::filesystem::path& directory) {
    if (directory.empty())
        return path_error(operation::open_folder);
    const auto spelling = absolute_path(directory);
    auto opened = open_directory(spelling);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto handle = std::get<opened_file>(std::move(opened));
    const auto base_identity = identify_directory(handle);
    if (const auto* failure = std::get_if<error>(&base_identity))
        return *failure;
    if (std::get<folder_identity>(base_identity) == identity_)
        return {};
    auto physical = real_directory(handle, spelling);
    if (const auto* failure = std::get_if<error>(&physical))
        return *failure;
    auto path = trim_separator(std::get<std::filesystem::path>(std::move(physical)));
    std::vector<held_directory> below_root;
    for (;;) {
        const auto observed = identify_directory(handle);
        if (const auto* failure = std::get_if<error>(&observed))
            return *failure;
        if (std::get<folder_identity>(observed) == identity_)
            break;
        if (!path.has_relative_path())
            return path_error(operation::open_folder);
        auto ancestor = open_parent_directory(handle, path);
        if (const auto* failure = std::get_if<error>(&ancestor))
            return *failure;
        below_root.push_back({std::move(handle), path.filename()});
        handle = std::get<opened_file>(std::move(ancestor));
        path = path.parent_path();
    }
    parents_.insert(parents_.end(), std::make_move_iterator(below_root.rbegin()),
                    std::make_move_iterator(below_root.rend()));
    start_depth_ = parents_.size();
    return {};
}

outcome folder_walk::find_real_root() {
    if (!real_root_.empty())
        return {};
    auto found = real_directory(parents_.front().handle, spelling_);
    if (const auto* failure = std::get_if<error>(&found))
        return *failure;
    real_root_ = trim_separator(std::get<std::filesystem::path>(std::move(found)).make_preferred());
    return {};
}

result<path_components> folder_walk::beneath_root(const std::filesystem::path& absolute) {
    const auto check_prefix = [&](const std::filesystem::path& prefix) -> result<path_components> {
        const auto match = match_trusted_prefix(prefix, absolute);
        if (match.trusted_prefix != prefix)
            return path_error(operation::open_file);
        auto opened = open_directory(prefix);
        if (const auto* failure = std::get_if<error>(&opened))
            return *failure;
        auto verified = identify_directory(std::get<opened_file>(opened));
        if (const auto* failure = std::get_if<error>(&verified))
            return *failure;
        if (std::get<folder_identity>(verified) != identity_)
            return path_error(operation::open_file);
        return path_components(match.rest, absolute.end());
    };
    auto direct = check_prefix(spelling_);
    if (std::holds_alternative<path_components>(direct))
        return direct;
    const auto found = find_real_root();
    if (const auto* failure = std::get_if<error>(&found))
        return *failure;
    auto canonical = check_prefix(real_root_);
    if (std::holds_alternative<path_components>(canonical))
        return canonical;

    const auto common = match_trusted_prefix(spelling_, absolute);
    const auto& ancestor = common.trusted_prefix;
    if (ancestor.empty() || common.rest == absolute.end())
        return path_error(operation::open_file);
    auto opened = open_directory(ancestor);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto real_ancestor = real_directory(std::get<opened_file>(opened), ancestor);
    if (const auto* failure = std::get_if<error>(&real_ancestor))
        return *failure;
    const auto tail = suffix_under(std::get<std::filesystem::path>(real_ancestor), real_root_);
    if (!tail)
        return path_error(operation::open_file);
    auto alternative = ancestor;
    for (const auto& part : *tail)
        alternative /= part;
    return check_prefix(alternative);
}

result<walked_entry> folder_walk::follow(path_components pending) {
    std::size_t link_count = 0;
    bool dangling_leaf = false;
    while (!pending.empty()) {
        auto name = std::move(pending.front());
        pending.pop_front();
        if (name.empty() || name == ".")
            continue;
        if (name == "..") {
            if (parents_.size() == 1)
                return path_error(operation::open_file);
            parents_.pop_back();
            continue;
        }
        auto inspected = inspect_child(parent(), name);
        if (const auto* failure = std::get_if<error>(&inspected))
            return missing_component(*failure, pending.empty(), dangling_leaf);
        const auto kind = std::get<node_kind>(inspected);
        if (kind == node_kind::link) {
            if (++link_count > max_links)
                return path_error(operation::open_file);
            dangling_leaf = dangling_leaf || pending.empty();
            auto linked = read_link(parent(), name);
            if (const auto* failure = std::get_if<error>(&linked))
                return *failure;
            const auto& target = std::get<std::filesystem::path>(linked);
            if (target.is_absolute()) {
                auto suffix = beneath_root(target);
                if (const auto* failure = std::get_if<error>(&suffix))
                    return *failure;
                auto& prefix = std::get<path_components>(suffix);
                pending.insert(pending.begin(), std::make_move_iterator(prefix.begin()),
                               std::make_move_iterator(prefix.end()));
                parents_.erase(parents_.begin() + 1, parents_.end());
            } else {
                if (target.has_root_path() || target.empty())
                    return path_error(operation::open_file);
                pending.insert(pending.begin(), target.begin(), target.end());
            }
            continue;
        }
        if (pending.empty())
            return walked_entry{kind, std::move(name)};
        if (kind != node_kind::directory)
            return path_error(operation::open_folder, io_reason::directory_missing);
        if (parents_.size() >= start_depth_ + max_folders)
            return path_error(operation::open_folder);
        auto directory = open_child_directory(parent(), name);
        if (const auto* failure = std::get_if<error>(&directory))
            return *failure;
        parents_.push_back({std::get<opened_file>(std::move(directory)), std::move(name)});
    }
    return walked_entry{node_kind::directory, {}};
}

result<std::filesystem::path> folder_walk::resolved_path(const walked_entry& entry) {
    if (entry.kind != node_kind::regular && entry.kind != node_kind::directory)
        return path_error(operation::open_file);
    const auto found = find_real_root();
    if (const auto* failure = std::get_if<error>(&found))
        return *failure;
    auto resolved = real_root_;
    for (const auto& directory : parents_)
        if (!directory.component.empty())
            resolved /= directory.component;
    if (!entry.name.empty())
        resolved /= entry.name;
    return resolved;
}

result<path_components> content_components(std::u16string_view reference) {
    if (reference.empty() || reference.front() == u'/' || reference.find(u'\\') != std::u16string_view::npos)
        return path_error(operation::open_file);
    path_components parts;
    while (!reference.empty()) {
        const auto until = reference.find(u'/');
        const auto part = reference.substr(0, until);
        if (!part.empty() && part != u"." && part != u"..") {
            if (!valid_name(part))
                return path_error(operation::open_file);
            parts.emplace_back(part);
        } else if (part == u".." || part == u".") {
            parts.emplace_back(part);
        }
        if (until == std::u16string_view::npos)
            break;
        reference.remove_prefix(until + 1);
        if (reference.empty())
            parts.emplace_back(".");
    }
    return parts;
}

} // namespace khaoz::worlddata::files
