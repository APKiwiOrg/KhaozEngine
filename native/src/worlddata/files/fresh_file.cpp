#include "folder_write_state.hpp"

#include <utility>

namespace khaoz::worlddata::files {

sealed_file::sealed_file(std::unique_ptr<state> storage) noexcept : state_(std::move(storage)) {}
sealed_file::sealed_file(sealed_file&&) noexcept = default;
sealed_file& sealed_file::operator=(sealed_file&&) noexcept = default;
sealed_file::~sealed_file() = default;

fresh_file::fresh_file(std::unique_ptr<state> storage) noexcept : state_(std::move(storage)) {}
fresh_file::fresh_file(fresh_file&&) noexcept = default;
fresh_file& fresh_file::operator=(fresh_file&&) noexcept = default;
fresh_file::~fresh_file() = default;

outcome fresh_file::write(std::span<const std::byte> bytes) {
    if (!state_ || state_->sealed->owner.expired())
        return path_error(operation::write, io_reason::invalid_state);
    state_->flushed = false;
    return write_payload(state_->handle, bytes);
}

outcome fresh_file::flush(durability guarantee) {
    if (!state_ || state_->sealed->owner.expired())
        return path_error(operation::flush_file, io_reason::invalid_state);
    auto answer = flush_payload(state_->handle, guarantee);
    state_->flushed = std::holds_alternative<std::monostate>(answer);
    return answer;
}

result<sealed_file> fresh_file::seal() && {
    if (!state_ || !state_->flushed || state_->sealed->owner.expired())
        return path_error(operation::close, io_reason::invalid_state);
    const auto closed = finish_payload(state_->handle);
    if (const auto* failure = std::get_if<error>(&closed)) {
        state_.reset();
        return *failure;
    }
    auto sealed = std::move(state_->sealed);
    state_.reset();
    return sealed_file(std::move(sealed));
}

} // namespace khaoz::worlddata::files
