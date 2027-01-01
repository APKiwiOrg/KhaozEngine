# Canvas row records

These fixtures show the native canvas submission from the public widgets on an
inert device. Groups and rows are ordered. Tabs separate fields. Float values
are eight lowercase hexadecimal digits containing the IEEE 754 binary32 bits.
Text is four hexadecimal digits per UTF-16 code unit. Picture and font
references use authored names and atlas positions in place of runtime handles.

Set `KE_UI_RECORD_RENEW` to this directory and run the canvas record tests in
Release to renew the packed answers. A renewal writes the answers and reports
a failing test. Rebuild and run without the variable to verify the new files.
