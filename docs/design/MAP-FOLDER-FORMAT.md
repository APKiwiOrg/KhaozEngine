# Map folder format

Map format 10 stores a world as a folder of small files. A change to one place changes one small file, two people can
work in one world at the same time, and a game reads only the squares around its players. Two programs that follow this
text write the same bytes.

The native code computes every digest of section 7 and reads a map by section 8: its settings, its pages and the
pieces of a window. It writes the bytes of each file from its rows and makes every page from the pieces, in memory
only. The native converter takes an open format 9 map with its checked models and returns the settings, pieces and
pages in memory. It gives them only after it has opened them again as one whole map and found the same things in the
same places as in the old one. It saves nothing yet, and `rebuild`, the command that makes the pages again, does not
exist. C# reads and writes format 9. Where this text says "in format 9", it means the form that `KhaozEngine.MapDoc` writes.

## 1. The folder

```
map.json                          settings, written by people and tools
world.jsonl                       the start page, made by a save and by `rebuild`. It decides which files count
.mapdoc-save.lock                 the lock, empty, same name as in format 9 (`MapTiledSaveLock`)
pieces/s_<x>_<z>.things.jsonl     objects, buildings, water, lights, markers of one square
pieces/s_<x>_<z>.ground.jsonl     ground, paint and rooms of one square, one line for each patch
pieces/r_<x>_<z>.p<layer>.plants.jsonl  plant density of one layer in one region, one row for each chunk
pages/models.jsonl                the models in use
pages/r_<x>_<z>.region.jsonl      one row for each square of the region
pages/r_<x>_<z>.reach.jsonl       what reaches into each square, and where loose references lead
pages/r_<x>_<z>.places.jsonl      markers, creature homes, named areas
pages/ids_<n>.jsonl               name to square
pages/r_<x>_<z>.numbers.jsonl     number to square, for numbers made in this region
pages/numbers_<n>.jsonl           the same for the numbers that format 9 gave
```

- **`pieces/` holds what people make and merge. `pages/` holds what `rebuild` makes again.** When no staged file is left, you can delete `pages/` and `world.jsonl` and lose nothing. **`world.jsonl` stands in the root folder,** because that is where the safe writer commits a save.
- **Plant files stand in `pieces/`,** because people paint the density.
- A square is 64 m, a region 8 x 8 squares. Square `x` holds world x from `64x` to `64x + 64`. The lower border is inside, the upper outside, the same for z. That says which square owns a thing. Which squares a thing touches is another question, and `in` in section 5 answers it. Height never cuts. Region `x` is `x / 8`, rounded down. So -1 is the square west of 0.
- **Every name is built from whole numbers,** in decimal, with `-` when negative, without `+`, leading zeros or `-0`. Square numbers run from -32,768 to 32,767, region numbers from -4,096 to 4,095, layers from 1 to 65,535, `n` from 0.
- A new file is made only when it has at least one row. Exceptions are `map.json` and `world.jsonl`, which always exist. Pages without a row are deleted.
- **A save never deletes a piece.** A square or a plant file that was emptied keeps its file, with the head and no row, and its page names it like any other. If a save deleted it and stopped halfway, or Windows held the file open, `rebuild` would read the old piece and bring its objects back. In Git, "one side empties, the other edits" is then a normal conflict. **The head of an emptied square also keeps its number mark,** see section 4.
- While a save runs, a new file is called `<name>.<sha256>.new`, `map.json` in the root folder too. The safe writer also leaves scratch files `<name>.<32 hex digits>.tmp`. They never count, Git may ignore them, and a save may delete them under the lock.
- All files of a map get `-text` in `.gitattributes`: `path/to/map/** -text`. The pages and `world.jsonl` also get `-merge`, so Git never writes conflict marks into them. A changed line ending changes the hash. `*.new` is never in `.gitignore`.

## 2. How bytes are written

- **UTF-8, no byte order mark.** Lines end with one LF on every system. .NET must set `NewLine = "\n"`, its default follows the system.
- **JSON text, numbers and names** as `Utf8JsonWriter` writes them with the default encoder. In a text these are escaped as `\uXXXX` with capital hex digits: everything outside ASCII, control characters without a short form, and `"` `&` `'` `+` `<` `>` and the backtick. Short forms are `\\ \b \t \n \f \r`. A float or double has its shortest form that reads back equal, for example `0.25`, `2`, `1E-07`. C++ has the same writer in `native/src/worlddata/json/json_writer.cpp`, with answers in `native/tests/fixtures/map/numbers.tsv`.
- **Base64** as `WriteBase64String` writes it, so `+` is not escaped there.
- Slots and lattice numbers are decimal text (`MapSignedDecimal`). Numeric ids are decimal text (`MapNumericIdJsonConverter`).
- **`map.json` is indented by two spaces** and ends with LF. An empty list is `[]`.
- **`.jsonl` files hold one JSON value on each line,** without spaces. The first line is the head, the last line is `{"end":true}`, and every line ends with LF. In Git a changed row is then a changed line, and a new row never touches the line above it. The end line shows a cut file, even when no hash is at hand. It has no count, because a count would be a conflict in every merge.
- **In a piece an empty line follows the head and every row,** not in a page and not in `world.jsonl`. Git takes two changed lines that touch for a conflict. With the empty line between them two people can change neighbouring rows. The same row twice is a conflict, and so are two new rows in the same gap. The answer to the second is to keep both.
- The head of a piece is `{"formatVersion":10,"map":"<id>","piece":"things","x":0,"z":0}`. A `things` head can end with `"mark"`, a plant head ends with `"layer"` and `"id"`. The head of a page has `"page"` in place of `"piece"`, then `x` and `z` for a page of a region, or `n` for a numbered page.
- **Text order** is `string.CompareOrdinal`, so by UTF-16 units.
- Members stand in the order given here. Unknown members, doubled members and a wrong order are refused. A null is left out unless the type writes it in format 9. The types that write nulls are those of `MapPrefabJson` and the records of `MapSurfacePatchCodec`.
- In the pages a file is named by `["<sha256>",<bytes>]`. The name itself is never written, the reader builds it.

## 3. map.json

Limit 16 MiB. Hash and length stand in `world.jsonl`.

| # | Member | C# type | Left out when |
|---:|---|---|---|
| 1 | `formatVersion` | 10 | never |
| 2 | `id` | text | never |
| 3 | `displayName` | text | empty. Of the two writers of format 9 the one of a single file writes `""` then, and the one of a folder leaves the member out. A reader takes both here, because no digest holds this name |
| 4 | `squareMetres`, `regionSquares` | 64 and 8. Another number is refused | never |
| 5 | `tileSize` | finite positive binary32 metres, at least the span of one format 9 sculpt tile | 16 |
| 6 | `bounds` | `MapBounds` | never |
| 7 | `playableBounds` | `MapBounds` | null |
| 8 | `supportRecipe` | `MapSupportRecipe` | never |
| 9 | `surfaces` | `MapSurfaceRef` without `semanticSha256`, in the list order of the map. Floors with an indoor span or a transform stand in `things`, and so does paint whose floor has a square, see section 4 | never |
| 10 | `water` | `{"media":[MapWaterMedium]}`, by key | the map has no water set |
| 11 | `nativeAssets` | `MapAssetRef`, in list order | never |
| 12 | `numericIdHighWaterMark` | decimal text, for the numbers of format 9 only. **It never changes, and a reader refuses 2^52 or more**. Below it is called the old mark | never |
| 13 | `resolverIdentity` | `MapResolverIdentity` | null |
| 14 | `prefabs` | `{"payloadVersion","expansionVersion"}` | no prefab set |
| 15 | `buildingIntent` | `{"payloadVersion"}` | null |
| 16 | `foliage` | `{"payloadVersion","layers"}` | null |

`tileSize` is the format 9 grid for cutting, naming and sorting products. The square used by files and loading is always 64 m.

A layer is written as `MapFoliageJson.WriteLayer` writes it in format 9, with these changes:
- **`number` comes first.** It names the plant files. It is given once and not used again for another layer.
- **`firstX` and `firstZ` stand before `width`.** They are the first sample of the raster, 0 until it grows to the west or north. `width` and `depth` still count samples. See section 9.
- `exceptionMasks` and `chunks` stand in pieces.
- `clearanceRules` stay here, because they grow with the number of models, not with the area.
- An optional `ownerSupports` list follows `clearanceRules`. It holds the `MapFoliageOwnerSupport` rows whose owner is a `World` reference of kind `Surface` to a row in `map.json`, in ordinal order by owner id. The place of the surface row decides where the binding goes, for every surface role. An empty list is left out. All other owner support rows stand in `things`. The list holds each binding once and has no mask rectangles.

`nativeAssets[].path` is the only path in the whole format. **An absolute path and `..` are refused:** the path is relative to the asset folder that the caller gives, its parts are divided by `/`, and each part must be a plain file name on every system (`entry_name::parse`). Letters outside ASCII are allowed.

## 4. Pieces

### `things`, limit 8 MiB

A line is `{"<list>":{row}}`. The lists stand in this order, the rows inside in the order of the third column.

| List | Row, C# type | Order | Square |
|---|---|---|---|
| `area` | `order`, then `MapRegion` | `order` | lower corner of the box of the shape |
| `placement` | `MapPlacement` | id | x, z |
| `instance` | `MapPrefabInstance` | id | position |
| `transfer` | `MapPrefabBindingTransfer` | instance, child kind, child key | its instance, else (0,0) |
| `attachment` | `MapPrefabAttachmentTransfer` | placement, kind, resource | its placement, else (0,0) |
| `transform` | `MapStandaloneResourceTransform` | kind, owner | its owner, else the object or the building that brings its owner or keeps its name, else its own position |
| `light` | `MapLocalLightDoc` | id | its owner, else position, moved by its transform |
| `marker` | `MapLocalMarkerDoc` | id | position, moved by its transform |
| `spawn`, `playerSpawn` | `MapSpawn`, `MapPlayerSpawn` | id | x, z |
| `roof` | `MapPrefabReference` from `roofs` | scope, kind, id | its target, else the building or the retired transfer that keeps the name |
| `roofLink` | `MapRoofLinkDoc` | id | its roof |
| `roofGroup` | `MapRoofGroupDoc` | id | its first room in ordinal id order, else (0,0) |
| `storey` | `MapStoreyDoc` | id | first prism that names it (patch order, then record id), else its instance, else (0,0) |
| `surface` | `MapSurfaceRef` with an indoor span or a transform, or paint whose floor has a square, without `semanticSha256` | id | position of its transform, else for paint the square of the floor that it paints, else the slot of its first patch in patch-key order, else the square that owns the anchor patch of the parent room |
| `water` | `MapWaterBody`, `MapWaterJson.WriteBody` | id | lower corner of its box, moved by its transform |
| `plantOwner` | `layer` number, then `MapFoliageOwnerSupport` | layer, scope, kind, id | its owner, unless the binding stands in `map.json` |
| `plantMask` | `layer` number, then `MapFoliageMask` | layer, id | its owner, or the square of the lower corner of its unpadded footprint for a surface of `map.json` |

