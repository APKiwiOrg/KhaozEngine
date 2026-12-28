import base64
import json
import struct
import sys
import zlib
from pathlib import Path


def png(red, green=0, blue=0):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    pixel = b"\x00" + bytes((red, green, blue, 255))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(pixel, 9)) + chunk(b"IEND", b""))


def data_uri(media, payload):
    return f"data:{media};base64," + base64.b64encode(payload).decode()


class Model:
    def __init__(self):
        self.data = bytearray()
        self.views = []
        self.accessors = []
        self.images = []
        self.textures = []
        self.materials = []
        self.primitives = []
        self.extensions = set()
        self.position = self.accessor(5126, "VEC3", "fff", [(0, 0, 0), (1, 0, 0), (0, 1, 0)],
                                      {"min": [0, 0, 0], "max": [1, 1, 0]})

    def view(self, payload):
        self.data.extend(bytes(-len(self.data) % 4))
        self.views.append({"buffer": 0, "byteOffset": len(self.data), "byteLength": len(payload)})
        self.data.extend(payload)
        return len(self.views) - 1

    def accessor(self, component, shape, fmt, rows, extra=None):
        payload = b"".join(struct.pack("<" + fmt, *row) for row in rows)
        self.accessors.append({"bufferView": self.view(payload), "componentType": component, "type": shape,
                               "count": len(rows), **(extra or {})})
        return len(self.accessors) - 1

    def image(self, entry):
        self.images.append(entry)
        return len(self.images) - 1

    def viewed(self, payload, media="image/png"):
        return self.image({"bufferView": self.view(payload), "mimeType": media})

    def texture(self, source=None, **overrides):
        entry = {} if source is None else {"source": source}
        for name, image in overrides.items():
            extension = {"dds": "MSFT_texture_dds", "webp": "EXT_texture_webp", "ktx2": "KHR_texture_basisu"}[name]
            self.extensions.add(extension)
            entry.setdefault("extensions", {})[extension] = {} if image is None else {"source": image}
        self.textures.append(entry)
        return len(self.textures) - 1

    def material(self, base=None, normal=None, mr=None, emissive=None, factor=None, strength=None, mode=None,
                 cutoff=None, pbr=True):
        entry = {}
        if pbr:
            entry["pbrMetallicRoughness"] = {}
            if base is not None:
                entry["pbrMetallicRoughness"]["baseColorTexture"] = {"index": base}
            if mr is not None:
                entry["pbrMetallicRoughness"]["metallicRoughnessTexture"] = {"index": mr}
        if normal is not None:
            entry["normalTexture"] = {"index": normal}
        if emissive is not None:
            entry["emissiveTexture"] = {"index": emissive}
        if factor is not None:
            entry["emissiveFactor"] = factor
        if strength is not None:
            self.extensions.add("KHR_materials_emissive_strength")
            entry["extensions"] = {"KHR_materials_emissive_strength": {"emissiveStrength": strength}}
        if mode is not None:
            entry["alphaMode"] = mode
        if cutoff is not None:
            entry["alphaCutoff"] = cutoff
        self.materials.append(entry)
        return len(self.materials) - 1

    def primitive(self, material=None, attributes=None):
        entry = {"attributes": attributes or {"POSITION": self.position}}
        if material is not None:
            entry["material"] = material
        self.primitives.append(entry)

    def write(self, folder, name, nodes=None, skins=None, meshes=None, roots=(0,)):
        root = {"asset": {"version": "2.0"}, "scene": 0, "scenes": [{"nodes": list(roots)}],
                "nodes": nodes or [{"mesh": 0}],
                "meshes": [{"primitives": part} for part in meshes or [self.primitives]],
                "buffers": [{"byteLength": len(self.data)}], "bufferViews": self.views, "accessors": self.accessors}
        for key, rows in (("images", self.images), ("textures", self.textures), ("materials", self.materials),
                          ("skins", skins)):
            if rows:
                root[key] = rows
        if self.extensions:
            root["extensionsUsed"] = sorted(self.extensions)
        text = json.dumps(root, separators=(",", ":")).encode()
        text += b" " * (-len(text) % 4)
        data = bytes(self.data) + bytes(-len(self.data) % 4)
        length = 12 + 8 + len(text) + 8 + len(data)
        (folder / (name + ".glb")).write_bytes(
            struct.pack("<4sIIII", b"glTF", 2, length, len(text), 0x4E4F534A) + text
            + struct.pack("<II", len(data), 0x004E4942) + data)


# Every texture names another image, so the image a material ends up with tells which of its sources was asked.
def overrides(folder):
    model = Model()
    images = [model.viewed(png(i)) for i in range(11)]
    textures = [model.texture(images[0]),
                model.texture(images[0], dds=images[1]),
                model.texture(images[0], webp=images[2]),
                model.texture(images[0], ktx2=images[3]),
                model.texture(images[0], dds=images[4], webp=images[5], ktx2=images[6]),
                model.texture(images[0], webp=images[7], ktx2=images[8]),
                model.texture(images[9], dds=None),
                model.texture(dds=images[10]),
                model.texture()]
    model.primitive(model.material(base=textures[0], normal=textures[1], mr=textures[2], emissive=textures[3],
                                   factor=[1, 1, 1]))
    for texture in textures[1:]:
        model.primitive(model.material(base=texture))
    model.write(folder, "material-overrides")


