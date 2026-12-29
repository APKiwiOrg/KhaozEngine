#include "root_digest.hpp"

#include "map_text.hpp"
#include "member_name.hpp"
#include "prefab_value_codec.hpp"
#include "refusal_error.hpp"
#include "root_table.hpp"

#include <algorithm>
#include <memory>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t format_version = 9;

std::size_t member_at(std::span<const table_member> members, std::string_view name) noexcept {
    return static_cast<std::size_t>(std::ranges::find(members, name, &table_member::name) - members.begin());
}

/// The writing of one digest. Every member stands in the order of C#'s writer, and the writer sorts.
class root_members {
  public:
    root_members(const digest_source& source, form_writer& out, value_reading& reading) noexcept
        : source_(source), out_(out), reading_(reading), table_(members_of(type_named("MapDocument"))) {}

    // A serializer call of C# writes its value, null or not. A missing member has the value of a new document.
    void value(std::string_view name) {
        const auto at = member_at(table_, name);
        add(name, [this, at] {
            if (const auto& found = source_.found[at])
                write_value(table_[at].value, *found, out_, reading_);
            else if (!table_[at].fallback.empty())
                out_.copy(json_value::document(table_[at].fallback));
            else
                out_.null();
        });
    }

    // C# writes these only when they are not null.
    void optional_value(std::string_view name) {
        const auto found = root_value(source_, name);
        if (found && found->kind() != json_kind::null)
            value(name);
    }

    void block(std::string_view name) {
        const auto found = source_.blocks.find(name);
        const auto* row = found != source_.blocks.end() ? found->second.get()
                          : source_.borrowed_root       ? source_.borrowed_root->converter_block(name)
                                                        : nullptr;
        if (row)
            add(name, [this, row] { row->write(out_); });
    }

    void add(std::string_view name, std::function<void()> write) { members_.push_back({name, std::move(write)}); }

    // MapCanonical.WriteGlobals after the two members every digest starts with.
    void globals() {
        add("formatVersion", [this] { out_.integer(format_version); });
        add("id", [this] {
            const auto found = root_value(source_, "id");
            if (!found)
                return out_.text("");
            if (found->kind() == json_kind::null)
                return out_.null();
            out_.text(readable_text(found->string()));
        });
        value("bounds");
        value("tileSize");
        add("sculptCellSize", [this] { out_.number(source_.sculpt_cell_size); });
        for (const std::string_view name :
             {"terrain", "scatterLayers", "companionLayers", "exclusions", "scatterOverrides", "regions"})
            value(name);
        for (const std::string_view name : {"water", "prefabs", "buildingIntent", "nativeResourceTransforms"})
            block(name);
    }

    void write() { out_.object(std::move(members_)); }

  private:
    const digest_source& source_;
    form_writer& out_;
    value_reading& reading_;
    std::span<const table_member> table_;
    std::vector<form_writer::member> members_;
};

std::optional<std::string> id_of(const surface_row& row) { return row.surface ? row.surface->id : std::nullopt; }

// The patches of one surface with their digests.
std::vector<patch_digest> patches_of(const digest_source& source, const std::optional<std::string>& id) {
    std::vector<patch_digest> result;
    for (std::size_t at = 0; at < source.patches.size(); ++at) {
        const auto key = source.patches[at].data().key;
        if (!id || key.surface_id != *id)
            continue;
        const auto& digest = source.patch_digests[at];
        if (const auto* const failed = std::get_if<refusal>(&digest))
            throw digest_refusal_error{*failed};
        result.push_back({key, std::get<digest256>(digest)});
    }
    return result;
}