- **A floor in `things` keeps all its patches in its own square.** The patches of an unpacked building stand at slot (0,0) and are moved by a transform. By their slot they would all collect in the squares around (0,0).
- **Paint without a transform lives with the floor that it paints,** when that floor has a square. Paint is a floor with the role `PaintOverride` and a `paintTargetSurfaceId`. Its row stands in `things` and all its patches stand in the `ground` of that square, so whoever loads the floor has its paint. It gets no transform for this. Paint of the map itself also follows a floor that a building or an object brings, into the square of that building or object.
- **Paint that a building or an object brings has no row and no patch of its own in any piece,** so the square of the floor that it paints holds at most two page rows for it: the `in` row of that building or object, when its box touches this square, and its `back` row.
- **A floor of `map.json` has no square.** Its paint without a transform stays in `map.json`, each patch in the square of its own slot. With an indoor span it stands in `things` by the rule for spans.
- **Paint of paint asks on.** Each paint without a transform asks the floor that it paints, and that floor asks on when it is such paint too. Each floor is asked once, and its answer holds for everything that leads to it. A name on the way that nobody living has is `missing_target` with the paint that names it and the missing name, and no square is given in its place.
- **A circle of paint** has the square of its first floor by id that has one through its indoor span. Without such a floor the whole circle, and all paint that leads to it, stays in `map.json`.
- A floor with an indoor span and without a patch can have a parent room that is anchored in paint without a transform. It takes the slot of that patch and does not ask where the paint lives.
- **Whoever makes pages refuses paint in another place than these sentences say** as `other_owner`, with the paint and the floor that it paints. A window would lose such paint without a word. In which square a circle stands is not checked, only that it stands together.
- A child of a building stands where its building stands.
- The footprint of a mask owned by a surface of `map.json` is in world coordinates. Its lower corner gives its home before widening or door clearance. The reach page names it from the other squares touched by its finished rectangle. A lower corner outside the square address range is refused at save and conversion, with the mask id.
- **`area.order` is a number that people may leave gaps in.** It keeps the order of the areas, because that order breaks ties. No other list needs one: masks have no order, and owners are looked up by name.
- **A row names no other square.** A reference without an anchor (`MapPrefabReference`) stays as it is, and the reach page says where it leads.
- A water row over 64 KiB is refused.
- **A transform is in force when its owner has a row of its own in the same square.** When that row stands in another square, or in the `surfaces` of `map.json`, the answer is `missing_target`: a floor with a transform stands in `things`.
- **Any other transform rests.** Nobody has its owner, the owner is removed, or it comes out of a building or a model, which place it themselves. Format 9 keeps such a row and moves nothing with it in a scene, though a full resolution moves the floor, the record or the light of a model with it and refuses it for the child of a standing building. Here it stays in its file, moves nothing and leads nowhere. The building of a removed child still keeps the name, so the row stays in the square of that building, and whoever puts the child back finds it there. It counts only in the digests of its square (section 7), like every other transform. A medium of `map.json` may have a transform too, which also moves nothing.
- **A transfer whose building nobody has rests too.** Format 9 takes it everywhere. It leads nowhere, and its name and its number stay kept. A name that only a transfer keeps is no home for a transform.
- **A roof rests when its object is gone** and a removed building, a removed child or a retired transfer keeps the name. Format 9 leaves it in the list and passes over it.
- **The conversion carries rows that rest over as they are** and counts them. A map in which any other row names something that nobody has is refused, with all these names at once. A name of a model, of one of its files (`resource`, which an attachment names), of a building file or of a material is looked for in the models that the conversion gets. When one is missing, look first whether those models are complete.
- **An attachment needs its object beside it,** alive and in the same square, else it is `missing_target`. With `retired` it names nothing, and its object and its children may be gone.
- **A water row takes a medium of `map.json`.** The medium of a building belongs to that building alone.
- **The id of an object, a spawn and a player spawn and the name of an area are not blank.** An area has its name alone in the whole map, because people and scripts find it by that name.
- **`rebuild` looks for more faults, which a maker of pages takes as they are:** one patch in the files of two squares, an object far outside of the square that holds it, and a transform or a transfer that rests or a retired attachment in another square than the table says.

### Numbers of objects

An object takes its number from the square in which it is made, not from `map.json`:

```
number = 2^52 + (x + 32768) * 2^36 + (z + 32768) * 2^20 + count
```

- `count` runs from 1 to 1,048,575. All numbers stay below 2^53, so a JSON reader with doubles can hold them. They never meet a number of format 9, because those stay below 2^52. Example: square (0,0), count 5 gives `6755433800794117`.
- **The mark is the highest count that the square ever gave.** It stands at the end of the head of the `things` piece: `{"formatVersion":10,"map":"e","piece":"things","x":0,"z":0,"mark":5}`. It is left out while it is 0.
- **It is never lowered,** not by deleting and not by undo. A square with a mark and no row keeps its piece.
- **It is in no digest.** The head of a piece is in none.
- **A moved object keeps its number.** The number says where the object was made.
- **A building takes the numbers of its placed children from the square of its own position,** in one block, one after the other, when it is bound (`MapPrefabBindings`). The most at once is what the square has left, at first 1,048,575.
- **When a number or a block does not fit any more,** nothing is given and nothing changes. The refusal is `numbers_full`. It names the square, its mark and how many numbers were asked for. The person makes the object in the square beside it and moves it.
- **A number is valid when** it is from 1 to the old mark in `map.json`, or when it has the range of a square whose mark is at least its count. Anything else is refused. **A reader of a window checks this, and that no number is there twice, only for the squares that it has read.** It never opens a square just for that. `rebuild --check` does it for the whole map.
- **The number code of format 9 cannot be used on such a map.** `MapNumericIds.Reserve` lifts the one mark to the largest number in the map, and `Allocate` takes that plus one. One number of a square would lift the old mark to 2^52, and the next objects would take numbers of another square. `MapNativeValidation.ValidateNumericIds`, `MapSceneSource` and the native `numeric_ownership.cpp` check the one mark too.

### `ground`, limit 32 MiB, one patch 1 MiB

A line is `{"patch":<patch>}`. The patch is exactly the bytes of `MapSurfacePatchCodec`, so it has the same digest in both formats. Patches are sorted by surface, slot z, slot x (`MapPatchKey`).

- A patch of a floor in `map.json` belongs to the square that holds the lower corner of its **slot**, not of its window. So a patch never moves when its window grows. For cells of 1 m and `PositiveZ`, slot z is square z. For `NegativeZ`, slot z is square `-z - 1`.
- **A square over 32 MiB is refused before a file is written.** The answer `over_limit` names the square, the bytes of its ground, and the floor that takes the most, with the bytes of it and its paint. Make two floors out of it in two squares, or give its paint larger cells. A full patch has about 67 KB.
- **A footprint stands in the patch of its own lattice slot.** So no patch grows with the world, because an outline almost always lies over ground. The patch is always there: an outline whose slot has no patch is refused (`MapTopologyReferenceValidator.Slots`). Every other record stays where it is anchored, the outdoors too.
- **The conversion moves an outline of format 9 that stands elsewhere.** An attachment that captured it then names the new anchor. The `sourceDigest` in the attachment and in the transform of the record covers the anchor, so both are made again. An attachment whose digest did not fit before the move is refused with its name.
- **The conversion refuses a map with a room outside of its parent, or with two rooms in one place** (`unreadable_source`), with the name of the room and of its parent or of the other room. The editor makes the same check after each change, but format 9 opens such a map, and plants beside such a room are missing then. A save in format 10 makes this check too.
- **The check takes the rooms in groups that touch,** so no map reaches a limit because it is large. A group of more than 256 rooms, or one that reaches another limit of the check, is not checked. The converter then gives the finished files with an answer of its own, which says how many rooms nobody has checked. It is not the answer of a clean conversion, and whoever called it has to say so.
- **The conversion refuses a floor whose digest in format 9 is not the one of its patches** (`changed_floor`). It gives every such floor at once, with the digest that the map states and the real one. Its rows were changed without a save then. Format 10 does not keep this digest, so this is the last moment in which the change shows. To accept it, let C# save the map, which writes the digest anew. A map in one file opens there as always. A tiled one does not open as a whole, so open one window of it and save that into the same folder. Such a save also deletes every file under `tiles` that `map.json` does not name, so run the check of section 6 before it.
- **Heights at a corner that belongs to a neighbour:** both patches store the height. `cornerDependencies` names the owner, and the owner decides. The other one must be equal, or `MapSeamValidator` refuses it. An edit there writes both files and changes both ground digests.

### Plant file, limit 32 MiB

Head: `{"formatVersion":10,"map":"<id>","piece":"plants","x":0,"z":-1,"layer":1,"id":"bank"}`, with region, layer number and layer id. Rows: `{"chunk":{"x":1,"z":0,"density":"<base64>"}}`, sorted by z, then x.

- `density` is 1,024 bytes, so 1,368 characters. `x` and `z` may be negative. The hash of a chunk is not written, it follows from the density.
- **A chunk belongs to the square and the region of its first corner** (`MapFoliageRasterReads.Edge`), also when it is not aligned to 64 m.
- An emptied file keeps its head.

## 5. Pages

`rebuild` and a save write the same bytes for the same pieces, settings and models. Rows with a square are sorted by z, then x.

**How a position is computed.** A number that format 9 keeps in binary32 is that binary32 value, widened, before a pose is computed with it. These are the numbers of a `MapTransform`, a placement, a light, a marker, and the unit and the boxes of a model. A `MapEffectiveTransform` is binary64 already. The calculation itself is in binary64, with the correctly rounded sine and cosine, and no multiplication is fused with the addition after it. A result is written as the shortest text of that binary64 value. So packing or unpacking a building changes no row while nothing moves. **The order of the steps counts,** because another order gives other last digits, and that can be another centimetre and another square:

- **A pose on a pose,** such as a child in its building: scale, then turn, then move, as `MapEffectiveTransform.Compose` does it.
- **A point on a pose,** such as a corner of a floor: turn, then scale, then move. `x' = tx + (cos * x + sin * z) * scale` and `z' = tz + (-sin * x + cos * z) * scale`. For a corner of a model its unit comes before the scale.

**From the corners of a patch to the box of its row, for a floor in `things`:**

1. The corner in cells of the floor: `slotX * 64 + cellMinX`, and `width` more for the other side, the same with `slotZ`, `cellMinZ` and `depth`. With `NegativeZ` z gets the other sign.
2. In metres: times the numerator and divided by the denominator of `cellUnitMetres`, exactly, and then the nearest binary64.
3. Turn, scale and move, as above. Without a transform nothing changes.
4. The box around the four points. Each side goes out by 2^-20 m, and then by one step of binary64.
5. Each side goes out by `margin`, and then by one step more. See "How far a search finds a floor".
6. Times 100, exactly, and outward to a whole number.

