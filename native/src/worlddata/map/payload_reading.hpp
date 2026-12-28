#pragma once

#include "map_json_syntax.hpp"
#include "typed_payload.hpp"

namespace khaoz::worlddata::map {

enum class payload_budget : std::uint8_t { prefab, support };

inline void require_payload_file_size(std::size_t bytes, payload_budget budget, std::int64_t limit) {
    constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
    const auto size = bytes > static_cast<std::uint64_t>(maximum) ? maximum : static_cast<std::int64_t>(bytes);
    if (budget == payload_budget::prefab)
        prefab_wire::require_payload_bytes(size, limit);
    else if (size > limit)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget("MaxPayloadBytes")
                   .actual_byte_count(size)
                   .limit(limit));
}

template <typename Write>
void write_payload_file(const fp::FpScope& scope, std::string& output, std::size_t input_bytes, payload_budget budget,
                        Write write) {
    constexpr auto limit = prefab_wire::max_prefab_payload_bytes;
    // Escapes, scalar spellings and implied child defaults fit within the prefab writer's 64-fold bound.
    if (input_bytes > static_cast<std::size_t>(limit / 64)) {
        std::string scratch;
        std::size_t count = 0;
        form_writer counter(scope, scratch, count);
        write(counter);
        counter.flush();
        require_payload_file_size(count, budget, limit);
    }
    form_writer out(scope, output, member_order::written);
    write(out);
    require_payload_file_size(output.size(), budget, limit);
}

struct payload_reading {
    template <typename Record, typename Read>
    static payload_result<Record> read(payload_source source, std::int64_t limit, payload_budget budget,
                                       Read decode) noexcept {
        using reason = refusal_reason;
        try {
            require_payload_file_size(source.bytes.size(), budget, limit);
            auto file = std::make_unique<payload_file<Record>>();
            decode(file->strings_, file->data_, file->canonical_);
            return std::unique_ptr<const payload_file<Record>>(std::move(file));
        } catch (refusal_error& failed) {
            if (!failed.detail.has(refusal_field::resource_id))
                failed.detail.resource_id(source.resource_id);
            return std::move(failed.detail);
        } catch (const std::bad_alloc&) {
            return refusal(reason::out_of_memory);
        } catch (...) {
            auto error = refusal(reason::schema_malformed);
            error.resource_id(source.resource_id);
            return error;
        }
    }

    explicit payload_reading(std::string_view bytes)
        : spans(check_map_json_syntax(bytes, true)), root(json::token_reader(bytes, {.strict = true}), &spans) {}
    payload_reading(const payload_reading&) = delete;
    payload_reading& operator=(const payload_reading&) = delete;

    json_spans spans;
    json_value root;
};

void require_typed_schema(const json_value& root, std::string_view schema);

} // namespace khaoz::worlddata::map
