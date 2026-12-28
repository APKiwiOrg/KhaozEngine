#include "folder_write_state.hpp"

#include <random>
#include <utility>

namespace khaoz::worlddata::files {

std::string scratch_suffix() {
    std::random_device random;
    constexpr std::string_view digits = "0123456789abcdef";
    std::string suffix(32, '0');
    for (std::size_t index = 0; index < suffix.size(); index += 8) {
        const auto word = static_cast<std::uint32_t>(random());
        for (unsigned digit = 0; digit < 8; ++digit)
            suffix[index + digit] = digits[(word >> (digit * 4U)) & 0xfU];
    }
    return '.' + suffix + ".tmp";
}

namespace {

constexpr std::string_view regions_name = "regions";
constexpr std::string_view lock_name = ".tileworld-save.lock";

outcome require_kind(const opened_file& parent, const std::filesystem::path& name, node_kind expected, operation step,
                     bool allow_missing = false) {
    const auto inspected = inspect_child(parent, name);
    if (const auto* failure = std::get_if<error>(&inspected)) {
        if (allow_missing && failure->reason == io_reason::file_missing)
            return {};
        return *failure;
    }
    const auto kind = std::get<node_kind>(inspected);
    if (kind == expected)
        return {};
    if (kind == node_kind::link)
        return path_error(step);
    if (expected == node_kind::directory)
        return path_error(step, io_reason::directory_missing);
    return path_error(step, kind == node_kind::directory ? io_reason::access_denied : io_reason::not_regular);
}

rename_result unchanged(error failure) noexcept { return {rename_effect::unchanged, failure}; }

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The names follow the operating system's rename order.
rename_result replace_regular(const opened_file& parent, const std::filesystem::path& source,
                              const std::filesystem::path& destination, folder_identity source_identity) {
    const auto target = child_identity(parent, destination);
    if (const auto* failure = std::get_if<error>(&target)) {
        if (failure->reason != io_reason::file_missing)
            return unchanged(*failure);
    } else if (std::get<folder_identity>(target) == source_identity) {
        return {rename_effect::unchanged, {}};
    }
    return replace_child(parent, source, destination);
}

} // namespace

struct locked_folder::state {
    std::filesystem::path path;
    std::shared_ptr<const folder_identity> identity;
    lease_file lease;