**Paint without a transform takes the transform of the floor that it paints** for the third step, the margin and the mark `"turned"`. It takes only the one that this floor has itself. Its records do not: their rows stand where the lattice of the paint lies.

Everything else that a transform moves takes the same steps without the fifth. What nothing moves has an exact box: the steps 1, 2 and 6, and no rounding before the last one. The floors of `map.json` belong to it.

An example: cells of 1 m in `PositiveZ`, a patch in slot 0, 0 with `cellMinX` 4, `cellMinZ` 8, `width` 1 and `depth` 1, and a transform with x -69.57233669541195, z 0, `yawRadians` 0.7853981633974483 and scale 1.2. Its `minX` is -6399, and its first square is -1. Who scales before the turn gets -6400 and the square -2.

**`world`**, limit 16 MiB. Rows in this order:
1. `{"settings":[hash,bytes]}` for `map.json`.
2. `{"models":[hash,bytes]}`, left out when no model is in use.
3. `{"idBuckets":n}`, see `ids`.
4. `{"region":{"x","z","digest","region","reach","places","numbers"}}` for each region with a page. `digest` is left out when the region owns nothing and something only reaches in. The last four name files and are left out when there is no file.
5. `{"ids":{"n","file"}}`, then `{"numbers":{"n","file"}}`, by `n`.

**The revision of a map is the SHA-256 of the bytes of `world.jsonl`.** It is written nowhere. It takes the place of the SHA-256 of `map.json`.

**`region`**, limit 1 MiB. First `{"square":{"x","z","things","ground","digests","reach"}}`: the two files, the digests by kind in the order of section 7, and the digest of what reaches in. Each is left out when empty. An emptied square has its file and no digest, and it is not in the digest of its region. A square that only receives `plant` or `back` rows has only `{"square":{"x":0,"z":0}}` with its coordinates and is left out of the region digest. A region with only such squares has a region page, a reach page and a start page entry without `digest`. **A square in which nothing stands can have `in` rows too,** and with them a region page and a reach page, also beside the bounds of the map: the footprint of ground that begins at 0 touches the squares before it. Such a page is no fault. Then `{"plants":{"layer","file"}}` by layer.

**`reach`**, limit 16 MiB. Order by square z, then x, and within each square by row kind in the order below. Each sort key occurs at most once. With 2,000 objects in every square a page has about 1.7 MiB. Only the reader stops at the limit, so when a denser world needs more, a higher number in the reader is enough and no file changes.

| Row | Order within its square |
|---|---|
| `in` | kind, id, anchor as JSON text, owner z, owner x |
| `ref` | kind, id |
| `plant` | layer, owner kind, owner id, home z, home x, mask id with null before text |
| `back` | target kind, target id, source kind, source id, source z, source x |

```
["in",x,z,kind,id,anchor,ownerX,ownerZ,minX,minZ,maxX,maxZ,digest]
["in",x,z,"patch",id,anchor,ownerX,ownerZ,minX,minZ,maxX,maxZ,digest,"turned"]
["in",x,z,"instance",id,null,ownerX,ownerZ,minX,minZ,maxX,maxZ,digest,"turned"]
["in",x,z,"placement",id,null,ownerX,ownerZ,minX,minZ,maxX,maxZ,digest,"turned"]
["ref",x,z,kind,id,ownerX,ownerZ]
["plant",x,z,layer,kind,id,homeX,homeZ,minX,minZ,maxX,maxZ,maskId]
["back",x,z,targetKind,targetId,sourceKind,sourceId,sourceX,sourceZ]
```

- `in` is a thing of another square whose box touches this one. Only a row with the mark `"turned"` stands in the square of its own thing too, see "How far a search finds a floor". Kinds are `placement`, `instance`, `light`, `water`, `patch`, `record`. `anchor` is `[surface,slotX,slotZ]` for a patch and a record, else null. For a patch, `id` is its surface.
- The box is in whole centimetres, rounded outward on all four sides: the lower sides down, the upper sides up, below 0 too. So nothing stands beyond its box. Only squares inside the world range get reach rows. A box wholly outside it reaches no square, even when its slot lies billions of squares away.
- **Every record has its row in every square that its real box touches, with ground or without.** A writer may not leave a row out because nothing lies in that square. Something that stands over a place without ground is found there by this row alone. The check after a conversion refuses a map that lacks one, and names the record and the square.
- **A record over more than 256 squares is saved, and the save and the converter give a warning** with its name, the number of squares and the two corners. Each of these squares gets a row for it. A reader takes any number.
- **A `record` counts both borders.** Its row stands in every square that the box in the row touches, and the borders on all four sides belong to a square for this. In these centimetres they lie at 6,400 x and 6,400 x + 6,400, the same for z. The `patch` of a floor in `things` counts them too. A wall that ends at x = 64 m has a row in the square that begins there, a wall that begins there has one in the square that ends there, and a wall that ends in a corner has one in all three others. Every other kind ends where the table says.
- **Two kinds of records have no shape at a patch, and so no border brings them there.** A room has no row at all. A prism, the ring of a room, ends before its upper border, because format 9 never names it at a patch. With both borders a room that fills its square would name eight squares for nothing, and its row does not say that it is a prism.
- **So a record of the map that touches a patch stands in a square that the patch touches, or has an `in` row there.** A reader needs no ring of squares around a patch to find a wall. What stands in a building or comes with an object is found through the box of the whole, as in format 9. **The box of a building or an object is also the box of each of its records,** because a record has none of its own. It holds the points of all of them and each light where it really stands.
- **A window still opens squares beside its own, for two reasons that have nothing to do with records.** The search for ground goes one cell beyond the slot of each patch under the window, as in format 9, and so it also finds the patches behind the border. And the paint at the edge of a patch fades into the patch beside it, which is there only when that search or a name has brought it. Beyond that, only the row of a piece of paint opens a square for it.
- **Every row can be checked by itself:** a box that does not touch the square of its row is `malformed`. A row that is missing can be seen only by whoever has the thing. `rebuild` finds each one. The reader of a window finds none, because it has the thing only when a row has led to it.
- **A missing row fails without a word: the wall is simply not there.** So the check that finds it runs over every whole map before the map goes out, in the check command of the map tool and after a conversion. The converter compares its own finished pages with a second calculation and gives no map when a row is missing. That calculation starts from the old map. A saved folder has none, so the check of a save and of the map tool has to work every box out from the pieces. A save of the editor checks the squares that it has written, with everything that reaches into them or out of them.
- **Every box covers the thing as it stands, with its transform.** `kemap/thing/1` in the last column says when a thing changed inside the same box.

| Thing | Its box |
|---|---|
| placement | `MapSceneResourceBounds`, with its widening. **Also the floors and lights that its model brings** (`supportResourceIds`, `lightResourceIds`), unless an attachment took them over, and the points of a support on a floor outside of the model |
| building | **all children after its own changes** (`MapPrefabMaterializationOverrides.Reconcile`): added, replaced, moved, given another model, without the removed ones. Each with the pose it really has, also a captured one. For placements their models with floors and lights. Also surfaces, water, lights, markers, prisms and the points of all other records, **also those on a floor outside of the building**, where the transform of that floor puts them, and those of the chains outside that its strips and portals name. A removed building has no row |
| light | its radius, around the pose of its transform, else of its owner |
| water, prism, the patch of a floor in `map.json` | the exact area. The upper border is outside, so a lake that ends on a border is not listed behind it |
| the patch of a floor in `things` | its search box, see "How far a search finds a floor" |
| footprint, opening | the exact area |
| chain, strip, portal, seam | the exact box of the points, for a strip and a portal with their chains |
| link | one box around the openings, portals and geometry owners that it names, a strip and a portal with their chains. A prism among them gives nothing, as in format 9, and a link that names nothing else has no row |
| the last four, when a transform moves them | the moved points, widened like a placement |

- **Points on a floor move with the transform of the floor. The transform of a record moves the shape of a prism only.** For every other record it moves nothing, but it still counts in the digest of the rooms, and so it stands in `kemap/thing/1`.
- For a widened box both ends count, so a thing that ends on a border is also listed behind it.
- **The centimetres are also the distance at which two things still touch.** What ends less than 1 cm before a border counts, and that is more than any rule of contact allows:

| Rule | How near two things touch |
|---|---|
| a wall, strip, portal, seam, link, footprint or opening at a patch, nothing moved | on a shared border, in exact numbers |
| the same when a transform moves the floor of one of them | each point is rounded to steps of 2^-20 m. That adds up to 14.5 steps for a strip with two chains, 0.014 mm, while the transform makes nothing bigger |
| which things a window shows | each box is one step and one rounding wider on every side |
| heights, paint, the room at a point | exact: one cell or one ring has the point |
| roofs | by names alone |
| plants | 0.001 m and more, by rows of their own, see plant reach |

The distance in the second row grows with the scale of a moved floor. Up to a scale of 600 it stays below 1 cm. A reader that asks about a patch with a bigger scale has to widen the box of that patch.

#### How far a search finds a floor

The search of a window looks at the cells beside the window too. So it finds a patch that ends before the window begins. A reader knows all floors of `map.json` and works out for each of them how far it has to look. **A floor in `things` is known only by its rows, so its `patch` rows say it themselves:** a window that finds the patch always touches their box. The box is a safe one and not the exact reach, so a window can touch it and find nothing.

```
ownCell = cellUnitMetres * scale        without a transform: cellUnitMetres
paintedCell = the painted floor's cellUnitMetres * scale, or 0 when there is no paint target
cell   = max(ownCell, paintedCell)
far    = the largest cell number of this patch, without its sign, at its four corners
                                         without a transform: 0
cells  = 4 for paint with a transform of its own and for paint out of a building or a model, else 3
margin = max(1, 4 * far * cell / 8388608) + cells * cell
```

