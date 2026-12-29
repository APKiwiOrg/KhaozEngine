# What the frozen engine saves

These files are the answers of the engine at commit `128af6ef210b8dc60dd45ecfe1af01b4328b5a00`, the last one before
tile worlds moved into C++. `SavedWorldJudgeTests` runs the scripts in `TileWorld/Saves/Scripts` with the engine of this
checkout and compares every file of every save with them.

| File | Content |
|---|---|
| `<group>.tsv` | One group of scripts. A row is a key and an answer |
| `small/` | The bytes of one small world and one prefab, so that a person can read a difference |
| `wanted.tsv` | Differences that a change is meant to make: key, answer of the frozen engine, answer of this one |

## Rows

- `<group>/<case>/<step>` says `saved`, or how the save was refused: type, reason and members, never the message.
- `<group>/<case>/<step>/<file>` says what became of the file, its length and its SHA-256. `new` was not there before,
  `written` was replaced, `left` was not touched, `deleted` is gone. Every path gets an old time of its own before the
  save, so the clock has no say, and a file that got the name of another one counts as written.
- `<step>/` says `no folder` or `empty folder` when a save leaves nothing at all.
- A step that loads says the world hash and whether the loaded world saves to the same files. Setup saves and the
  save after loading have their own rows.
- `refused by the system` stands for a failed write or delete. Windows and Unix throw different types for the same
  obstacle, and the writer treats them the same.
- `walks.tsv` has one digest for each step of a walk, over all its rows.
- `walk-divergences.tsv` records the first step where each affected walk leaves the frozen answers.
  Every earlier step matches its frozen digest and the listed step must differ. That step must be a
  confirmed undo, redo or refusal. For every step of every walk, a separate state list checks replay
  and refusals against the remembered stack position. It uses canonical C# region content and ignores
  the manifest's advancing allocator. From the listed step onward the C# witness verifies every
  finished region and manifest.
- A script that breaks off answers `script stopped`, which fails the test even where the frozen engine said the same.

## Open cases

A case that a system cannot build stays open there. The test knows the list of each system and fails when it is another
one, and it writes the open cases to its output.

| Case | Open |
|---|---|
| Two of `stopped` with one locked file | On Linux, where only an administrator can lock a file |
| Three of `stopped` with a closed folder | For an administrator on Unix, whom no folder keeps out |
| `saving/over a manifest/that nobody may read` | For an administrator on Unix, and on Windows |
| `saving/rights of a new file` | On Windows, which has no such rights |
| `saving/a folder that is a link` | On Windows without administrator rights, which a link needs there |

One rule has no row at all. A save that deletes a file and then renames the new one into its place leaves the same files
as a save that replaces it in one step. Only a process that dies between the two shows the difference, so that rule needs
a test that kills the process.

## A test fails

The message names the first rows with both answers. A saved world that changed is a fault until somebody decides
otherwise. If the change is meant, add its rows to `wanted.tsv`. A wanted row whose answers do not come fails as well, so
the list cannot go stale. `no answer` stands for a row that one side does not have. A comment above each entry says why it
is wanted.

A file that every finished save of a world is meant to leave, such as a lock file, has one line for all of them:

```
*/<name> <tab> no answer <tab> empty file
```

The rule checks the exact file at the root of each observed world folder in save order. It expects an empty file,
`new` after the first save and `left` after later saves. A script can mark a late refusal that must leave the file.
The comparison removes the checked rows before calculating walk digests.

Never write a `<group>.tsv` with the engine of this checkout. A new script needs an answer of the frozen engine, so the
scripts use only what both engines have in public: they compile in the test project of that commit too.

The judge runs the save scripts against the native writer. The `versioned-wanted/` tables record the
pre-switch answer, the native answer and the reason for each difference. The Windows overrides are in
`versioned-wanted-windows/`. Applying the pre-switch answers to the observed rows must still yield
the frozen digests and the recorded pre-switch allowances.

A test-only C# encoder checks changed world files and retained regions that differ from the frozen answer.
The judge rejects rewrites of verified, unchanged regions in a save without force. A reused hand-formatted
region keeps its raw bytes and is checked by its canonical content. An unreadable manifest left by a
refused save is recorded as `left unreadable`.

Set `KE_P3B_JUDGE_ROWS` to a diagnostics folder to export the observed deltas for each group. The export leaves
the comparisons and the frozen fixtures in place.