// MapSurfaceSemantics.RootDigest: surfaces in ordinal id order, each with the digest of what is known of it.
bool write_surfaces(const digest_source& source, form_writer& out, value_reading& reading) {
    std::vector<const surface_row*> sorted;
    for (const auto& row : source.surfaces) {
        if (!row.surface)
            return false;
        sorted.push_back(&row);
    }
    // Equal ids keep the order of the file, which their places give. A stable sort takes a buffer and goes on
    // without it, so a failed allocation would pass unseen.
    std::ranges::sort(sorted, [](const surface_row* left, const surface_row* right) {
        const auto first = id_of(*left);
        const auto second = id_of(*right);
        const auto before = [](const auto& one, const auto& other) {
            return other && (!one || ordinal_less{}(*one, *other));
        };
        return before(first, second) || (!before(second, first) && left < right);
    });
    const auto type = type_named("MapSurfaceRef");
    bool known = true;
    // Rows of one id stand together, so the list of its patches is written once for all of them.
    std::optional<std::string> patches;
    const root_surface* listed = nullptr;
    out.array([&] {
        for (const auto* row : sorted) {
            const auto& surface = *row->surface;
            const bool stored =
                surface.id && std::ranges::binary_search(source.stored_surfaces, std::string_view(*surface.id));
            std::optional<std::string> digest = surface.semantic_sha256;
            if (!stored) {
                if (!patches || listed->id != surface.id)
                    patches = patch_list_text(patches_of(source, surface.id), reading.document_fp);
                listed = &surface;
                if (const auto refused = surface_digest_refusal(surface))
                    throw digest_refusal_error{*refused};
                digest = surface_digest(surface, *patches, reading.document_fp);
                known = known && digest.has_value();
            }
            const auto found = table_members(type, *row->value);
            std::vector<form_writer::member> members;
            write_members(type, found, out, reading, members);
            std::erase_if(members, [](const form_writer::member& member) { return member.name == "semanticSha256"; });
            if (digest)
                members.push_back({"semanticSha256", [&] { out.text(*digest); }});
            out.object(std::move(members));
        }
    });
    return known;
}

struct asset_row {
    std::optional<std::string> id;
    json_value value;
    std::size_t at;
};

// MapSurfaceRootProjection orders the assets by their id before it writes them.
bool write_assets(const std::optional<json_value>& assets, std::size_t list_value, form_writer& out,
                  value_reading& reading) {
    if (!assets) {
        out.array([] {});
        return true;
    }
    std::vector<asset_row> sorted;
    bool known = assets->kind() == json_kind::array;
    if (known) {
        assets->for_each_element([&](std::size_t, const json_value& asset) {
            if (asset.kind() != json_kind::object) {
                known = false;
                return;
            }
            const auto id = member_named(asset, "id");
            std::optional<std::string> text;
            if (id && id->kind() == json_kind::string)
                text = readable_text(id->string());
            sorted.push_back({std::move(text), asset, sorted.size()});
        });
    }
    // Equal ids keep the order of the file.
    std::ranges::sort(sorted, [](const asset_row& left, const asset_row& right) {
        const auto before = [](const auto& one, const auto& other) {
            return other && (!one || ordinal_less{}(*one, *other));
        };
        return before(left.id, right.id) || (!before(right.id, left.id) && left.at < right.at);
    });
    const auto element = value_at(list_value).reference;
    out.array([&] {
        for (const auto& row : sorted)
            write_value(element, row.value, out, reading);
    });
    return known;
}

} // namespace

std::optional<json_value> root_value(const digest_source& source, std::string_view name) {
    const auto table = members_of(type_named("MapDocument"));
    const auto at = member_at(table, name);
    return at < source.found.size() ? source.found[at] : std::nullopt;
}

static root_digest hash_manifest(const digest_source& source, value_reading& reading) {
    std::string buffer;
    auto hash = digest_stream("");
    form_writer out(reading.document_fp, buffer, member_order::written, hash);
    root_members members(source, out, reading);
    members.globals();
    members.block("foliage");
    members.write();
    if (!out.finite())
        return no_digest::value_unwritable;
    out.flush();
    return hex_text(hash.digest());
}

static root_digest hash_native_root(const digest_source& source, value_reading& reading) {
    std::string buffer;
    auto hash = digest_stream({"kemap/native-root/2\0", 20});
    form_writer out(reading.document_fp, buffer, member_order::ordinal, hash);
    root_members members(source, out, reading);
    members.globals();
    members.block("foliage");
    members.block("supportRecipe");
    bool known = true;
    members.add("surfaces", [&] { known = write_surfaces(source, out, reading) && known; });
    members.optional_value("playableBounds");
    members.add("nativeAssets", [&] {
        const auto table = members_of(type_named("MapDocument"));
        const auto list = table[member_at(table, "nativeAssets")].value;
        known = write_assets(root_value(source, "nativeAssets"), list, out, reading) && known;
    });
    members.add("numericIdHighWaterMark", [&] {
        const auto found = root_value(source, "numericIdHighWaterMark");
        found ? write_numeric_id(*found, out) : out.text("0");
    });
    members.optional_value("resolverIdentity");
    members.write();
    if (!known || !out.finite())
        return no_digest::value_unwritable;
    out.flush();
    return hex_text(hash.digest());
}