- Each step is a binary64 number, in the order that stands there. `cellUnitMetres` is the numerator divided by the denominator.
- The patch gets the box of a moved thing, also without a transform, and each side goes out by `margin`. All steps stand above under "How a position is computed", and none of them rounds inward.
- **What the numbers stand for:** a search looks up to two cells beside its window, which is less than three to the side of a turned floor. It takes the window into the binary32 numbers of a floor with a transform, and the rounding of that is less than four of their steps, each at most 2^-23 of the number. The metre covers the rounding of the transform.
- **Paint:** a search takes the cells of the painted floor under the window and 0.3125 m more, at least one cell. That is less than 0.3125 m and two cells, and less than 0.45 m and three cells to the side of a turned floor. For paint with a transform of its own it draws a second box around that one: less than 0.625 m and four cells. The metre covers both lengths and the rounding, as long as the window lies less than about 2,200 km from the origin of the painted floor. Beyond that a floor with fine cells can lose paint.
- **These numbers belong to the format.** Old maps hold boxes that were made with them. A search that reached further would miss a floor in such a map without a word. So a test holds the search against them, and a longer reach needs a new format number.
- **The box of a row depends on its own patch, its floor and that floor's transform.** For paint it also takes the cell size and transform of the painted floor. A new patch far away does not change the boxes of the others, although it makes the search of the whole floor longer. The square in `ownerX` and `ownerZ` can change with another patch: a floor without a transform stands in the square of its first patch. When a patch comes before that one, the floor moves to another square, and all its rows name the new one.
- **A turned floor has a mark.** On such a floor the search takes the box of the turned window, which reaches at most half of the longer side of the window further on each side. When `yawRadians` is not 0, the row ends with one more element, `"turned"`. A paint patch has it also when the painted floor is turned. The row of a building or an object has it when a floor with cells that it brings paints, and that floor or the one that it paints is turned. A window looks that much further out for the marked rows alone, so one turned floor makes no other window larger.
- **What a row leads to is only a candidate.** The window then asks the cells of the floor, for paint those of the painted floor, as format 9 does, and takes nothing else. Paint without a transform on a floor with one is a candidate only where it lies on that floor. Format 9 also opens it where its own lattice lies, and then drops it.
- **Paint that covers ground in more than one square stands in one of them.** Each other square that its box touches has its `in` row. Cells of 4 m fill a slot of 256 m, so a patch can stand three squares away from what it paints.
- **A marked row stands in its own square too,** when its box touches it. Otherwise a turned thing that lies inside one square would have no row at all, and a window beside that square would never hear of it.
- **Paint can affect soft ground that the window sees through a cell of the painted floor.** A paint patch uses the search box even when its declaration stands in `map.json`. Its own corners set `far`. The size of the painted cell sets the margin when it is larger.
- The floors of a building or of a model have no patch rows of their own. The writer widens each effective paint floor's box by its paint search margin, then includes it in the box of the building or placement. A paint floor without cells contributes no extent. The other children keep their usual extents.

- **No row has a height.** An object without `y` stands on what is under it, and that can be ground, a floor or another object. An edit there would otherwise change rows in other squares.
- **A room is in no `in` row,** because it has no place of its own. A name can still give it a `ref` row. A reader follows the anchor to the square of the room.
- **A link has no place of its own either, and has a row,** with the box of what it names. Nothing else leads from an opening, a portal or a wall to its link, and a window can see one of them without either room of the link.
- **The reader of a window returns the list of squares that it read** for shapes, heights and rooms. A path file keeps the digests of those squares. This also covers ground whose patch belongs to a third square.
- **Whether a whole window is still right is told by the files that it was made from, and not by the digests of its squares.** `kemap/reach/1` leaves the `back` rows out on purpose, so a building far away can give a house another roof, and no digest of a square in the list changes. The reader names every file with its hash, reach pages and pages of names too, and each page of names that the map does not have.
- `ref` says in which square a name stands that has no square of its own in the row, when that is another square. These are: references of scope `World`, `spaceId` and `surfaceId` of a support, `storeyId`, `instanceId`, the children of an attachment, and every floor that is not in `map.json`, also one that another floor paints. A name that is only kept is no target.
- **A building counts with all its living children after its own changes,** whether a child comes from its file, from a change or from a model, and the model of an object counts too. So does the list `roofs` in the file of a building, which belongs to no child. Each name that they hold and that is not inside of them is one of these names. A removed building and a child that a change has taken away name nothing, and neither does a parent room that no child needs.
- **What a floor or a plant layer of `map.json` names** counts in every square that has a patch of that floor or a chunk of that layer. For a layer these are the support and the ordinals. For a floor it is the `paintTargetSurfaceId` of one that is no paint, which a window of format 9 follows too. Paint in `map.json` names only floors of `map.json`.
- **A record beside its anchor needs no row** when the record stands in that very patch, or when the building or the object that brings the record brings the floor of the anchor too. The slot of a floor in `map.json` says the square, and any other floor has a row of its own. In every other case the record gets a row, where such a name is allowed: a scene of format 9 finds the record by its name alone.

| Who names it | What it may name |
|---|---|
| the ground, and the parent room of an indoor floor | a row of the map itself, in the patch that the anchor says, and of the right type. Format 9 saves nothing else |
| the floor of an object | a floor in `map.json` or with a row of its own. Format 9 saves nothing else |
| a child of a building or its list of roofs, the model of an object | anything. **When nobody has the name, there is no `ref` row, and that is no error.** The reader of a window that shows this building then answers that the name is missing, as format 9 does. So no row never means that the name stands in the same square |
| the owner of a light inside of a building, and every other row | something that lives. Else it is `missing_target`, also where format 9 saves the map and only a window at that place fails |

- **The floors, rooms and lights that the model of an object brings are targets too,** under `<object>/<resource>/<child>` as in format 9, unless an attachment row took them over. They stand in the square of the object, and `ref` names that square. **They are in no row of `ids`,** because `ids` holds what the files of the map say. A name out of a model would make a page wrong when only the model changes.
- **A `roof` row may name an object that is gone,** as long as its name is kept. Format 9 leaves it in the list, so it gets no `ref` row and is no error. Every other row needs a target that lives.
- **Plant chunks are not listed.** A reader widens its window by one chunk and the largest plant. It reads the plant files of the regions that this wider window touches, and the things of all squares that it touches, because a mask that stays inside one square has no row in another one.
- **A window has a roof link when it has the roof, and a roof group when a link or a building of one of its rooms brings it in, and never otherwise.** A group of other rooms, or without any room, stands in the map and in `ids` like every other one, but in no window. Only a link gives a group a meaning.
- A placement, light, marker, roof link, roof group or water body standing on its own owns its resource. A standing building owns its effective children in its own square. The children of an attachment are rows of their own, not effective children of its placement. A native surface in `map.json` or `things` has no owner, also when an attachment names it. Its native patches and records have none either.
- **A `back` row follows a dependency from its target's owner to its source's owner.** Both resources must have addressable squares, and those squares must differ. The row stands in the target's square and names the target and source resources, then the source square. A dependency with an anchor can have a `back` row without a `ref` row. The reader checks the allowed source and target kinds and requires the source square to differ from the row's square.

| Source kind | Target kind and dependency |
|---|---|
| `roofLink` | `placement` for its roof, `record` for a room, `roofGroup` for a group |
| `roofGroup` | `record` for a room |
| `light` | `placement` for its light owner |
| `surface` of a standing building | `surface` for its paint target or a referenced patch surface, `record` for the parent room of its indoor span |
| `surface` in `things` | `surface` for the floor it paints |
| `instance` | `placement` for a World roof in the building's effective roof list, `surface` for a floor painted by an effective child |
| `placement` | `surface` for a floor painted by its attached model |

A standing building also writes a `back` row for each placement it names as a World roof in another square, after applying its changes. A reader can classify the placement as a roof from this row without loading the building. Removed buildings contribute no roof rows. A paint dependency also leads back to the building or placement when its paint has no cells or its paint box stays inside its home square. The painted floor needs a square of its own for this row. A change to the target can make the paint box reach other squares.

#### Plant reach

For each owner and plant layer, enclose all its projected masks and all the clearance rules that match its effective placement asset and tag. Include the gap between disjoint footprints. Write a second union for a placement across all its layer rectangles, using layer 0. Other layer numbers are the numbers in `map.json` and start at 1. Empty groups have no rectangle. A child uses its world id and the home of its building. An owner that can stand in a square has kind `placement`, `surface`, `record` or `marker`.

For a door, include the local origin and pad by the layer's `doorClearance` before applying the effective scale, yaw and translation to the four corners. Widen each resulting box on all sides by 0.001 + 1e-9 times its largest absolute coordinate, before taking the union. Use the format 9 projection and arithmetic. The four edges are the finished binary64 values, in the form of section 2. Every row for a union carries the same rectangle and a null `maskId`. A reader uses the finished rectangle when it follows the row. When the owner's home is loaded, all the masks and matching rules for that union are available there.

Write a separate rectangle for each mask whose owner is a surface in `map.json`, using its own projected and widened footprint in world coordinates. Such a row has kind `surface`, the surface id, the mask's home square and its `maskId`. A reader queries these masks individually. In the gap between them, the masks do not require the owner or its seat.

The writer and reader list squares from `floor(min / 64)` through `floor(max / 64)` on each axis, including both endpoints and clipping the result to the address range. When a rectangle starts on a border and a query ends on that border, both lists include the square starting there. For each touched square other than the home, write one row pointing to the home. The reader checks that home differs from the row's square, the four edges are finite and ordered, the rectangle touches the row's square, layer 0 appears only for `placement` with a null `maskId`, and a text `maskId` appears only for `surface`.

A save or conversion refuses a rectangle touching more than 256 squares after clipping. Count every touched square, including the home when it is touched. The answer gives the owner, layer and the count, and for a rectangle of a single mask also the mask. A reader applies the file checks and accepts rectangles above this save limit. A compatible writer may raise the save limit. Saving and converting also count matching clearance rule checks per owner home square, including a building's children there, and refuse a square above the format 9 limit of 2,097,152 checks with its square, count and limit.

**`places`**, limit 16 MiB. `[kind,id,name,role,archetypeId,enabled,x,y,z,squareX,squareZ]`, sorted by square, then kind, id, name. Kinds are `marker`, `spawn`, `playerSpawn`, `area`. Markers are listed where they really stand: moved by their transform, and for a building after its own changes. `y` is the height as written, or null. An area has only its name and its square. `squareX` and `squareZ` name the square that holds the row, also when a building stands in it and its marker beside it. A server reads all of these at start, so they are also the way from a place name to a square.

**`ids`**, limit 4 MiB. `[id,kind,x,z]`, sorted by id, kind. Kinds are `placement`, `instance`, `light`, `marker`, `spawn`, `playerSpawn`, `roofLink`, `roofGroup`, `storey`, `water`, `surface` (the floors in `things`), `record`, `medium`, and the children of every building under their world names.
- **A name that is only kept free has a fifth member `"kept"`.** These are the names of the children of a building that is gone, of children that a change has taken away, and of transfers. A removed building itself still has its row, so its own name stands without `"kept"`. When a living row has a name that is also kept, only the living one stands. The name out of a model is in no row, so a kept one beside it stays. A new id must avoid them too, as `MapPrefabBindings` does.
- **A transfer owns nothing, wherever its building is.** What it has handed over lives only through a row of its own. One building at most can bind a name, and one transfer at most can hand it over, also when the child or the building is removed. A name has both only when that building is removed and unpacked, the child is not removed there, and the transfer names this building and repeats its whole binding. Everything else is `number_refused`, as `MapPrefabIdentityRegistry` refuses it in format 9.
- The bucket of a name is the first 4 bytes, big endian, of its SHA-256 in UTF-8, modulo `idBuckets`. A child whose name starts with the name of its building and `/`, or with `prefab/`, the escaped name of the building and `/`, stands in the bucket of that **first part**, everything else in the bucket of its own name. The second form is the one that `MapPrefabBindings.WorldId` makes. So a new building changes one file, not one for each child.
- To find a name, look in its own bucket, then in the buckets of the name cut at each `/`, from the last to the first. Names that only share a first part are spread evenly.
- `idBuckets` is the smallest power of two with at most 2,048 rows for each bucket on average.
- **The same kind and id twice is an error.** The same few buckets answer that for a new id. A floor or a medium of `map.json` counts too, and so does what the model of an object brings.

