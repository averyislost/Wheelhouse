"""Generate Wheelhouse's iPod model list from iOpenPod's catalog.

The model list is ported from iOpenPod (GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod),
src/device_registry/data/catalog.py at commit a03fa8d44f1d90c7281723aa54321c08608937fe.

Usage:
    python -I make_ipod_catalog.py <path to iOpenPod's catalog.py> <output .cs>

catalog.py is read as text and parsed with the standard `ast` module. It is never imported, executed or
compiled: a small evaluator below understands only the handful of shapes catalog.py uses (literals, the
_artwork_format / _artwork_formats / _capabilities / replace / _suffixes / _identity / _usb_product helpers,
`tuple(... for x in (...))`, `A * B`, Enum.MEMBER). Anything else stops the script with a message naming it.
"""
import ast
import re
import sys

COMMIT = "a03fa8d44f1d90c7281723aa54321c08608937fe"

# (iOpenPod family, iOpenPod generation) -> Wheelhouse IpodGeneration member.
GENERATIONS = {
    ("iPod", "1st Gen"): "Ipod1",
    ("iPod", "2nd Gen"): "Ipod2",
    ("iPod", "3rd Gen"): "Ipod3",
    ("iPod", "4th Gen (mono)"): "Ipod4",
    ("iPod", "4th Gen (photo)"): "Ipod4Photo",
    ("iPod", "4th Gen (color)"): "Ipod4Color",
    ("iPod", "5th Gen"): "Video5",
    ("iPod", "5.5th Gen"): "Video55",
    ("iPod Classic", "6th Gen"): "Classic6",
    ("iPod Classic", "6.5th Gen"): "Classic65",
    ("iPod Classic", "7th Gen"): "Classic7",
    ("iPod Mini", "1st Gen"): "Mini1",
    ("iPod Mini", "2nd Gen"): "Mini2",
    ("iPod Nano", "1st Gen"): "Nano1",
    ("iPod Nano", "2nd Gen"): "Nano2",
    ("iPod Nano", "3rd Gen"): "Nano3",
    ("iPod Nano", "4th Gen"): "Nano4",
    ("iPod Nano", "5th Gen"): "Nano5",
    ("iPod Nano", "6th Gen"): "Nano6",
    ("iPod Nano", "7th Gen"): "Nano7",
}
CHECKSUMS = {
    "DatabaseChecksum.NONE": "None",
    "DatabaseChecksum.HASH58": "Hash58",
    "DatabaseChecksum.HASH72": "Hash72",
    "DatabaseChecksum.HASHAB": "HashAB",
}
PIXEL_FORMATS = {
    "ArtworkPixelFormat.RGB565_LE": "Rgb565Le",
    "ArtworkPixelFormat.RGB565_BE": "Rgb565Be",
    "ArtworkPixelFormat.RGB565_BE_90": "Rgb565Be90",
    "ArtworkPixelFormat.UYVY_FIELDS": "Uyvy",
    "ArtworkPixelFormat.I420_LE": "I420Le",
}
ENUM_CLASSES = {"DatabaseChecksum", "ArtworkPixelFormat", "ArtworkUsage", "ConnectionMode", "FeatureSupport"}


def fail(message):
    sys.exit(f"make_ipod_catalog: {message} (catalog.py at {COMMIT}); extend the generator for this shape")


