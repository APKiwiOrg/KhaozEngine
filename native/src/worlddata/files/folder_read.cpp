#include "folder_walk.hpp"

#include <utility>

namespace khaoz::worlddata::files {

struct read_folder::state {
    std::filesystem::path spelling;
    folder_identity identity;
};

read_folder::read_folder(std::unique_ptr<state> storage) noexcept : state_(std::move(storage)) {}
read_folder::read_folder(read_folder&&) noexcept = default;
read_folder& read_folder::operator=(read_folder&&) noexcept = default;
read_folder::~read_folder() = default;

result<read_folder> read_folder::open(const std::filesystem::path& caller_path) {
    try {
        if (caller_path.empty())
            return path_error(operation::open_folder, io_reason::directory_missing);
        const auto path = absolute_path(caller_path);
        auto opened = folder_walk::open(path);
        if (const auto* failure = std::get_if<error>(&opened))
            return *failure;
        return read_folder(std::make_unique<state>(state{path, std::get<folder_walk>(opened).identity()}));
    } catch (const std::bad_alloc&) {
        return path_error(operation::open_folder, io_reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error& failure) {
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(failure.code().value()));
    }
}

folder_identity read_folder::identity() const noexcept { return state_ ? state_->identity : folder_identity{}; }

result<file_bytes> read_folder::read(std::span<const entry_name> relative, read_limit limit) const {
    try {
        if (!state_ || relative.empty())
            return path_error(operation::open_file);
        path_components components;
        for (const auto& name : relative) {
            if (!valid_name(name.text()))
                return path_error(operation::open_file);
            components.emplace_back(name.text());
        }
        auto opened = folder_walk::open(state_->spelling);
        if (const auto* failure = std::get_if<error>(&opened))
            return *failure;
        auto& walk = std::get<folder_walk>(opened);
        auto found = walk.follow(std::move(components));
        if (const auto* failure = std::get_if<error>(&found))
            return *failure;
        const auto& entry = std::get<walked_entry>(found);
        if (entry.kind == node_kind::directory)
            return path_error(operation::open_file, io_reason::access_denied);
        if (entry.kind != node_kind::regular)
            return path_error(operation::open_file, io_reason::not_regular);
        auto payload = open_child_payload(walk.parent(), entry.name);
        if (const auto* failure = std::get_if<error>(&payload))
            return *failure;
        return read_payload(std::get<opened_file>(payload), limit);
    } catch (const std::bad_alloc&) {
        return path_error(operation::open_file, io_reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error& failure) {
        return system_failure(operation::open_file, static_cast<std::uint32_t>(failure.code().value()));
    }
}

namespace {

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): Argument order follows the content resolution interface.
result<std::filesystem::path> resolve_content(const std::filesystem::path& root, const std::filesystem::path& directory,
                                              std::u16string_view reference) {
    auto relative = content_components(reference);
    if (const auto* failure = std::get_if<error>(&relative))
        return *failure;
    auto opened = folder_walk::open(root);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& walk = std::get<folder_walk>(opened);
    const auto base = walk.enter_caller_directory(directory);
    if (const auto* failure = std::get_if<error>(&base))
        return *failure;
    auto found = walk.follow(std::get<path_components>(std::move(relative)));
    if (const auto* failure = std::get_if<error>(&found))
        return *failure;
    return walk.resolved_path(std::get<walked_entry>(found));
}

} // namespace

result<std::filesystem::path> resolve_content_path(const std::filesystem::path& root,
                                                   const std::filesystem::path& directory,
                                                   std::u16string_view reference) {
    try {
        auto resolved = resolve_content(root, directory, reference);
        // The caller gets UTF-16, which cannot spell every POSIX name.
        if (const auto* path = std::get_if<std::filesystem::path>(&resolved))
            static_cast<void>(path->u16string());
        if (auto* failure = std::get_if<error>(&resolved)) {
            switch (failure->reason) {
            case io_reason::file_missing:
            case io_reason::directory_missing:
            case io_reason::access_denied:
            case io_reason::out_of_memory:
                break;
            default:
                failure->reason = io_reason::unsafe_path;
                break;
            }
        }
        return resolved;
    } catch (const std::bad_alloc&) {
        return path_error(operation::open_file, io_reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error& failure) {
        return error{
            io_reason::unsafe_path, operation::open_file, static_cast<std::uint32_t>(failure.code().value()), {}, {}};
    }
}

} // namespace khaoz::worlddata::files