**Numbers.** `[number,kind,id,x,z]`, sorted by number, with `"kept"` at the end as in `ids`. `x` and `z` say where the object stands now.
- `r_<x>_<z>.numbers`, limit 16 MiB: the numbers that were **made** in this region. The number itself says which file that is.
- `numbers_<n>` holds up to 4 MiB of format 9 numbers from `4096n` to `4096n + 4095`. The largest old number is 2^52 - 1, so the page number needs 40 bits and runs from 0 to 1,099,511,627,775.

**`models`**, limit 16 MiB. `["asset",id,boxes,solid]` by id, then `["prefab",id,boxes,solid]` by id. What placements and standing buildings use, **also models that only a change of a building names**. Not the plants.

## 6. Where every member of format 9 goes

| Format 9 | Format 10 |
|---|---|
| `$schema` | not there. No reader uses it |
| `formatVersion`, `id`, `displayName`, `bounds`, `playableBounds`, `supportRecipe`, `nativeAssets`, `numericIdHighWaterMark`, `resolverIdentity` | `map.json` |
| `schemeVersion`, `tiles` | not there. The square is fixed, the region pages list the squares |
| `tileSize` | `map.json`, omitted at 16 m |
| `terrain`, `sculptCellSize`, `terrainOverrides`, `scatterLayers`, `companionLayers`, `exclusions`, `scatterOverrides`, tile `sculpt` | not there. They belong to the generated height field, and a map that uses it stays in format 9 |
| `regions` | `things`, `area` |
| tile `placements`, `spawns`, `playerSpawns` | `things` |
| `prefabs.instances`, `transfers`, `attachments` | `things`. The two version numbers stay in `map.json` |
| `buildingIntent` lists | `things`. The version number stays in `map.json` |
| `nativeResourceTransforms` | `things`, `transform` |
| `water.media`, `water.bodies` | `map.json`, `things` |
| `surfaces` | `map.json`, or `things` with an indoor span, with a transform, or as paint of a floor that has a square |
| `surfaces[].semanticSha256` | not there. It needs all patches of the map |
| `surfacePatches`, `surfaceStorage`, directory and index pages | `ground` |
| index page `incidentRecords`, `spaceIds` | reach page, `in` rows |
| `foliage.layers` | `map.json` |
| `foliage.layers[].ownerSupports` | `map.json` for an owner that is a surface listed there, otherwise `things`, `plantOwner` |
| `foliage.layers[].exceptionMasks` | `things`, `plantMask`. A mask of a surface in `map.json` stands at the lower corner of its footprint |
| `foliage.layers[].chunks`, `foliage.packs` | the plant file holds key and density. The hash follows from the density. `ownerRegion` and `regions` follow from the key. `dataOffset` and `chunkCount` have no use in a text file |

**Run the check of format 9 over the old map before the conversion** (`MapDocumentFile.VerifyTiled` for a folder). It compares `incidentRecords` and `spaceIds` with the patches, which the converter does not, and it names every file that `map.json` does not name.

**The conversion counts three things in its report and refuses none of them,** because format 9 opens a map with them:

| Count | What it means |
|---|---|
| `sourceDigest` of a transform | right, wrong, or unknown when the map itself has nothing under the name. Format 9 compares it only for what an attachment holds. The new map keeps the digest as it is |
| `resourceSha256` of an attachment in use | right or wrong. The new map keeps it too |
| files under `tiles` that `map.json` does not name | their paths. A tile that fell out of the list is such a file, and **what stands on it is not in the new map**. Nothing else says so |

## 7. Digests

**Input** is one JSON array on one line, written as in section 2, whose first element is the name. **The answer** is SHA-256 in lower hex. The digests marked 16 keep the first 16 bytes, so 32 hex digits. They only say whether something changed, and every file is still held by its full hash. Short digests keep the region pages small.

An empty kind has no digest and no entry. Rows stand in the order of the pieces.

### Names of the format

| Name | Covers, in this order | Read by | Not changed by |
|---|---|---|---|
| `kemap/ground/1` (16) | patches except the role `PaintOverride`: surface, slot x, slot z, `cellMinX`, `cellMinZ`, `width`, `depth`, `presence`, `heights`, facts, `cornerDependencies`, `edgeSubdivisions` | path files | materials, feather, a cut that has no overlay and does not turn the diagonal |
| `kemap/solid/1` (16) | placements (`id x z y yaw scale supportBinding assetId`), standing buildings (see below), support attachments, transforms of placements | path files | number, kind, tags, names, the model file |
| `kemap/water/1` (16) | bodies (`id surfaceY medium domain covers`), transforms of bodies and of media | path files | material, name |
| `kemap/rooms/1` (16) | for each patch with records: surface, slot x, slot z, records without `materialId`. Then `[id,instanceId]` of storeys, floors in `things`, transforms of surfaces and records | path files | the colour of a wall, the name of a storey |
| `kemap/looks/1` (16) | `[id,kind,tags]` of placements, `[id,resourceSha256,overrides]` of standing buildings, `[surface,slotX,slotZ,id,materialId]` of strips, `[id,renderMaterial]` of bodies, roofs, roof links, roof groups | drawing | places and shapes |
| `kemap/plants/1` (16) | `[layer number,x,z,density hash]` by layer, z, x, then owners, masks | plants | ground, layer settings |
| `kemap/paint/1` (16) | for each patch: surface, slot x, slot z, window as in ground, `presence`, cells with the flags cut down to `FeatherOverlay`, for the role `PaintOverride` to that and `NoDraw`, and the topology set to 0 | drawing | heights, walking flags |
| `kemap/lights/1` (16) | lights, light attachments, transforms of lights | drawing | all else |
| `kemap/game/1` (16) | `[id,kind,tags,numericId]` of placements, `[id,removed,unpacked,bindings]` of all buildings, transfers, markers, spawns, player spawns, areas, `[id,name]` of storeys, transforms of markers | servers | shapes and looks |
| `kemap/thing/1` (16) | the kind of the row, then the parts in the table below | reach page | looks, numbers |
| `kemap/reach/1` (16) | `[kind,id,anchor,ownerX,ownerZ,digest]` of the `in` rows, without lights and without any row of the square's own things | path files | the box, lights, `ref`, `plant` and `back` rows, and the square's own things, which are in its other digests |
| `kemap/walk-settings/1` | `supportRecipe`, `resolverIdentity` or null | path files | floors, water media, bounds, plant layers, models |
| `kemap/surface-settings/1` | one surface row of `map.json` | path files, for each floor that their squares name | every other floor |
| `kemap/water-medium/1`, **as in format 9** | one medium: the name, a zero byte, then the object | path files, for each medium that their water names | every other medium |
| `kemap/model-boxes/1` (16) | asset: `sourceUnitsToMetres`, `renderBounds`, `lodBounds`, `lightBounds` or null, radius of `MapSceneShapeReach`, `[id,hash]` of each support file, `[id,hash]` of each light file, both in list order. Prefab: hash of its file, then `[asset,digest]` by id | a reader of reach pages | mesh and texture inside the same box |
| `kemap/model-solid/1` (16) | asset: `sourceUnitsToMetres`, collider hash or null, `[id,hash]` of each support file in list order. Prefab: `[type,key,localTransform,shape]` in file order, then `[placementId,resourceId,resourceSha256,placementFrame,[[kind,id,ownerLocalPose]]]` of each captured support attachment, then `[asset,digest]` by id. Water media are in it. Lights, markers and roofs are not | path files | colours, meshes, lights |
| `kemap/square/1` | x, z, `[kind,digest]` in the order of this table | the region digest, the answer after an edit | names people read, file form |
| `kemap/region/1` | x, z, `[x,z,square digest]` | the world digest. Stands in `world` | what reaches in, file form |
| `kemap/settings/1` | `map.json` as one object without `formatVersion`, `displayName`, `squareMetres`, `regionSquares`, `numericIdHighWaterMark` | the world digest | a new object |
| `kemap/world/1` | settings digest, `[x,z,region digest]` by z, x | the authored identity, tools | file form, display names |
| `kemap/native-authored/3` | as `/2`, but `worldDigest` in place of `rootDigest`, `contentDigest` and `patches` | `MapResolverV2`, the edit tool | file form |
| `kemap/foliage-batch/3` | as `/2`, but the raster part ends with the samples that this chunk can read | plant batches, in memory | growth of the world elsewhere |
| `kemap/foliage-authored/2` | settings digest, `[x,z,plants digest]` by z, x of every square that the area touches which the plant chunks of the window read, and of the home squares of the plant rows in them, each square once | `foliage-context/1` | plants elsewhere |

**Why the plants of a window ask for squares outside of it.** A chunk reads the cells around it too, so its area can touch several squares. A mask that stays inside one of them has no row anywhere else. A mask or an owner support from further away stands in the square of its owner, and a change that keeps its rectangle is seen only in the digest of that square, not in the plant rows that reach into the window.

**A transform** goes in as `[kind,ownerId,transform]`, **an attachment** as `[placementId,resourceId,resourceSha256,retired,[[kind,key,worldId,anchor,ownerLocalPose]]]`. Their `sourceDigest` stays out, because it also covers looks.

**A building** goes into `kemap/solid/1` as `[id,resourceId,transform,parentSpace,[[kind,key,worldId]],changes]`. The names are those of the children that are not removed. A change is one of these:

| Change | Row |
|---|---|
| Add, Replace | `[type,kind,key,localTransform,shape]` |
| Transform | `[type,kind,key,transform]` |
| Placement | `[type,kind,key,transform,assetId]`, not written when it changes only tags |
| Remove | `[type,kind,key]` |

`shape` is the same as in `kemap/model-solid/1`: for a placement, a body and a medium the row that their own kind takes, for a record `[anchor,record]`, for a surface `[surface,ground rows,records]`, for a storey null. Changes of lights, markers and roofs are left out. The model itself is not in the digest of a square. A path file keeps `kemap/model-solid/1` for each model that its squares use.

**The parts of `kemap/thing/1`** are what the thing's own kind takes for it, and null when there is none:

| Thing | Parts after the kind |
|---|---|
| placement | its row as in solid, its support attachments, its transform, then the two lists of a building for what its model follows outside |
| building | its row as in solid, then a list with `[floor,transform]` of each floor outside of it, when a transform, another building or a model places that floor and points stand on it. These are its own points and those of the chains in the next list. A floor of its own stands there only under such a chain. Then a list with the `kemap/thing/1` of each chain outside of it that its strips and portals name. Both stand in the ordinal order of the names. The second one is left out when it is empty, and the first one when both are |
| water | its row as in water, its transform |
| patch | its ground row, the row of its floor when that is in `things`, the transform of the floor |
| record | its row without `materialId`, its transform, a list with the `kemap/thing/1` of each chain that a strip or a portal names, in the order `lowerChain`, `upperChain`, `bandBottom`, `bandTop`, then a list with `[floor,transform]` of each moved floor under its own points, in the ordinal order of the floors. Both lists stand there also when they are empty, as for a link: what it names has rows of its own |
| light | its row, its transform |