class Catalog:
    """Evaluates the few expression shapes catalog.py uses. Never runs any of its code."""

    def __init__(self, text):
        self.tree = ast.parse(text)
        self.assignments = {}
        self.functions = {}
        for node in self.tree.body:
            if isinstance(node, ast.Assign):
                for target in node.targets:
                    if isinstance(target, ast.Name):
                        self.assignments[target.id] = node.value
            elif isinstance(node, ast.AnnAssign) and isinstance(node.target, ast.Name) and node.value is not None:
                self.assignments[node.target.id] = node.value
            elif isinstance(node, ast.FunctionDef):
                self.functions[node.name] = node
        self.cache = {}

    # --- module-level names -------------------------------------------------------------------------------
    def name(self, name):
        if name not in self.cache:
            if name not in self.assignments:
                fail(f"{name} not found")
            self.cache[name] = self.eval(self.assignments[name], {}, name)
        return self.cache[name]

    def defaults(self, function):
        """A helper function's default argument values, read from its signature."""
        node = self.functions.get(function)
        if node is None:
            fail(f"function {function} not found")
        result = {}
        positional = node.args.args
        for arg, default in zip(positional[len(positional) - len(node.args.defaults):], node.args.defaults):
            result[arg.arg] = default
        for arg, default in zip(node.args.kwonlyargs, node.args.kw_defaults):
            if default is not None:
                result[arg.arg] = default
        return result, [a.arg for a in positional]

    # --- expressions --------------------------------------------------------------------------------------
    def eval(self, node, env, where):
        if isinstance(node, ast.Constant):
            return node.value
        if isinstance(node, ast.Tuple) or isinstance(node, ast.List):
            items = []
            for element in node.elts:
                if isinstance(element, ast.Starred):
                    items.extend(self.eval(element.value, env, where))
                else:
                    items.append(self.eval(element, env, where))
            return tuple(items)
        if isinstance(node, ast.Dict):
            return {self.eval(k, env, where): self.eval(v, env, where) for k, v in zip(node.keys, node.values)}
        if isinstance(node, ast.Name):
            return env[node.id] if node.id in env else self.name(node.id)
        if isinstance(node, ast.Attribute):
            if isinstance(node.value, ast.Name) and node.value.id in ENUM_CLASSES:
                return f"{node.value.id}.{node.attr}"
            value = self.eval(node.value, env, where)
            if isinstance(value, dict) and node.attr in value:
                return value[node.attr]
            fail(f"{where}: can't read .{node.attr}")
        if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Mult):
            return self.eval(node.left, env, where) * self.eval(node.right, env, where)
        if isinstance(node, ast.Call) and isinstance(node.func, ast.Name):
            return self.call(node, env, where)
        fail(f"{where}: unsupported expression {type(node).__name__}")

    def args(self, node, env, where):
        positional = []
        for a in node.args:
            if isinstance(a, ast.Starred):
                positional.extend(self.eval(a.value, env, where))
            else:
                positional.append(self.eval(a, env, where))
        return positional

    def call(self, node, env, where):
        fn = node.func.id
        if fn == "_artwork_format":
            defaults, names = self.defaults(fn)
            values = dict(zip(names, self.args(node, env, where)))
            for k in node.keywords:
                values[k.arg] = self.eval(k.value, env, where)
            for k, d in defaults.items():
                values.setdefault(k, self.eval(d, env, where))
            return {"kind": "format", **values}
        if fn in ("_artwork_formats", "_chapter_formats"):
            table = self.name("_ARTWORK_FORMATS_BY_ID")
            return tuple(table[i] for i in self.args(node, env, where))
        if fn == "_capabilities":
            return self.capabilities(node, env, where)
        if fn == "replace":
            base = self.eval(node.args[0], env, where)
            if not isinstance(base, dict):
                fail(f"{where}: replace() on something that isn't a table row")
            result = dict(base)
            for k in node.keywords:
                if k.arg in ("database", "artwork") or k.arg in base and not isinstance(base[k.arg], dict):
                    result[k.arg] = self.eval(k.value, env, where)
                # Other fields (genius, audio, extras) don't matter to Wheelhouse: left unevaluated.
            return result
        if fn == "_suffixes":
            mapping = self.eval(node.args[0], env, where)
            return tuple(mapping.items())
        if fn == "_identity":
            family, generation = self.args(node, env, where)
            return (family, generation)
        if fn == "_usb_product":
            values = self.args(node, env, where)
            return {"kind": "usb", "product_id": values[0], "mode": values[1], "identities": tuple(values[2:])}
        if fn == "tuple" and len(node.args) == 1 and isinstance(node.args[0], ast.GeneratorExp):
            gen = node.args[0]
            if len(gen.generators) != 1 or gen.generators[0].ifs or not isinstance(gen.generators[0].target, ast.Name):
                fail(f"{where}: unsupported generator")
            comp = gen.generators[0]
            return tuple(self.eval(gen.elt, {**env, comp.target.id: item}, where)
                         for item in self.eval(comp.iter, env, where))
        fail(f"{where}: unsupported call {fn}()")

    def capabilities(self, node, env, where):
        if node.args:
            fail(f"{where}: _capabilities() with positional arguments")
        defaults, _ = self.defaults("_capabilities")
        given = {k.arg: k.value for k in node.keywords}
        wanted = ("cover_formats", "checksum", "database_version", "music_directories", "database_limit",
                  "compressed_database", "sqlite_database", "sparse_artwork", "artwork_root_value",
                  "include_auxiliary_image_records", "podcasts")
        values = {}
        for key in wanted:
            source = given.get(key, defaults.get(key))
            if source is None:
                fail(f"{where}: _capabilities() has no value for {key}")
            values[key] = self.eval(source, env, where)
        return {
            "kind": "capabilities",
            "artwork": {"kind": "artwork", "cover_formats": values["cover_formats"], "sparse": values["sparse_artwork"],
                        "root": values["artwork_root_value"], "auxiliary": values["include_auxiliary_image_records"]},
            "podcasts": values["podcasts"],
            "database": {
                "kind": "database",
                "checksum": values["checksum"],
                "binary_version": values["database_version"],
                "music_directory_count": values["music_directories"],
                "max_database_bytes": values["database_limit"],
                "supports_compressed_database": values["compressed_database"],
                "uses_sqlite_database": values["sqlite_database"],
            },
        }


