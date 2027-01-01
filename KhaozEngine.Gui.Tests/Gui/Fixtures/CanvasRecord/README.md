# Canvas row records

These fixtures show the native canvas submission from the public widgets on an
inert device. Groups and rows are ordered. Tabs separate fields. Float values
are eight lowercase hexadecimal digits containing the IEEE 754 binary32 bits.
Text is four hexadecimal digits per UTF-16 code unit. Picture and font
references use authored names and atlas positions in place of runtime handles.

Set `KE_UI_RECORD_RENEW` to this directory and run the canvas record tests in
Release to renew the packed answers. A renewal writes the answers and reports
a failing test. Rebuild and run without the variable to verify the new files.

The reader record uses `ReaderInputs.json.gz`, a catalogue of files taken
from the existing reader tests. Each case names its registered folders
and content-addressed blobs. A blob can contain raw text, bytes, or the
bundled default font with the stated number of extra zero bytes.
`Reader.txt.gz` starts with a dictionary of tab-separated answer lines
followed by the line `cases`. Each case header is followed by zero-based
dictionary references in answer order. Float fields use the same bit format
as the canvas rows.