A paint patch, building or placement appends `["paint-targets",[floor,numerator,denominator,transform],...]` after its usual parts. The transform is null when the painted floor has no pose. Each live target appears once, in ordinal order, including when its paint child has no cells. The array is absent when there are no live paint targets.

**The id of a support or light file belongs to both digests of a model.** It is a part of the names of the floors, rooms and lights in the file, and an attachment row takes a file away by its id. So a file with the same bytes and a new id is another model.

A **transfer** is in `kemap/game/1` and in no thing. It holds names and numbers and brings no shape. An unpacked building has one for each child that it has handed over, and that building is removed and has no reach row.

**A chain** has a digest of its own, with its row, its transform and the moved floors under its points. So a strip changes when only its chain moves. Many strips can name one chain, and a save makes the digest of a chain once. A chain of a building or of a model counts with the row that it would have if it stood alone, under its names in the world. It has no transform, and the floors that the building or the model places count as moved.

**The size of the cells of an outside floor used by points is omitted from `kemap/thing/1`.** A painted outside floor carries its cell size and pose in the paint-target array. It is in `kemap/surface-settings/1`, in `kemap/rooms/1` of the square with the floor, or in the building or the model that brings the floor. A reader that keeps the digests of what it has read keeps one of these.

**Who makes the settings digests.** The reader makes `walk-settings`, `surface-settings` and `water-medium` from `map.json` when it opens the map. It gives them out by surface id and by medium key. None stands in a file. A floor in `things` is in `kemap/rooms/1` of its square.

**Facts of a cell** in the ground digest are two bytes, little endian, base64 over all cells. A missing cell is 0.

| Bit | Meaning |
|---|---|
| 0 | the diagonal runs from south west to north east, the answer of `MapSurfaceTopology.SplitSwNe` |
| 1 to 3 | 0, or `rotation + 1` when a corner is cut **and** the cell has an overlay |
| 4 | the underlay is 0 |
| 5, 6, 7, 8 | `NoDraw`, `Blocked`, `Indoor`, `LegacyBridge` |

- A half cut turns the diagonal even without an overlay. Bit 0 takes that.
- A quarter and a three quarter cut have the same triangles, so both give the same bits.
- **The raster part of `/3`** is `raster|<originX>|<originZ>|<cellSize>|<first x>|<first z>|<last x>|<last z>`. The first three are the bits of the float as int32. The rest is the range of `MapFoliageRasterReads.Samples`. A chunk that can read nothing ends with `|off`.

`tileSize` is included in `kemap/settings/1` when written and is outside square and path digests.

The settings file hash and `kemap/settings/1` cover the bindings stored with each plant layer. `kemap/plants/1` of a home square covers the `plantOwner` and `plantMask` rows stored in its `things`. The reach file hash in `world.jsonl` covers every `plant` and `back` row, including rectangles and addresses. Both row kinds stay out of the reach digest used by path files.

### Names shared with format 9

Every name that is not in the table above is the same in both formats. The ones next to this format are: `kemap/surface-patch/1`, the SHA-256 of a plant chunk, `prefab-child/1`, `effective-annotations`, `effective-roof/1`, `effective-frame/1`, `effective-world-frame/1`, `water-body-doc/1`, `water-relation/1`, `paint-regions/1`, `scope-request/1`, `scene-scope/1`, `placement-row/3`, `placement-cell/2`, `native-cluster/1`, `terrain-window/1`, `terrain-dependencies/2`.

These have the same name and form but other values, because they take the root of the map in: `scoped/1`, `complete-view/1`, `effective-resources/1`, `foliage-context/1`, `window-foliage-context/1`. In format 10 the world digest stands in the place of the root digest, and the revision in the place of the hash of `map.json`.

`native-root/2`, `surface/1`, `foliage-authored/1`, `native-content/1`, the tile hash and the world hash of `MapDocumentHash` belong to format 9 only.

## 8. Reading safely

**The chain.** `world` holds `map.json`, `models`, the region, reach, places, numbers and ids pages. A region page holds its pieces and plant files. Nothing else is trusted.

For every file, in this order:
1. Build the name from numbers. Open it without following a link. A link, a folder or a device in the place of the file, and a link in the place of `pieces` or `pages`, is `not_a_plain_file`, wherever it leads. The map folder itself may be a link.
2. The stated length is above the limit: `over_limit`. The file has another length: `wrong_length`. Both before a byte is used, and a longer file before one is read.
3. Hash the bytes. A difference is `wrong_hash`.
4. Only then parse. The head must name this format, this map and this square, region or number, else the answer is `other_version`, `other_map` or `other_owner`. The bytes must be the canonical form, else it is `malformed` with the line. A name or a row that stands there twice is not the canonical form.

**A row has the bytes that a save writes for it.** A reader takes each row, and each value in `map.json`, through the types of format 9 and writes it again. Other bytes are `malformed`, so both formats take the same values and one thing has one text.

**Names from a page cannot leave the folder, because pages hold no names.** A number outside its range is `out_of_range` before a name is built.

**The spelling on the disk counts.** A file whose name differs from the built one only in capital letters is `missing`, also on a system that would open it. Otherwise a map could work on one system and be damaged on another.

**A window lies inside the world range of the squares.** One that goes beyond it reads only the squares inside, and what lies wholly beyond has no row, so it is not shown.

**Memory is counted before it is taken.** What goes over the bytes that the caller allows is `over_budget`, and nothing stays taken. When the system has no memory, the answer is `out_of_memory` at every step. Both say something about this moment and nothing about the file. Opening reads `world.jsonl` and `map.json` and no other file. So its memory grows with the number of regions and of name pages, and never with the content of a square.

**Normal, staged, normal.** If the normal file is missing or wrong, try `<name>.<sha256>.new`, then the normal name once more. The second try catches a save that renamed the file in between.

**If a file is still wrong,** read `world.jsonl` again. If its bytes changed, a save ran in between. The answer is then `newer_revision`, and the caller opens the map again. If not, the piece is damaged. A reader without room or memory for this look answers `over_budget` or `out_of_memory` and calls nothing damaged.

| Case | Answer |
|---|---|
| no row for the square | empty |
| not asked for yet | not loaded, its own answer beside empty, missing and damaged |
| piece gone | `missing` |
| a number above its mark, or an old mark of 2^52 or more | `number_refused`, with the number and the square |
| a row names something that does not exist, or a model that the maker of the pages does not have | `missing_target`, with the file, the line and the name of the row, and the name that it looks for. Whoever makes pages finds it, and so does `rebuild`. The reader of a window does not look for it. For a floor or a plant layer in `map.json` there is no line |
| a child of a building or a model names something that does not exist | the map is good, and a window that shows the building says which name is missing |
| cut file | `wrong_length`. `rebuild` finds it as `cut`, by the missing end line |
| piece of another map or another square | `wrong_hash` or `wrong_length`. `rebuild` says `other_map` or `other_owner` |
| piece of an older or newer save, a merge, a hand edit | `wrong_hash` or `wrong_length` |
| page older than its piece | the same, reported at the piece |
| region page wrong | its 64 squares are damaged, never empty |
| a page gives a file a length over its limit | `over_limit` at that file |
| paint stands in another square than the floor that it paints, or in `map.json` although that floor has a square | `other_owner`, with the paint and the floor. Whoever makes pages finds it, and so does `rebuild` |
| `world.jsonl` missing, unreadable or with conflict marks | `rebuild_needed` |
| `map.json` edited by hand | `wrong_length` or `wrong_hash` at `map.json` |
| a model has another box than in `models` | `models_changed`, with its name and the line in `models` |
| `models` names a model that the reader does not have | `missing_target`, with its name and the line in `models` |
| nobody has compared the models | `models_unchecked`. This is no refusal: the map is open and can be read |

- Every answer names the file. When a file that a page names is missing or has other bytes, the answer has the expected length and hash and what was found of them. An answer about a row or a model has the line instead, and the names when they are known. A name that is too long for a refusal stays out.
- **A reader cannot tell a merge from damage.** Both are a wrong hash. The text says so: "Run `rebuild` if you merged or edited. Otherwise take the file from Git."
- **What makes a reach page stale:** a moved or changed thing, which the save handles, or a model with another box, which it cannot see. A reader with the models compares `kemap/model-boxes/1` for every row of `models` before it uses a reach page. Nothing forces it: opening a map and reading a reach page work without that, so whoever reads a window has to ask for the comparison. A reader without models takes the page as it is and says `models_unchecked`. Every map says that after opening, and only a comparison without a difference ends it.
- **That comparison proves the boxes of the models on the page, and no more.** It does not see a model that the map uses and the page does not name, and it does not read the colliders in `kemap/model-solid/1`. A path file compares those itself.
- A reader never lists the folder. A save and `rebuild` do. They name files that do not fit the rule of section 1 and never delete them.

**A load never makes a page again. It refuses, and only `rebuild` writes pages.** The region page is what holds the hashes of its pieces. A load that made it again would accept 64 squares that nobody has checked, and damage would become the new truth without a word. It would also bring the writer, the lock and all models into every game client, and could read thousands of files in the middle of a load. It would save one flush for each page of an edit.

### Where a window differs from format 9

The same window of the same map gives the same in both formats, with these exceptions. Every other difference is a fault.

