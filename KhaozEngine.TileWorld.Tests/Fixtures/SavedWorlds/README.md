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
  `written` was replaced, `left` was not touched, `deleted` is gone. Every file gets an old time before the save, so the
  clock has no say.
- A step that loads says the world hash, and whether the loaded world saves to the same files.
- `refused by the system` stands for a failed write or delete. Windows and Unix throw different types for the same
  obstacle, and the writer treats them the same.
- `walks.tsv` has one digest for each step of a walk, over all its rows.
- A case that a system cannot build stays open there. Linux locks a single file only for an administrator, and an
  administrator on Unix cannot be kept out of a folder.

## A test fails

The message names the first rows with both answers. A saved world that changed is a fault until somebody decides
otherwise. If the change is meant, add its rows to `wanted.tsv`. A wanted row whose answers do not come fails as well, so
the list cannot go stale. `no answer` stands for a row that one side does not have.

Never write a `<group>.tsv` with the engine of this checkout. A new script needs an answer of the frozen engine, so the
scripts use only what both engines have in public: they compile in the test project of that commit too.