    result<opened_file> open_part(folder_part part) const;
};

result<opened_file> locked_folder::state::open_part(folder_part part) const {
    if (part != folder_part::root && part != folder_part::regions)
        return path_error(operation::open_folder, io_reason::invalid_state);
    auto opened = open_directory(path);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& root = std::get<opened_file>(opened);
    const auto found = identify_directory(root);
    if (const auto* failure = std::get_if<error>(&found))
        return *failure;
    if (std::get<folder_identity>(found) != *identity)
        return path_error(operation::open_folder);
    if (part == folder_part::root)
        return opened;
    const std::filesystem::path component(regions_name);
    const auto admitted = require_kind(root, component, node_kind::directory, operation::open_folder);
    if (const auto* failure = std::get_if<error>(&admitted)) {
        auto problem = *failure;
        if (problem.reason == io_reason::file_missing)
            problem.reason = io_reason::directory_missing;
        return problem;
    }
    return open_child_directory(root, component);
}

locked_folder::locked_folder(std::unique_ptr<state> storage) noexcept : state_(std::move(storage)) {}
locked_folder::locked_folder(locked_folder&&) noexcept = default;
locked_folder& locked_folder::operator=(locked_folder&&) noexcept = default;
locked_folder::~locked_folder() = default;

result<locked_folder> locked_folder::acquire(const std::filesystem::path& caller_path, bool create) {
    try {
        if (caller_path.empty())
            return path_error(operation::open_folder, io_reason::directory_missing);
        auto path = absolute_path(caller_path);
        if (path.native().find(std::filesystem::path::value_type{}) != std::filesystem::path::string_type::npos)
            return path_error(operation::open_folder);
        auto opened = open_directory(path);
        if (const auto* failure = std::get_if<error>(&opened);
            failure && create && failure->reason == io_reason::directory_missing) {
            const auto created = create_lock_directory(path);
            opened = open_directory(path);
            if (const auto* creation_error = std::get_if<error>(&created);
                creation_error && std::holds_alternative<error>(opened))
                return *creation_error;
        }
        if (const auto* failure = std::get_if<error>(&opened))
            return *failure;
        const auto& root = std::get<opened_file>(opened);
        auto identity = identify_directory(root);
        if (const auto* failure = std::get_if<error>(&identity))
            return *failure;
        const std::filesystem::path name(lock_name);
        const auto admitted = require_kind(root, name, node_kind::regular, operation::lock, true);
        if (const auto* failure = std::get_if<error>(&admitted))
            return *failure;
        auto lease = acquire_lease(root, name);
        if (const auto* failure = std::get_if<error>(&lease))
            return *failure;
        auto shared_identity = std::make_shared<const folder_identity>(std::get<folder_identity>(identity));
        return locked_folder(std::make_unique<state>(
            state{std::move(path), std::move(shared_identity), std::get<lease_file>(std::move(lease))}));
    } catch (const std::bad_alloc&) {
        return path_error(operation::lock, io_reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error& failure) {
        return system_failure(operation::open_folder, static_cast<std::uint32_t>(failure.code().value()));
    }
}

bool locked_folder::exclusive() const noexcept { return state_ && state_->lease.exclusive; }

folder_identity locked_folder::identity() const noexcept { return state_ ? *state_->identity : folder_identity{}; }

durability locked_folder::guarantee() const noexcept { return platform_durability(); }

outcome locked_folder::ensure_regions() {
    if (!state_)
        return path_error(operation::create_folder, io_reason::invalid_state);
    auto opened = state_->open_part(folder_part::root);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& root = std::get<opened_file>(opened);
    const std::filesystem::path component(regions_name);
    const auto created = create_subdirectory(root, component);
    if (const auto* failure = std::get_if<error>(&created); failure && failure->reason == io_reason::already_exists)
        return require_kind(root, component, node_kind::directory, operation::create_folder);
    return created;
}

result<fresh_file> locked_folder::create_fresh(folder_part part, const entry_name& name, identity_reader identify) {
    try {
        if (!state_)
            return path_error(operation::create_file, io_reason::invalid_state);
        if (!valid_name(name.text()))
            return path_error(operation::create_file);
        auto opened = state_->open_part(part);
        if (const auto* failure = std::get_if<error>(&opened))
            return *failure;
        auto storage = std::make_unique<fresh_file::state>();
        storage->sealed = std::make_unique<sealed_file::state>(
            sealed_file::state{state_->identity, part, std::filesystem::path(name.text()), {}});
        const auto& parent = std::get<opened_file>(opened);
        auto file = create_exclusive(parent, storage->sealed->name);
        if (const auto* failure = std::get_if<error>(&file))
            return *failure;
        storage->handle = std::get<opened_file>(std::move(file));
        const auto identity = (identify ? identify : identify_directory)(storage->handle);
        if (const auto* failure = std::get_if<error>(&identity)) {
            static_cast<void>(finish_payload(storage->handle));
            try {
                static_cast<void>(remove_child(parent, storage->sealed->name));
            } catch (...) {
                return *failure;
            }
            return *failure;
        }
        storage->sealed->identity = std::get<folder_identity>(identity);
        return fresh_file(std::move(storage));
    } catch (const std::bad_alloc&) {
        return path_error(operation::create_file, io_reason::out_of_memory);
    } catch (const std::filesystem::filesystem_error& failure) {
        return system_failure(operation::create_file, static_cast<std::uint32_t>(failure.code().value()));
    }
}

outcome locked_folder::flush_existing(folder_part part, const entry_name& name, durability guarantee) {
    if (!state_)
        return path_error(operation::flush_file, io_reason::invalid_state);
    if (!valid_name(name.text()))
        return path_error(operation::flush_file);
    auto opened = state_->open_part(part);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& parent = std::get<opened_file>(opened);
    const std::filesystem::path component(name.text());
    const auto admitted = require_kind(parent, component, node_kind::regular, operation::flush_file);
    if (const auto* failure = std::get_if<error>(&admitted))
        return *failure;
    auto file = open_flushable(parent, component);
    if (const auto* failure = std::get_if<error>(&file))
        return *failure;
    auto& payload = std::get<opened_file>(file);
    const auto flushed = flush_payload(payload, guarantee);
    if (const auto* failure = std::get_if<error>(&flushed))
        return *failure;
    return finish_payload(payload);
}

outcome locked_folder::flush_directory(folder_part part, durability guarantee) {
    if (!state_)
        return path_error(operation::flush_folder, io_reason::invalid_state);
    auto opened = state_->open_part(part == folder_part::created_parents ? folder_part::root : part);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& folder = std::get<opened_file>(opened);
    if (part != folder_part::created_parents)
        return flush_folder(folder, guarantee);
    return flush_created_parents(folder, state_->path, state_->identity->volume, guarantee);
}

rename_result locked_folder::replace(sealed_file& file, const entry_name& destination) {
    if (!state_ || !file.state_ || file.state_->owner.lock() != state_->identity)
        return unchanged(path_error(operation::rename, io_reason::invalid_state));
    if (!valid_name(destination.text()))
        return unchanged(path_error(operation::rename));
    auto opened = state_->open_part(file.state_->part);
    if (const auto* failure = std::get_if<error>(&opened))
        return unchanged(*failure);
    const auto& parent = std::get<opened_file>(opened);
    const auto source = child_identity(parent, file.state_->name);
    if (const auto* failure = std::get_if<error>(&source))
        return unchanged(*failure);
    if (std::get<folder_identity>(source) != file.state_->identity)
        return unchanged(path_error(operation::rename, io_reason::invalid_state));
    const auto answer =
        replace_regular(parent, file.state_->name, std::filesystem::path(destination.text()), file.state_->identity);
    if (answer.effect != rename_effect::unchanged)
        file.state_.reset();
    return answer;
}

rename_result locked_folder::promote_region(const entry_name& staged, const entry_name& normal) {
    if (!state_)
        return unchanged(path_error(operation::rename, io_reason::invalid_state));
    if (!valid_name(staged.text()) || !valid_name(normal.text()))
        return unchanged(path_error(operation::rename));
    auto opened = state_->open_part(folder_part::regions);
    if (const auto* failure = std::get_if<error>(&opened))
        return unchanged(*failure);
    const auto& parent = std::get<opened_file>(opened);
    const std::filesystem::path source(staged.text());
    const std::filesystem::path target(normal.text());
    const auto source_identity = child_identity(parent, source);
    if (const auto* failure = std::get_if<error>(&source_identity))
        return unchanged(*failure);
    return replace_regular(parent, source, target, std::get<folder_identity>(source_identity));
}

outcome locked_folder::remove_regular(folder_part part, const entry_name& name) {
    if (!state_)
        return path_error(operation::remove, io_reason::invalid_state);
    if (!valid_name(name.text()))
        return path_error(operation::remove);
    auto opened = state_->open_part(part);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& parent = std::get<opened_file>(opened);
    const std::filesystem::path component(name.text());
    const auto admitted = require_kind(parent, component, node_kind::regular, operation::remove);
    if (const auto* failure = std::get_if<error>(&admitted))
        return *failure;
    return remove_child(parent, component);
}

result<file_bytes> locked_folder::read(folder_part part, const entry_name& name, read_limit limit) const {
    if (!state_)
        return path_error(operation::open_file, io_reason::invalid_state);
    if (!valid_name(name.text()))
        return path_error(operation::open_file);
    auto opened = state_->open_part(part);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    auto& parent = std::get<opened_file>(opened);
    const std::filesystem::path component(name.text());
    const auto admitted = require_kind(parent, component, node_kind::regular, operation::open_file);
    if (const auto* failure = std::get_if<error>(&admitted))
        return *failure;
    auto file = open_child_payload(parent, component);
    if (const auto* failure = std::get_if<error>(&file))
        return *failure;
    return read_payload(std::get<opened_file>(file), limit);
}

outcome locked_folder::visit(folder_part part,
                             const std::function<bool(std::u16string_view, entry_kind)>& entry) const {
    if (!state_)
        return path_error(operation::list, io_reason::invalid_state);
    auto opened = state_->open_part(part);
    if (const auto* failure = std::get_if<error>(&opened))
        return *failure;
    return visit_children(std::get<opened_file>(opened), entry);
}

} // namespace khaoz::worlddata::files