| What | Why | Right |
|---|---|---|
| The number of plant candidates that were checked, equal or lower here | A window meets only the owners whose rectangle reaches it | both, the plants are the same |
| A floor without a cell has no entry | Format 9 gives it the box of the whole world. Here a window finds a floor by its patches | format 10 |
| Digests that cover the whole map, and with them the name of a plant batch | Here a digest covers what one square or one chunk can read | format 10 |
| The seat of a floor of `map.json` in the gap between its masks | Format 9 asks with one rectangle around all masks of an owner, here each mask of such a floor has its own, so nobody asks for the floor under a mask that lies elsewhere | format 10 |
| A room whose ring covers ground above another patch is found there | The ring has an `in` row, and format 9 names no room at a patch | format 10 |
| A window opens that format 9 refuses because of a limit alone | The limits count what a window takes and not what the map has. What opens in format 9 opens here. A counted number is higher only for a patch that needs a search of its own and for a record that format 9 misses, as the rows below say | format 10 |
| Records and patches whose floor has another transform than the patch that was asked | Format 9 compares them without their transforms, and here every box stands where the thing is. So format 9 can take a moved floor for one that lies under a window, and then it opens one patch less for the same result | format 10 |
| The storeys are those that a loaded record names | Format 9 gives every window all storeys of the map | both, no window reads another one |
| A roof group that no link names and that has no room of a building is in no window | Format 9 shows it at the patches of its rooms, and without a room in every window. It hides nothing, because only a link uses a group. The map keeps it | format 10 |
| A record of a building or an object has the box of the whole, as its row gives it | Format 9 gives it the box of everything else there. A light that hangs on an object outside counts at a place where it does not stand, a wall that reaches beyond the rest is missing at its far end, and where nothing else has a box it is the whole world. There a floor without cells takes every piece of the floor that it paints, and here it takes none | format 10 |
| A window says that it is complete for its area, where format 9 says that it holds the whole world | To know that it holds everything a window would have to count the things of the whole map, and a map folder is never read as a whole. So no window of one says it, not even in a small map | format 10 |
| A window searches around one patch more when a floor with a transform lies near it | Format 9 reads the patches of such a floor where they would lie without the transform, so the search around another floor can bring them along. Here they are found where they are, and need a search of their own. It can also be one patch fewer, when the search around such a floor meets the patch where the floor really stands. The window holds the same | format 10 |
| A window does not search around a patch beside it that format 9 reads for the line of a wall alone | Format 9 has no place for a wall whose lines lie in other patches, so it reads those near the window to find out. Here the row of the wall has its real box. Around every other patch of format 9 a window searches here too, and it holds the same | format 10 |
| A window has a record that format 9 misses | Format 9 finds a record only through the patches that its window reads, and its lists place the lines of a wall without the transforms of the floors. So it misses a wall or stairs on floors with a transform, and every record that lies over the window and touches no ground there: over a place without ground, or a room around the ground of another patch. Here the row of a record has the real box. Every record that touches a window comes with it, whatever lies under it, and a wall or stairs also with every patch that the window holds whole, as in format 9 on floors that stand still. The outline of a room counts with its transform, and a border that it only shares with the window brings nothing. The patch of such a record and the patches that it names come with it for this record alone. A floor that only such records name brings no further patch of its own, because all ground under the window is found already. A point in such a room lies in it, a window with such a record does not say that it is empty, and nothing else differs | format 10 |
| A window lacks paint that touches no cell which it searches on the painted floor | Only when the turn of the floor, the turn of the paint and the angle between them are all no multiple of 90 degrees. Format 9 draws a box around the turned window and a second one around that box, which is larger when floor and paint are turned differently. Such paint can colour only cells outside of the window, on a patch that is drawn whole | format 10 |
| A window does not search around a patch of a floor with a transform that another of its searches reads | Format 9 does not find a wall on such a floor by its place. It reads the patch of the wall and those of its lines for a slot, each in a search of its own. Here the search around the ground under the wall finds it there and reads them already. The window holds the same | format 10 |

## 9. Saving, merging, growing

### What a reader sees while a save stops

`world.jsonl` decides. Four rules hold for every save:
- `map.json` is staged like a piece, because a save can change settings and pieces together.
- Pieces and `map.json` are renamed first, pages last. So an old page still holds the old hash of every piece that waits.
- A save checks each piece that it replaces against the hash that it loaded. A hand edit without `rebuild` changes no page, so nothing else would notice it.
- It reads `world.jsonl` again just before it renames it.

| The save stopped | The reader sees |
|---|---|
| while it wrote `.new` files | the old map. No page names these files |
| by a power cut, after `world` was renamed and before that was on the disk | the old or the new map, whole, because nothing is renamed or deleted before `world` is on the disk |
| after `world` was renamed | the new map. Files that are still staged are found under their `.new` name |
| while it renamed staged files | the new map, through the order normal, staged, normal |
| while it deleted pages that are no longer used | the new map |

After such a stop **a staged file can be the only copy.** A reader reports it: the answer to `open` counts the files that it found staged, and the editor shows "The last save did not finish". A person sees `*.new` in `git status`. The next save or `rebuild` finishes the renames under the lock. Until then nobody should commit or copy the folder.

### What one edit rewrites

Counted by making all files of the map before and after the edit, in a map whose ground fills every square. Each one rewrites the piece that changed, the region page above it and the start page. The rest comes from the squares that the thing reaches: their reach pages, and the region pages that hold the digest of what reaches in.

| Edit | Files | Pieces | Region pages | Reach pages | Start page |
|---|---:|---:|---:|---:|---:|
| a wall away from every border | 3 | 1 | 1 | 0 | 1 |
| a wall or a footprint at a border inside a region | 4 | 1 | 1 | 1 | 1 |
| a footprint at the border of two regions | 6 | 1 | 2 | 2 | 1 |
| a wall that ends in the corner of four regions | 9 | 1 | 4 | 3 | 1 |
| a footprint that fills its square in the corner of four regions | 10 | 1 | 4 | 4 | 1 |
| a floor in `things` whose search box stays inside its square | 3 | 1 | 1 | 0 | 1 |
| the same floor with a turn, which has a row in its own square | 4 | 1 | 1 | 1 | 1 |
| a floor in `things` whose search box reaches the corner of four regions | 9 | 1 | 4 | 3 | 1 |
| the same floor with a turn | 10 | 1 | 4 | 4 | 1 |

**These numbers hold while the thing keeps its home square and its box touches at most four regions.** A box that is shorter than 512 m on both sides never touches more. Two edits of a ceiling of 4 by 4 m that do not keep to it:

- It had a turn and the scale 128 and got the scale 129. Its search box is more than a kilometre long, and the edit changed 34 files: 1 piece, 16 region pages, 16 reach pages and the start page.
- It has a turn and moved from one corner of four regions to another. Both places count then, so the edit changed 22 files: 4 pieces, 8 region pages, 8 reach pages, a page of names and the start page. More change when other things name the floor.

A cell size or pose edit on a painted floor rebuilds every dependent paint row, with the file count set by the distinct reach and region pages that those rows change.

None of the edits in the table changes a page of names or numbers. A new or a removed thing also changes its page of names, and a numbered one its page of numbers. The size of the map plays no part, the start page alone grows with it.

### `rebuild`

It takes the lock and then does this:
1. **Finish the old save.** If `world` names staged files, put `world`, the root folder and both folders on the disk first. Then check the hash of each staged file and rename it, pieces and `map.json` first, pages last. A page can be staged itself, so follow the chain through it. If a normal piece has neither the old nor the new hash, somebody edited it: stop and name both files.
2. **Other staged pieces.** If the whole chain could be read and names none of them, they belong to a save that never counted: name them and stop. `--drop-staged` then deletes them. If the chain could not be read, a staged piece can be the only copy: name it, stop, and refuse `--drop-staged`. A person decides. Staged pages never stop `rebuild`, it writes them again.
3. Read `map.json` and all pieces. Check form, head, limits, and that everything with a position stands in its square.
4. Check that no id and no number is there twice, kept ones too, and that every reference has its target. It names both squares of a double. Check each number against the mark of the square that made it, an old number against `map.json`.
5. Write all pages, `world` last, in the safe order of a save.

It may put the lines of a piece in order again, because a merge can leave them unsorted. **It never changes, adds or drops a row, and it never writes `map.json`.** When it finds an error in step 3 or 4 it writes no page. Renames of step 1 stay, they only finish a save that already counted.

### After a merge in Git

1. Solve conflicts in `map.json` and `pieces/` as in code. For a mark take the larger number. For two new rows in one gap keep both.
2. Conflicts in `pages/` and `world.jsonl` do not matter. Take either side, or delete them.
3. Run `rebuild`, then commit pieces and pages together.

Before step 3 a reader refuses with `rebuild_needed`, or with a wrong hash at the first merged file. It never shows a mixture. Two people who paint the same plant layer get a conflict only where both painted the same chunk, or where both added new chunks in the same gap.

**Known gap, two people who both add objects in the SAME square.** Both take the same next numbers, and both raise the mark in the head of that piece. Git shows a conflict there only when the two marks differ. When both made the same number of objects, the merge is clean. In both cases `rebuild` finds every number twice. It names them and stops, as it must, because game saves hold these numbers. Give one side's objects new numbers by making them again. People who add in different squares no longer meet.

`rebuild --check` writes nothing and is the check for CI. It fails on a wrong hash, a staged file or a page that differs from its pieces.

### Growth to the west and north

- Squares and regions may be negative from the start. Rounding is always down, never toward zero.
- **The origin of a plant layer never moves,** because chunk keys count from it. The raster grows by `firstX` or `firstZ` going down and `width` or `depth` going up by the same number. Chunk -1 then holds the samples -32 to -1. No existing chunk gets another key, and no batch far from the edge gets another name. Today's reader refuses a layer whose first sample is not 0, and the editor that lets a layer grow brings the reading with it.
- `bounds` and `playableBounds` change in `map.json`. They are in the settings digest and in no square and no path digest.

## 10. Worked answers

One small square of the map `e`, square (0,0). The patch has one cell: underlay 1, overlay 2, corner quarter, rotation 1, flags `Blocked` and `FeatherOverlay`, heights 0, 0, 0 and 100. It is only an input for the digests, not a valid map. The same answers stand in `native/tests/fixtures/map/format-10/examples.tsv`, and `worlddata.MapFolderDigests` holds the native code against them.

**`kemap/ground/1`** gives `acbe5a00cd20f0f1ea90546d775cd39f`

```
["kemap/ground/1",[["f","0","0",0,0,1,1,"AQAAAAAAAAA=","AAAAAAAAAAAAAAAAZAAAAA==","RAA=",[],[]]]]
```

**`kemap/solid/1`** gives `e52361fb5c0eacb749ad66b5a2921c60`

```
["kemap/solid/1",[{"id":"door","x":2,"z":0.5,"y":0.25,"yaw":0,"scale":1,"assetId":"tree"}],[],[],[]]
```

**`kemap/water/1`** gives `f25b708b86c81a1430d7c485c7b94b52`

```
["kemap/water/1",[{"id":"pond","surfaceY":0,"medium":"fresh","domain":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"rects":[{"minX":"0","minZ":"0","maxX":"1","maxZ":"1"}],"rings":[]},"covers":[]}],[]]
```

**`kemap/rooms/1`** gives `84b000f00dfca9f67d709994c649e695`

```
["kemap/rooms/1",[["f","0","0",[{"type":"space","id":"yard","kind":1,"parent":null,"aliasOf":null,"domainTags":[],"walls":[],"portals":[],"links":[]},{"type":"strip","id":"w","lowerChain":{"id":"a","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"upperChain":{"id":"b","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"facing":0}]]],[],[],[]]
```

**`kemap/looks/1`** gives `734b2ba0d2acba206871b4c1f416d284`

```
["kemap/looks/1",[["door","door",["door"]]],[],[["f","0","0","w",7]],[["pond","blue"]],[],[],[]]
```

**`kemap/plants/1`** gives `f195359069b9a7dc50a15821122ec2ca`

```
["kemap/plants/1",[[1,-1,0,"5f70bf18a086007016e948b04aed3b82103a36bea41755b6cddfaf10ace3c6ef"]],[],[]]
```

**`kemap/paint/1`** gives `abdac27875151db147b8dac55b33ff41`

```
["kemap/paint/1",[["f","0","0",0,0,1,1,"AQAAAAAAAAA=","AQACAAIBEAA="]]]
```

**`kemap/lights/1`** gives `4da836d5f5e55a99cda4f6021b252aad`