def channels(folder):
    model = Model()
    base, normal, mr, emissive = (model.texture(model.viewed(png(0, i))) for i in range(1, 5))
    every = dict(base=base, normal=normal, mr=mr, emissive=emissive)
    for material in (dict(every, factor=[0, 0, 0]),
                     dict(every, factor=[0.5, 0.25, 0.1], strength=2.5),
                     dict(every, factor=[1, 1, 1], strength=0),
                     dict(every, factor=[-0.0, 0, 0]),
                     dict(normal=normal, emissive=emissive, factor=[0.1, 0.2, 0.3], pbr=False),
                     dict(),
                     dict(base=base, mode="MASK", cutoff=0),
                     dict(base=base, mode="BLEND", cutoff=0),
                     dict(base=base, mode="BLEND"),
                     dict(base=base, mode="MASK", cutoff=0.25),
                     dict(base=base, mode="OPAQUE", cutoff=0.7),
                     dict(factor=[0.1, 0.2, 0.3], strength=3.3)):
        model.primitive(model.material(**material))
    model.primitive()
    model.write(folder, "material-channels")


def single(folder):
    model = Model()
    base = model.texture(model.viewed(png(0, 0, 1)))
    emissive = model.texture(model.viewed(png(0, 0, 2)))
    first_used = model.texture(model.viewed(png(0, 0, 3)))
    model.material()
    model.material(emissive=emissive, factor=[0, 0, 0])
    model.material(base=base)
    model.material(base=first_used)
    model.primitive(3)
    model.primitive(0)
    model.write(folder, "material-single")


def untextured(folder):
    model = Model()
    model.material(mode="MASK", cutoff=0.125)
    model.material(mode="MASK", cutoff=0.75)
    model.primitive()
    model.primitive(1)
    model.write(folder, "material-untextured")


def images(folder):
    files = folder / "files"
    files.mkdir(exist_ok=True)
    (folder / "material-texture.png").write_bytes(png(1, 1))
    (files / "wood a.png").write_bytes(png(1, 2))
    model = Model()
    both_data = model.view(png(1, 3))
    both_file = model.view(png(1, 4))
    entries = [{"bufferView": model.view(png(1, 5)), "mimeType": "image/png"},
               {"uri": data_uri("image/png", png(1, 6))},
               {"uri": data_uri("application/octet-stream", png(1, 7))},
               {"bufferView": both_data, "mimeType": "image/png", "uri": data_uri("image/png", png(1, 8))},
               {"bufferView": both_file, "mimeType": "image/png", "uri": "material-texture.png"},
               {"uri": "files/wood%20a.png"},
               {"uri": "../textures/white-pixel.png"},
               {"uri": "files/../material-texture.png"}]
    for entry in entries:
        model.primitive(model.material(base=model.texture(model.image(entry))))
    model.write(folder, "material-images")


def ktx2(width=8, height=4, depth=0, scheme=0, length=48):
    identifier = bytes((0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A))
    header = identifier + struct.pack("<9I", 0, 1, width, height, depth, 0, 1, 1, scheme & 0xFFFFFFFF)
    return header[:length]


# Strict loading refuses this model, so the list records what the loader's own rule says of each image.
def invalid(folder):
    model = Model()
    start = b"\x89PNG\r\n\x1a\n\x00\x00\x00\x00"
    contents = [b"hello world!!", start[:11], start, b"DDS " + bytes(8), b"RIFF\x00\x00\x00\x00WEBP",
                b"RIFF\x00\x00\x00\x00WAVE", b"\xff\xd8" + bytes(10), b"\xff\xd8" + bytes(9), ktx2(),
                ktx2(width=6), ktx2(height=0), ktx2(width=0x80000000), ktx2(depth=1), ktx2(scheme=3),
                ktx2(scheme=-1), ktx2(length=47)]
    entries = [{"bufferView": model.view(content), "mimeType": "image/png"} for content in contents]
    entries.append({"uri": "data:application/octet-stream;base64,"})
    for entry in entries:
        model.primitive(model.material(base=model.texture(model.image(entry))))
    model.write(folder, "material-invalid")


def skinned(folder):
    model = Model()
    joints = model.accessor(5121, "VEC4", "BBBB", [(0, 0, 0, 0)] * 3)
    weights = model.accessor(5126, "VEC4", "ffff", [(1, 0, 0, 0)] * 3)
    rigged = {"POSITION": model.position, "JOINTS_0": joints, "WEIGHTS_0": weights}
    first, second, third = (model.material(base=model.texture(model.viewed(png(2, i)))) for i in range(3))
    model.primitive(first)
    model.primitive(third, rigged)
    model.primitive(second, rigged)
    model.write(folder, "material-skinned", nodes=[{"mesh": 1, "skin": 0, "children": [1]}, {}, {"mesh": 0}],
                skins=[{"joints": [1]}], meshes=[model.primitives[:1], model.primitives[1:]], roots=(0, 2))


def main(folder):
    folder.mkdir(parents=True, exist_ok=True)
    for build in (overrides, channels, single, untextured, images, invalid, skinned):
        build(folder)


if __name__ == "__main__":
    main(Path(sys.argv[1]))