# --- C# output ----------------------------------------------------------------------------------------------
def cs(text):
    return "null" if text is None else '"' + str(text).replace("\\", "\\\\").replace('"', '\\"') + '"'


def generation(family, gen):
    key = (family, gen)
    if key not in GENERATIONS:
        fail(f"unmapped generation {family!r} {gen!r}")
    return "IpodGeneration." + GENERATIONS[key]


def capacity_gb(text):
    m = re.fullmatch(r"(\d+)GB", text)
    if not m:
        fail(f"unexpected capacity {text!r}")
    return int(m.group(1))


def cover_format(f):
    pixel = f["pixel_format"]
    if pixel not in PIXEL_FORMATS:
        fail(f"unmapped pixel format {pixel}")
    return (f"new IthmbFormat({f['format_id']}, {f['width']}, {f['height']}, {f['row_bytes']}, "
            f"IthmbPixelFormat.{PIXEL_FORMATS[pixel]})")


def capability_row(gen, caps):
    db = caps["database"]
    if db["checksum"] not in CHECKSUMS:
        fail(f"unmapped checksum {db['checksum']}")
    covers = caps["artwork"]["cover_formats"]
    for f in covers:
        if f["usage"] != "ArtworkUsage.COVER":
            fail(f"{gen}: a cover format has usage {f['usage']}")
    cover_text = "[" + ", ".join(cover_format(f) for f in covers) + "]"
    art = caps["artwork"]
    options = "".join(text for wanted, text in (
        (art["sparse"], ", SharedCovers: true"), (art["root"] != 6, f", ArtworkRoot: {art['root']}"),
        (not art["auxiliary"], ", ExtraCoverRecord: false"), (not caps["podcasts"], ", Podcasts: false")) if wanted)
    compressed = "true" if db["supports_compressed_database"] or db["uses_sqlite_database"] else "false"
    return (f"        [{gen}] = new(IpodChecksum.{CHECKSUMS[db['checksum']]}, 0x{db['binary_version']:02X}, "
            f"{db['music_directory_count']},\n            {cover_text},\n"
            f"            {compressed}, {db['max_database_bytes']}{options}),")