template <typename Hash> static root_digest or_refusal(Hash hash, const digest_source& source, value_reading& reading) {
    try {
        return hash(source, reading);
    } catch (digest_refusal_error& error) {
        if (error.detail.reason == refusal_reason::out_of_memory)
            reject(error.detail);
        return digest_refusal{std::make_shared<const refusal>(std::move(error.detail))};
    }
}

root_digest manifest_digest_of(const digest_source& source, value_reading& reading) {
    return or_refusal(hash_manifest, source, reading);
}

root_digest native_digest_of(const digest_source& source, value_reading& reading) {
    return or_refusal(hash_native_root, source, reading);
}

std::string source_fingerprint(const map_root& root, std::span<const root_tile> tiles,
                               std::span<const std::size_t> empty_tiles, std::span<const patch_digest> patches,
                               value_reading& reading) {
    digest_source source;
    const auto table = members_of(type_named("MapDocument"));
    source.found.reserve(table.size());
    for (const auto& member : table)
        source.found.push_back(root.member(member.name));
    source.sculpt_cell_size = root.sculpt_cell_size();
    std::string buffer;
    sha256_stream hash;
    form_writer out(reading.document_fp, buffer, member_order::written, hash);
    source.borrowed_root = &root;
    root_members members(source, out, reading);
    members.globals();
    members.add("tiles", [&] {
        out.array([&] {
            auto empty = empty_tiles.begin();
            for (std::size_t at = 0; at < tiles.size(); ++at) {
                if (empty != empty_tiles.end() && *empty == at) {
                    ++empty;
                    continue;
                }
                const auto& tile = tiles[at];
                out.array([&] {
                    out.integer(tile.x);
                    out.integer(tile.z);
                    out.text(tile.hash);
                });
            }
        });
    });
    members.block("supportRecipe");
    members.add("surfaces", [&] {
        out.array([&] {
            const auto type = type_named("MapSurfaceRef");
            if (const auto values = root_value(source, "surfaces"); values && values->kind() == json_kind::array)
                values->for_each_element([&](std::size_t, const json_value& row) {
                    const auto fields = table_members(type, row);
                    std::vector<form_writer::member> values_to_write;
                    write_members(type, fields, out, reading, values_to_write);
                    const auto digest =
                        std::ranges::find(values_to_write, "semanticSha256", &form_writer::member::name);
                    if (digest == values_to_write.end())
                        values_to_write.push_back({"semanticSha256", [&] { out.text(""); }});
                    else
                        digest->value = [&] { out.text(""); };
                    out.object(std::move(values_to_write));
                });
        });
    });
    members.value("playableBounds");
    members.value("nativeAssets");
    members.add("numericIdHighWaterMark", [&] {
        const auto value = root_value(source, "numericIdHighWaterMark");
        value ? write_numeric_id(*value, out) : out.text("0");
    });
    members.value("resolverIdentity");
    members.add("patches", [&] {
        out.array([&] {
            for (const auto& patch : patches)
                out.array([&] {
                    prefab_wire::converter<patch_key_view>::write(out, patch.key);
                    out.text(hex_text(patch.sha256));
                });
        });
    });
    members.write();
    if (!out.finite())
        refuse_unreadable();
    out.flush();
    return hex_text(hash.digest());
}

std::variant<std::string, refusal> scene_metadata_root_digest(const map_root& root, const fp::FpScope& scope) noexcept {
    using reason = refusal_reason;
    try {
        if (root.patches().empty()) {
            if (const auto* text = std::get_if<std::string>(&root.native_digest()))
                return *text;
            if (const auto* failed = std::get_if<digest_refusal>(&root.native_digest()))
                return *failed->detail;
            return refusal(reason::prefab_state_unreadable);
        }
        value_reading reading{scope, {}};
        digest_source source;
        for (const auto& member : members_of(type_named("MapDocument")))
            source.found.push_back(root.member(member.name));
        source.borrowed_root = &root;
        source.surfaces = read_surfaces(root_value(source, "surfaces"));
        source.sculpt_cell_size = root.sculpt_cell_size();
        auto digest = native_digest_of(source, reading);
        if (auto* text = std::get_if<std::string>(&digest))
            return std::move(*text);
        if (const auto* failed = std::get_if<digest_refusal>(&digest))
            return *failed->detail;
        return refusal(reason::prefab_state_unreadable);
    } catch (refusal_error& error) {
        return std::move(error.detail);
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
