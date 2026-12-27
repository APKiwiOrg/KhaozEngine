#include "content_digest.hpp"

#include "map_tile_write.hpp"
#include "refusal_error.hpp"
#include "root_surfaces.hpp"
#include "typed_value.hpp"

#include "common/fp_scope.hpp"

#include <new>
#include <stdexcept>
#include <type_traits>

namespace khaoz::worlddata::map {
namespace {

constexpr std::string_view domain = "kemap/native-content/1";

template <typename Row> digest256 digest_entry(const map_tile_lists& lists, const Row& row, std::string_view kind) {
    const fp::FpScope scope;
    std::string buffer;
    sha256_stream hash;
    form_writer out(scope, buffer, member_order::ordinal, hash);
    out.array([&] {
        out.text(domain);
        out.text(kind);
        if constexpr (std::is_same_v<Row, map_tile_placement>)
            write_map_tile_row(out, lists, row, false);
        else
            write_map_tile_row(out, lists, row);
    });
    if (!out.finite())
        refuse_unreadable();
    out.flush();
    return hash.digest();
}

template <typename Entries> void write_entries(form_writer& out, std::string_view kind, const Entries& entries) {
    for (const auto& [id, digest] : entries) {
        out.array([&] {
            out.text(kind);
            out.text(id);
            out.text(hex_text(digest));
        });
    }
}

} // namespace

template <typename Row>
void map_content_digest::add_entities(const map_tile_lists& lists, const map_tile_rows<Row>& rows,
                                      std::string_view kind, std::string_view subject, entries& into) {
    if (!rows)
        refuse_unreadable();
    for (const auto& row : *rows) {
        if (!row)
            refuse_unreadable();
        auto digest = digest_entry(lists, *row, kind);
        const auto id = lists.view(row->id);
        if (!id)
            refuse_unreadable();
        if (!into.try_emplace(std::string(*id), digest).second)
            reject(refusal(refusal_reason::identity_duplicate).subject_kind(subject).entity_id(*id));
    }
}

std::optional<refusal> map_content_digest::add(const map_tile_lists& lists) noexcept {
    if (failed_)
        return failed_;
    try {
        if (!tables_)
            tables_.emplace();
        add_entities(lists, lists.placements, "placement", "placement", tables_->placements);
        add_entities(lists, lists.spawns, "spawn", "spawn", tables_->spawns);
        add_entities(lists, lists.player_spawns, "playerSpawn", "player spawn", tables_->players);
        for (const auto& row : lists.sculpt) {
            if (!tables_->sculpt.try_emplace(row.coord, digest_entry(lists, row, "sculpt")).second)
                reject(refusal(refusal_reason::identity_duplicate)
                           .subject_kind("sculpt tile")
                           .sculpt_tile_x(row.coord.x)
                           .sculpt_tile_z(row.coord.z));
        }
    } catch (const refusal_error& error) {
        failed_ = error.detail;
    } catch (const std::bad_alloc&) {
        failed_.emplace(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        failed_.emplace(refusal_reason::out_of_memory);
    }
    return failed_;
}

map_hash_result map_content_digest::finish() const noexcept {
    if (failed_)
        return *failed_;
    try {
        const tables none;
        const auto& known = tables_ ? *tables_ : none;
        const fp::FpScope scope;
        std::string buffer;
        sha256_stream hash;
        form_writer out(scope, buffer, member_order::written, hash);
        out.object({{"domain", [&] { out.text(domain); }}, {"entries", [&] {
                                                                out.array([&] {
                                                                    write_entries(out, "placement", known.placements);
                                                                    write_entries(out, "spawn", known.spawns);
                                                                    write_entries(out, "playerSpawn", known.players);
                                                                    for (const auto& [coord, digest] : known.sculpt) {
                                                                        out.array([&] {
                                                                            out.text("sculpt");
                                                                            out.integer(coord.x);
                                                                            out.integer(coord.z);
                                                                            out.text(hex_text(digest));
                                                                        });
                                                                    }
                                                                });
                                                            }}});
        out.flush();
        return hex_text(hash.digest());
    } catch (const std::bad_alloc&) {
        return refusal(refusal_reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(refusal_reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