```
["kemap/lights/1",[{"payloadVersion":1,"id":"lamp","owner":null,"position":{"x":1,"y":2,"z":3},"colour":{"x":1,"y":1,"z":1},"intensity":1,"radius":4,"castShadows":false}],[],[]]
```

**`kemap/game/1`** gives `5a9edf493fdf3fbfb3e5d62759c0e2d1`

```
["kemap/game/1",[["door","door",["door"],"2"]],[],[],[],[{"id":"rat","archetypeId":"rat","x":1.5,"z":2,"enabled":true,"tags":[]}],[],[],[],[]]
```

**`kemap/square/1`** gives `f44f99ebdb23de4489540d0c708b6a2f45c48d9b47e16cd0a1a966a199f5797a`

```
["kemap/square/1",0,0,[["ground","acbe5a00cd20f0f1ea90546d775cd39f"],["solid","e52361fb5c0eacb749ad66b5a2921c60"],["water","f25b708b86c81a1430d7c485c7b94b52"],["rooms","84b000f00dfca9f67d709994c649e695"],["looks","734b2ba0d2acba206871b4c1f416d284"],["plants","f195359069b9a7dc50a15821122ec2ca"],["paint","abdac27875151db147b8dac55b33ff41"],["lights","4da836d5f5e55a99cda4f6021b252aad"],["game","5a9edf493fdf3fbfb3e5d62759c0e2d1"]]]
```

**`kemap/region/1`** gives `fca52eda15eb95577e7089be67701c97471a1c1111ded3b1a8031734930c0e0f`

```
["kemap/region/1",0,0,[[0,0,"f44f99ebdb23de4489540d0c708b6a2f45c48d9b47e16cd0a1a966a199f5797a"]]]
```

**`kemap/settings/1`** gives `2e688f2c358f60e689a4ab621c524893dea92eaedf764b9db8a49b0b4d1c951f`

```
["kemap/settings/1",{"id":"e","bounds":{"minX":-64,"minZ":-64,"maxX":64,"maxZ":64},"supportRecipe":"AuthoredBindingsV2","surfaces":[{"id":"f","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native"}],"water":{"media":[{"key":"fresh","kind":"Water","wadeSpeedScale":1}]},"nativeAssets":[]}]
```

**`kemap/world/1`** gives `0d169d45644a0dc79bff3983a5b95e0f2088564904a1e720492f8b93da918684`

```
["kemap/world/1","2e688f2c358f60e689a4ab621c524893dea92eaedf764b9db8a49b0b4d1c951f",[[0,0,"fca52eda15eb95577e7089be67701c97471a1c1111ded3b1a8031734930c0e0f"]]]
```

**`kemap/walk-settings/1`** gives `8ac275c21eed6b5828dd5eb63362d224bb2627711400c41f49385945264b7acf`

```
["kemap/walk-settings/1","AuthoredBindingsV2",null]
```

**`kemap/surface-settings/1`** gives `cf8bb5164865f573697a8fc8a696aa1c2ac36207ed98d1f17a38256e9069591a`

```
["kemap/surface-settings/1",{"id":"f","frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"role":"SupportFloor","presencePolicy":"Native"}]
```

**`kemap/thing/1`** gives `7bc722c6919ed081cdaf6eb0cd196647`

```
["kemap/thing/1","water",{"id":"pond","surfaceY":0,"medium":"fresh","domain":{"frame":{"cellUnitMetres":{"numerator":1,"denominator":1},"heightUnitMetres":{"numerator":1,"denominator":100},"rowDirection":"PositiveZ","datum":"WorldY0"},"rects":[{"minX":"0","minZ":"0","maxX":"1","maxZ":"1"}],"rings":[]},"covers":[]},null]
```

A chain on the ground, a chain that its transform raises by 1 m, and the strip `w` between the two:

**`kemap/thing/1`** gives `5b31e423992253753cfe9392dbb20598`

```
["kemap/thing/1","record",{"type":"chain","id":"a","kind":1,"sourcePatch":null,"vertices":[{"vertex":{"surfaceId":"f","address":{"x":"0","z":"0","d":1}},"heightUnits":0},{"vertex":{"surfaceId":"f","address":{"x":"1","z":"0","d":1}},"heightUnits":0}]},null,[],[]]
```

**`kemap/thing/1`** gives `1f8e6cffabc3beaa0c95f6dfc6a730e9`

```
["kemap/thing/1","record",{"type":"chain","id":"b","kind":1,"sourcePatch":null,"vertices":[{"vertex":{"surfaceId":"f","address":{"x":"0","z":"0","d":1}},"heightUnits":300},{"vertex":{"surfaceId":"f","address":{"x":"1","z":"0","d":1}},"heightUnits":300}]},{"x":0,"y":1,"z":0,"yawRadians":0,"scale":1},[],[]]
```

**`kemap/thing/1`** gives `81d9412f5261b47a5402df469c3e8502`

```
["kemap/thing/1","record",{"type":"strip","id":"w","lowerChain":{"id":"a","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"upperChain":{"id":"b","anchor":{"surfaceId":"f","slotX":"0","slotZ":"0"}},"facing":0},null,["5b31e423992253753cfe9392dbb20598","1f8e6cffabc3beaa0c95f6dfc6a730e9"],[]]
```

**`kemap/reach/1`** gives `432c673ac4cc249cc3bd09c20f6eb46d`

```
["kemap/reach/1",[["water","pond",null,0,0,"7bc722c6919ed081cdaf6eb0cd196647"]]]
```

**`kemap/model-boxes/1`** gives `d8d5aec3072d28e0d11a18c49a6105e0`

```
["kemap/model-boxes/1",0.01,{"min":{"x":-2,"y":0.5,"z":-3},"max":{"x":2,"y":8,"z":3}},null,null,0,[],[]]
```

**`kemap/model-solid/1`** gives `002cfa860a3a4aa87507c9b9e136db54`

```
["kemap/model-solid/1",0.01,"214cae017c0835a4aed3934259ce910ce742a2c4f5deb9474135be0090b71696",[]]
```

**`kemap/foliage-authored/2`** gives `40f5fed0f7b2baaa8ffa331fd01b7944ef3002e18608f63ff1c8b459977625c5`

```
["kemap/foliage-authored/2","2e688f2c358f60e689a4ab621c524893dea92eaedf764b9db8a49b0b4d1c951f",[[0,0,"f195359069b9a7dc50a15821122ec2ca"]]]
```

**`kemap/native-authored/3`** gives `60435f5ed08373229727033daf20e36ed205795a000b48e9f5cb326654cdf03a`

```
{"domain":"kemap/native-authored/3","worldDigest":"0d169d45644a0dc79bff3983a5b95e0f2088564904a1e720492f8b93da918684","effectiveResourcePolicy":"kemap/effective-resources/1","queryPolicyVersion":2,"closure":"0000000000000000000000000000000000000000000000000000000000000000","builderId":"b","builderVersion":1,"optionsHash":"o","resolverVersion":2}
```

**`kemap/foliage-batch/3`** gives `81117237e153660f3bc1c4f1e070cb115c4e86c5ebc50f6c04462d4fa1e5efb3`

```
["kemap/foliage-batch/3","bank",9,0,1,"off-raster","policy|legacy-tile|1|0","raster|-1061158912|-1073741824|1048576000|off"]
```

**`kemap/water-medium/1`** is the name, one zero byte, then `{"key":"fresh","kind":"Water","wadeSpeedScale":1}`. It gives `c34b8ddcf64b62451871b10af3ca73a712baf6aca050b0e845e6e7fa084805bd`.

**Raster part of `/3`** for the layer `bank` of `shore`: chunk (0,0) gives `raster|-1061158912|-1073741824|1048576000|0|0|33|15`, chunk (1,0) gives `raster|-1061158912|-1073741824|1048576000|32|0|39|15`. The answer above is a whole batch off the raster. Whole batches with plants stand in `scene-foliage-kernel.tsv`.

**Plant file** of map `e`, layer 1 `bank`, region (-1,0), one empty chunk (-1,0): 1,504 bytes, SHA-256 `9bbf3bc7ef15f4dc4df19884f742a3e58d217b60b5274b9260510ae27ffa6f5d`.

**Numbers:**

| Square | Count | Number |
|---|---:|---:|
| (-32768,-32768) | 1 | 4503599627370497 |
| (-1,0) | 1 | 6755365081317377 |
| (0,0) | 5 | 6755433800794117 |
| (32767,32767) | 1,048,575 | 9007199254740991 |

**Prefab** answers for `kemap/model-boxes/1` and `kemap/model-solid/1` stand in `native/tests/fixtures/map/format-10/rooms/pages/models.jsonl`, for `house`.

**Whole maps** in `native/tests/fixtures/map/format-10/`:

| Map | Revision | World digest |
|---|---|---|
| cave | `2ff561e392e0a10ef2a8e6ec64d3070578da470f6a2463ccd21b6b5625296f25` | `812082f36ac9b1222cc520dbab466e92778174765857fd7ed9132e2bdd4b5bed` |
| fence | `4914436af3d2e9b9a6fb29848b2e90f03f06b2d326988620568ba3351264c6e8` | `1aa9bfe986296f4aae75a14a4f2bc9a0bd339ba858e2731317f94c62bcfb22b6` |
| lamp | `a3af031eeddd4c7ae0f7a094a553bc9f74e5b5858425109cdf23f32db2d670ca` | `cac2a9741c56478eadde4c1ccadd6099e72c2125111d4d674065b1c4047dd620` |
| ledge | `55807fb037ebe5537e58a66b9bc4103403e330eeb0e4272f2812fad252d9c7f5` | `1ec65426ca00d5a891dc43b2f388d0edd7035b0f6e020a97949fa1803686afb5` |
| river | `d1682a887791a2ef208d253fd7f95a28cb555c79c15c41f78b2cf5c5ea5866bb` | `fc9aa534efe8395841754e5a363f1d076f6178e88d785494c65f9017147ab036` |
| rooms | `1ca356b6c298344874f3412e68dcf29938376ce7bac3e6bfc0d6eef3e44d8e50` | `f42a2ed1f83fd26a8b6571ba4258a7cd8a671dcef0f286361785df0850fc5272` |
| shore | `ba3c8e5be91a37f50f6e0f663c6644e9e44320be59fe965e11b5a61e302674aa` | `2f97d5972853c51a27294def1462d2f94b77638182c075fdc178149c452631be` |
| stacked | `460918e68aa856b250d67da6ea3bf9c9f3af38c98df4efb940e393a10fe48e1a` | `12d8ec6d776614cbaa0f5fd90d7edbe162a008646551c4562d66450f0f36d341` |
| wing | `004d8380193766e1559c500c52a61ebf437f734eabe79a67cdb28ccc6209073f` | `92ef6b02b78d53054159ec1ff7e1edbf478ad961ac6049126b2b1584a50b4a68` |
| yard | `187a56317df6565b45a61ed6813871d70edb8574873c675d8ea74844cb0cd549` | `c69312698cf306897b7151b354a3331a5a4871eeb2adedc80facf29a053243e4` |
