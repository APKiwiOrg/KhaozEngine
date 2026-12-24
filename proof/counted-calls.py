"""Write a counting wrapper for every Vulkan call that creates, allocates, destroys or frees an object."""

import re
import sys

COMMAND = re.compile(r"VKAPI_ATTR (\w+)\s+VKAPI_CALL (vk(?:Create|Allocate|Destroy|Free)\w+)\((.*?)\);", re.S)
# Written by hand in the driver, or answered by the loader alone.
OTHER = {"vkCreateInstance", "vkDestroyInstance", "vkCreateDevice", "vkDestroyDevice", "vkCreateDisplayModeKHR"}
# Fills a structure of handles. No backend here uses it, so the count refuses it.
UNSUPPORTED = {"vkCreatePipelineBinariesKHR"}
VENDOR = re.compile(r"(?:KHR|EXT|NVX|NV|AMD|ARM)$")
POOLS = {"CommandBuffer": ("CommandPool", "pAllocateInfo->commandPool", "pAllocateInfo->commandBufferCount"),
         "DescriptorSet": ("DescriptorPool", "pAllocateInfo->descriptorPool", "pAllocateInfo->descriptorSetCount")}


def kind(name):
    return VENDOR.sub("", re.search(r"Vk(\w+)", name)[1])


def wrapper(result, command, text):
    params = [" ".join(part.split()) for part in text.split(",")]
    names = [re.search(r"(\w+)$", part)[1] for part in params]
    owner = kind(params[0])
    if owner not in ("Device", "Instance"):
        raise SystemExit(f"{command} belongs to a {owner}")
    call = f"real_{command}({', '.join(names)})"
    head = f"static PFN_{command} real_{command};\nstatic VKAPI_ATTR {result} VKAPI_CALL count_{command}({', '.join(params)}) {{\n"
    note = f'"{owner}", HANDLE({names[0]})'
    if command.startswith(("vkCreate", "vkAllocate")):
        made = kind(params[-1])
        pool, handle, count = POOLS.get(made, (None, "0", None))
        count = count or next((name for name in names if name in ("createInfoCount", "swapchainCount")), "1")
        pool, handle = (f'"{pool}"', f"HANDLE({handle})") if pool else ("NULL", "0")
        # Only the calls that make several objects can leave some of them behind with an error.
        kept = "1" if count == "createInfoCount" else "result >= 0"
        return head + (f"    const VkResult result = {call};\n    if ({kept})\n        for (uint32_t i = 0; i < {count}; ++i)\n"
                       f'            created({note}, "{made}", "{command}", HANDLE({names[-1]}[i]), {pool}, {handle});\n'
                       "    return result;\n}\n")
    several = next((name for name in names if name.endswith("Count")), None)
    target = params[2 if several is None else -1] if len(params) > 3 else params[1]
    name = re.search(r"(\w+)$", target)[1]
    ended = f'destroyed({note}, "{kind(target)}", "{command}", HANDLE({name}{"[i]" if several else ""}));'
    body = f"    for (uint32_t i = 0; i < {several}; ++i)\n        {ended}\n" if several else f"    {ended}\n"
    handle = "" if several else f"HANDLE({name}) != 0 && "
    drop = f'    if ({handle}dropped({note}, "{command}"))\n        return{"" if result == "void" else " VK_SUCCESS"};\n'
    return head + drop + body + (f"    {call};\n" if result == "void" else f"    return {call};\n") + "}\n"


def main():
    calls = [found for found in COMMAND.findall(open(sys.argv[1], encoding="utf-8").read()) if found[1] not in OTHER]
    print("\n".join(wrapper(*call) for call in calls if call[1] not in UNSUPPORTED))
    print("static PFN_vkVoidFunction replace_counted(PFN_vkVoidFunction found, const char *name) {")
    for _, command, _ in calls:
        if command in UNSUPPORTED:
            print(f'    if (strcmp(name, "{command}") == 0)\n        return NULL;')
        else:
            print(f'    REPLACE("{command}", real_{command}, count_{command})')
    print("    return found;\n}")


main()
