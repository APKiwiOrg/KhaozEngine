# Writes the hashes of the name and the content of each file in one piece of the inputs, without a break between them.
file(STRINGS "identity/${PIECE}.files" names ENCODING UTF-8)
set(hashes "")
foreach(name IN LISTS names)
    string(SHA256 path "${name}")
    file(SHA256 "${ROOT}/${name}" content)
    string(APPEND hashes "${path}${content}")
endforeach()
# Leaves an equal file alone, so nothing after it runs.
file(CONFIGURE OUTPUT "identity/${PIECE}.hashes" CONTENT "${hashes}" @ONLY)