def main(source, output):
    catalog = Catalog(open(source, encoding="utf-8").read())
    for required in ("_MODEL_ROWS", "_SERIAL_SUFFIXES", "_USB_PRODUCTS", "_ARTWORK_FORMATS_BY_ID",
                     "_CAPABILITIES_BY_IDENTITY"):
        if required not in catalog.assignments:
            fail(f"{required} not found")
    rows = catalog.name("_MODEL_ROWS")
    suffixes = catalog.name("_SERIAL_SUFFIXES")
    usb = catalog.name("_USB_PRODUCTS")
    capabilities = catalog.name("_CAPABILITIES_BY_IDENTITY")

    known_models = set()
    lines = [
        "// <auto-generated>",
        "// Generated by tests/tools/make_ipod_catalog.py from iOpenPod's src/device_registry/data/catalog.py",
        f"// (iOpenPod, GPL-3.0-or-later, https://github.com/TheRealSavi/iOpenPod) at commit {COMMIT}.",
        "// Do not edit by hand: change the generator and run it again.",
        "// </auto-generated>",
        "using Wheelhouse.IPod.ArtworkDb;",
        "",
        "namespace Wheelhouse.IPod.Models;",
        "",
        "public static partial class IpodModelCatalog",
        "{",
        "    /// <summary>iOpenPod's _MODEL_ROWS, in its order.</summary>",
        "    private static readonly IpodModel[] ModelRows =",
        "    [",
    ]
    for model, family, gen, capacity, finish in rows:
        known_models.add(model)
        lines.append(f"        new({cs(model)}, {generation(family, gen)}, {capacity_gb(capacity)}, {cs(finish)}),")
    lines += ["    ];", "",
              "    /// <summary>iOpenPod's _SERIAL_SUFFIXES: the last 3 or 4 characters of a serial number → model number.</summary>",
              "    private static readonly (string Suffix, string ModelNumber)[] SerialSuffixes =", "    ["]
    for suffix, model in suffixes:
        if model not in known_models:
            fail(f"serial suffix {suffix} points to unknown model {model}")
        lines.append(f"        ({cs(suffix)}, {cs(model)}),")
    lines += ["    ];", "",
              "    /// <summary>iOpenPod's _USB_PRODUCTS (Apple vendor id 0x05AC): product id, recovery mode, possible generations.</summary>",
              "    private static readonly (int ProductId, bool Recovery, IpodGeneration[] Generations)[] UsbProducts =", "    ["]
    for product in usb:
        if product["mode"] not in ("ConnectionMode.NORMAL", "ConnectionMode.RECOVERY"):
            fail(f"USB 0x{product['product_id']:04X} has mode {product['mode']}")
        recovery = "true" if product["mode"] == "ConnectionMode.RECOVERY" else "false"
        gens = ", ".join(generation(f, g) for f, g in product["identities"])
        lines.append(f"        (0x{product['product_id']:04X}, {recovery}, [{gens}]),")
    lines += ["    ];", "",
              "    /// <summary>iOpenPod's _CAPABILITIES_BY_IDENTITY: the database and cover-art values for each generation.</summary>",
              "    private static readonly Dictionary<IpodGeneration, IpodCapabilities> CapabilityRows = new()", "    {"]
    for (family, gen), caps in capabilities.items():
        lines.append(capability_row(generation(family, gen), caps))
    lines += ["    };", "}", ""]
    with open(output, "w", encoding="utf-8", newline="\r\n") as f:
        f.write("\n".join(lines))
    print(f"{len(rows)} models, {len(suffixes)} serial suffixes, {len(usb)} USB ids, "
          f"{len(capabilities)} generations -> {output}")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
