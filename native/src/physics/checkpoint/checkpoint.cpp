#include "abi/abi_version.hpp"
#include "checkpoint_archive.hpp"
#include "checkpoint_build.hpp"
#include "common/fp_scope.hpp"
#include "physics/world/world.hpp"

#include <string_view>

namespace khaoz::physics {
namespace {

constexpr uint32_t magic = 0x50434a4b;
constexpr uint32_t schema = 10;
constexpr std::string_view build = KHAOZ_CHECKPOINT_BUILD " " __DATE__ " " __TIME__;
constexpr size_t header_size = 3 * sizeof(uint32_t) + build.size() + sizeof(uint64_t);

template <class Archive, class Desc> void descriptor(Archive& ar, Desc& desc) {
    ar(desc.gravity, desc.body_capacity, desc.pair_capacity, desc.contact_capacity, desc.scratch_capacity,
       desc.worker_mode);
}

} // namespace

khaoz_status World::read_checkpoint(uint8_t* dst, uint32_t cap, khaoz_counts& counts,
                                    khaoz_checkpoint_failure_reason& failure) const try {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (pending_.id != 0)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (!body_order_.matches(physics_.GetNumBodies()))
        return KHAOZ_ERROR_UNSUPPORTED;

    const fp::FpScope fp;
    CheckpointWriter payload;
    descriptor(payload, descriptor_);
    payload(identity_);
    save_topology(payload);
    CheckpointRecorder state;
    physics_.SaveState(state);
    payload.blob(state.bytes());
    save_tick(payload);
    if (payload.bytes().size() > UINT32_MAX - header_size)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;

    counts.required = uint32_t(header_size + payload.bytes().size());
    if (cap < counts.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    if (!dst)
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    CheckpointWriter header;
    header(magic, schema);
    for (const auto c : build)
        header(uint8_t(c));
    header(uint32_t(payload.bytes().size()), checkpoint_checksum(payload.bytes()));
    std::memcpy(dst, header.bytes().data(), header_size);
    std::memcpy(dst + header_size, payload.bytes().data(), payload.bytes().size());
    counts.written = counts.required;
    return KHAOZ_OK;
} catch (const CheckpointSaveFailure& error) {
    failure = KHAOZ_CHECKPOINT_SAVE_FAILED;
    return error.status;
} catch (...) {
    failure = KHAOZ_CHECKPOINT_SAVE_FAILED;
    throw;
}

khaoz_status World::restore_checkpoint(std::span<const uint8_t> bytes, khaoz_token& token,
                                       khaoz_checkpoint_failure_reason& failure) {
    const auto refuse = [&](khaoz_checkpoint_failure_reason reason, khaoz_status status) {
        failure = reason;
        return status;
    };
    if (bytes.size() < header_size)
        return refuse(KHAOZ_CHECKPOINT_TRUNCATED, KHAOZ_ERROR_INVALID_ARGUMENT);

    CheckpointReader header(bytes);
    uint32_t tag, version;
    header(tag, version);
    if (tag != magic)
        return refuse(KHAOZ_CHECKPOINT_CORRUPT, KHAOZ_ERROR_INVALID_ARGUMENT);
    if (version != schema)
        return refuse(KHAOZ_CHECKPOINT_WRONG_SCHEMA, KHAOZ_ERROR_UNSUPPORTED);
    if (!std::ranges::equal(header.take(build.size()), build))
        return refuse(KHAOZ_CHECKPOINT_WRONG_BUILD, KHAOZ_ERROR_UNSUPPORTED);

    uint32_t size;
    uint64_t hash;
    header(size, hash);
    const auto payload = bytes.subspan(header_size);
    if (payload.size() < size)
        return refuse(KHAOZ_CHECKPOINT_TRUNCATED, KHAOZ_ERROR_INVALID_ARGUMENT);
    if (payload.size() != size || checkpoint_checksum(payload) != hash)
        return refuse(KHAOZ_CHECKPOINT_CORRUPT, KHAOZ_ERROR_INVALID_ARGUMENT);

    const fp::FpScope fp;
    try {
        CheckpointReader reader(payload);
        khaoz_world_desc desc{sizeof(khaoz_world_desc), current_abi_version(), {}, 0, 0, 0, 0, 0};
        descriptor(reader, desc);
        uint32_t source;
        reader(source);
        if (source == 0 || source > Token::max_identity)
            throw InvalidCheckpoint{};
        std::shared_ptr<World> world;
        const auto status = construct(desc, world, source);
        if (status == KHAOZ_ERROR_INVALID_ARGUMENT)
            throw InvalidCheckpoint{};
        if (status != KHAOZ_OK)
            return status;

        world->checkpoint_source_ = source;
        std::vector<StaticCheckpointPose> statics;
        world->restore_topology(reader, statics);
        CheckpointRecorder state(reader.blob());
        if (!world->physics_.RestoreState(state) || !state.consumed() || !world->restored_spring_motors_match())
            throw InvalidCheckpoint{};
        for (const auto& expected : statics) {
            const JPH::BodyLockRead lock(world->physics_.GetBodyLockInterfaceNoLock(), expected.id);
            if (!lock.SucceededAndIsInBroadPhase() || lock.GetBody().GetRotation() != expected.rotation ||
                lock.GetBody().GetCenterOfMassPosition() != to_vec(expected.center) ||
                lock.GetBody().GetPosition() != to_vec(expected.body_position))
                throw InvalidCheckpoint{};
        }
        world->restore_tick(reader);
        if (!reader.empty())
            throw InvalidCheckpoint{};
        register_world(std::move(world), token);
        return KHAOZ_OK;
    } catch (const InvalidCheckpoint&) {
        return refuse(KHAOZ_CHECKPOINT_CORRUPT, KHAOZ_ERROR_INVALID_ARGUMENT);
    } catch (const BodyInstallRefusal& error) {
        if (error.status == KHAOZ_ERROR_OUT_OF_MEMORY)
            return error.status;
        return refuse(KHAOZ_CHECKPOINT_CORRUPT, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}

khaoz_token World::checkpoint_token(khaoz_token source) const noexcept {
    if (source == 0)
        return 0;
    constexpr auto local_mask = (uint64_t{1} << 40u) - 1;
    return (source & local_mask) | (uint64_t(identity_) << 40u);
}

khaoz_status World::rebind_checkpoint(khaoz_token source, khaoz_token& rebound,
                                      khaoz_checkpoint_failure_reason& failure) const {
    if (checkpoint_source_ == 0 || Token::identity(source) != checkpoint_source_) {
        failure = KHAOZ_CHECKPOINT_FOREIGN_SOURCE;
        return KHAOZ_ERROR_WRONG_OWNER;
    }
    const auto binding = checkpoint_bindings_.find(source);
    if (binding == checkpoint_bindings_.end()) {
        failure = KHAOZ_CHECKPOINT_SOURCE_NOT_CAPTURED;
        return KHAOZ_ERROR_STALE_HANDLE;
    }
    const auto token = binding->second;
    const BodyEntry* body;
    const std::shared_ptr<ConstraintEntry>* joint;
    auto status = bodies_.find(token, body);
    if (status == KHAOZ_ERROR_WRONG_KIND) {
        if (Token::check(token, HandleKind::shape, identity_) == KHAOZ_OK) {
            const auto owner = Token::make(identity_, HandleKind::body, Token::generation(token), Token::slot(token));
            status = bodies_.find(owner, body);
        } else
            status = constraints_.find(token, joint);
    }
    if (status == KHAOZ_OK)
        rebound = token;
    else if (status == KHAOZ_ERROR_STALE_HANDLE)
        failure = KHAOZ_CHECKPOINT_RESTORED_OBJECT_REMOVED;
    return status;
}

khaoz_status World::validate_checkpoint_body(const khaoz_checkpoint_body_binding& binding) const {
    const auto owner = logical_ids_.find(binding.logical_id);
    if (checkpoint_source_ == 0 || owner == logical_ids_.end() || owner->second != binding.body ||
        shape_token(binding.body) != binding.shape)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const BodyEntry* entry;
    if (const auto status = bodies_.find(binding.body, entry); status != KHAOZ_OK)
        return status;
    const JPH::BodyLockRead lock(physics_.GetBodyLockInterface(), entry->id);
    if (!lock.SucceededAndIsInBroadPhase())
        return KHAOZ_ERROR_INTERNAL;
    return mobility(lock.GetBody()) == binding.mobility ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status World::checkpoint_shape(khaoz_token shape, CheckpointShapeRecord kind, void* dst, uint32_t cap,
                                     khaoz_counts& counts) const {
    if (faulted_)
        return KHAOZ_ERROR_FAULTED;
    if (const auto status = Token::check(shape, HandleKind::shape, identity_); status != KHAOZ_OK)
        return status;
    const auto source =
        Token::make(checkpoint_source_, HandleKind::shape, Token::generation(shape), Token::slot(shape));
    if (!checkpoint_bindings_.contains(source))
        return KHAOZ_ERROR_STALE_HANDLE;
    const auto body = Token::make(identity_, HandleKind::body, Token::generation(shape), Token::slot(shape));
    const BodyEntry* entry = nullptr;
    if (const auto status = bodies_.find(body, entry); status != KHAOZ_OK)
        return status;
    const auto& authored = entry->shape.geometry->source;
    switch (kind) {
    case CheckpointShapeRecord::leaf:
        return copy_records(std::span(authored.leaves), dst, cap, counts);
    case CheckpointShapeRecord::vertex:
        return copy_records(std::span(authored.vertices), dst, cap, counts);
    case CheckpointShapeRecord::index:
        return copy_records(std::span(authored.indices), dst, cap, counts);
    default:
        return KHAOZ_ERROR_UNSUPPORTED;
    }
}

} // namespace khaoz::physics
