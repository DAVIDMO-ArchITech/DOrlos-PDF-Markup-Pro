"""Download the free fonts bundled with D.Orlo's PDF Markup Pro and prepare them.

Run with any Python that has fontTools installed:

    python -I tools/fetch_fonts.py <cache-folder>

What it does
  * Matching, script and barcode fonts come from the Google Fonts repository
    (github.com/google/fonts). Variable fonts are turned into static Regular,
    Bold, Italic and Bold Italic TrueType files, because a PDF embeds one face.
  * Icon fonts come from their official npm packages (Font Awesome Free 6,
    Tabler, Phosphor, Bootstrap Icons, Lucide) and from Google's
    material-design-icons repository (Material Icons).
  * Fonts that ship with Windows are never bundled - the app uses them from
    the system.
  * Writes src/Fonts/fonts.json (catalog), src/Fonts/icons/<set>.json (icon
    names, code points, tags, categories) and src/Fonts/licenses/*.txt.

Set GH_TOKEN to a GitHub token to avoid the anonymous API rate limit.
"""
import io
import json
import os
import re
import sys
import tarfile
import urllib.request

from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "src", "Fonts")
CACHE = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(ROOT, ".fontcache"))

# (Google Fonts folder, family, category, PDF font names it stands in for)
# Names are matched after lower-casing and removing spaces, hyphens and the style suffix.
TEXT = [
    ("sourcesans3", "Source Sans 3", "Sans", ["myriad", "myriadpro", "myriadset", "frutiger", "frutigerlt", "segoeui"]),
    ("sourceserif4", "Source Serif 4", "Serif", ["minion", "minionpro", "utopia", "adobetextpro"]),
    ("ebgaramond", "EB Garamond", "Serif", ["garamond", "agaramond", "agaramondpro", "adobegaramond", "adobegaramondpro", "garamondpremrpro", "itcgaramond", "sabon", "stempelgaramond"]),
    ("librebaskerville", "Libre Baskerville", "Serif", ["baskerville", "baskervillemt", "newbaskerville", "itcnewbaskerville", "baskervilleoldface"]),
    ("librecaslontext", "Libre Caslon Text", "Serif", ["caslon", "adobecaslon", "adobecaslonpro", "acaslonpro", "bigcaslon"]),
    ("librebodoni", "Libre Bodoni", "Serif", ["bodoni", "bodonimt", "bodoni72", "bauerbodoni"]),
    ("playfairdisplay", "Playfair Display", "Serif", ["didot", "hoeflertext", "bodonims"]),
    ("ptserif", "PT Serif", "Serif", ["ptserif", "charter", "bitstreamcharter"]),
    ("notoserif", "Noto Serif", "Serif", ["notoserif", "droidserif", "dejavuserif"]),
    ("ibmplexserif", "IBM Plex Serif", "Serif", ["ibmplexserif"]),
    ("robotoslab", "Roboto Slab", "Serif", ["robotoslab", "rockwell", "memphis", "clarendon", "museoslab"]),
    ("jost", "Jost", "Sans", ["futura", "futurapt", "futurabt", "futurastd", "centurygothic", "avantgarde", "itcavantgarde", "avantgardegothic"]),
    ("librefranklin", "Libre Franklin", "Sans", ["franklingothic", "franklingothicbook", "franklingothicdemi", "itcfranklingothic", "franklingothicstd"]),
    ("archivonarrow", "Archivo Narrow", "Sans", ["arialnarrow", "helveticanarrow", "helveticacondensed", "helveticaneuecondensed", "universcondensed"]),
    ("cabin", "Cabin", "Sans", ["gillsans", "gillsansmt", "gillsansstd", "johnston"]),
    ("roboto", "Roboto", "Sans", ["roboto", "univers", "akzidenzgrotesk"]),
    ("opensans", "Open Sans", "Sans", ["opensans", "droidsans"]),
    ("lato", "Lato", "Sans", ["lato"]),
    ("montserrat", "Montserrat", "Sans", ["montserrat", "gotham", "proximanova"]),
    ("poppins", "Poppins", "Sans", ["poppins", "brandongrotesque"]),
    ("inter", "Inter", "Sans", ["inter", "sfpro", "sfprotext", "sfprodisplay", "sfui", "sfuitext", "sfns", "helveticaneue"]),
    ("nunitosans", "Nunito Sans", "Sans", ["nunitosans", "avenir", "avenirnext", "avenirnextltpro", "avenirlt"]),
    ("ptsans", "PT Sans", "Sans", ["ptsans", "myriadweb"]),
    ("raleway", "Raleway", "Sans", ["raleway"]),
    ("worksans", "Work Sans", "Sans", ["worksans"]),
    ("firasans", "Fira Sans", "Sans", ["firasans", "metaplus", "ffmeta", "ffmetapro"]),
    ("ibmplexsans", "IBM Plex Sans", "Sans", ["ibmplexsans"]),
    ("dmsans", "DM Sans", "Sans", ["dmsans"]),
    ("notosans", "Noto Sans", "Sans", ["notosans", "dejavusans", "verasans", "bitstreamverasans", "liberationsans"]),
    ("oswald", "Oswald", "Sans", ["oswald", "bebas", "bebasneue", "leaguegothic", "alternategothic", "tradegothic"]),
    ("ibmplexmono", "IBM Plex Mono", "Mono", ["ibmplexmono"]),
    ("jetbrainsmono", "JetBrains Mono", "Mono", ["jetbrainsmono", "menlo", "monaco", "sfmono", "dejavusansmono", "sourcecodepro", "andalemono"]),
    ("courierprime", "Courier Prime", "Mono", ["courierprime", "courierfinaldraft", "americantypewriter"]),
]
SCRIPT = [
    ("dancingscript", "Dancing Script"), ("greatvibes", "Great Vibes"), ("caveat", "Caveat"),
    ("pacifico", "Pacifico"), ("satisfy", "Satisfy"), ("sacramento", "Sacramento"),
    ("allura", "Allura"), ("alexbrush", "Alex Brush"), ("homemadeapple", "Homemade Apple"),
    ("indieflower", "Indie Flower"), ("permanentmarker", "Permanent Marker"),
]
BARCODE = [
    ("librebarcode39", "Libre Barcode 39"), ("librebarcode39text", "Libre Barcode 39 Text"),
    ("librebarcode128", "Libre Barcode 128"), ("librebarcode128text", "Libre Barcode 128 Text"),
    ("librebarcodeean13text", "Libre Barcode EAN13 Text"),
]
STYLES = {"regular": (400, False), "bold": (700, False), "italic": (400, True), "bolditalic": (700, True)}
STYLE_NAMES = {"regular": "Regular", "bold": "Bold", "italic": "Italic", "bolditalic": "Bold Italic"}


def get(url, headers=None):
    name = re.sub(r"[^A-Za-z0-9._-]+", "_", url)[-150:]
    path = os.path.join(CACHE, name)
    if os.path.exists(path):
        with open(path, "rb") as f:
            return f.read()
    req = urllib.request.Request(url, headers={"User-Agent": "font-fetch", **(headers or {})})
    with urllib.request.urlopen(req, timeout=120) as r:
        data = r.read()
    with open(path, "wb") as f:
        f.write(data)
    return data


def gh_list(folder):
    hdr = {"Accept": "application/vnd.github+json"}
    if os.environ.get("GH_TOKEN"):
        hdr["Authorization"] = "Bearer " + os.environ["GH_TOKEN"]
    for lic in ("ofl", "apache", "ufl"):
        try:
            items = json.loads(get(f"https://api.github.com/repos/google/fonts/contents/{lic}/{folder}", hdr))
            return lic, items
        except urllib.error.HTTPError as e:
            if e.code != 404:
                raise
    raise SystemExit(f"not found in google/fonts: {folder}")


def set_names(font, family, style_key):
    """Give a static face clean names so Windows/WPF and PDF readers see Family + Style."""
    sub = STYLE_NAMES[style_key]
    weight, italic = STYLES[style_key]
    ps = (family.replace(" ", "") + "-" + sub.replace(" ", ""))
    name = font["name"]
    for rec in list(name.names):
        if rec.nameID in (1, 2, 3, 4, 6, 16, 17, 21, 22, 25):
            name.removeNames(nameID=rec.nameID)
    for nid, val in ((1, family), (2, sub), (3, ps), (4, f"{family} {sub}"), (6, ps)):
        name.setName(val, nid, 3, 1, 0x409)
        name.setName(val, nid, 1, 0, 0)
    os2 = font["OS/2"]
    os2.usWeightClass = weight
    sel = os2.fsSelection & ~0b1100001  # clear italic, bold, regular
    if italic:
        sel |= 1
    if weight >= 700:
        sel |= 1 << 5
    if not italic and weight < 700:
        sel |= 1 << 6
    os2.fsSelection = sel
    font["head"].macStyle = (1 if weight >= 700 else 0) | (2 if italic else 0)
    if "STAT" in font:
        del font["STAT"]


def make_static(data, family, style_key, is_var):
    font = TTFont(io.BytesIO(data))
    if is_var:
        weight, _ = STYLES[style_key]
        loc = {}
        for a in font["fvar"].axes:
            if a.axisTag == "wght":
                loc["wght"] = max(a.minValue, min(a.maxValue, weight))
            else:
                loc[a.axisTag] = a.defaultValue
        font = instancer.instantiateVariableFont(font, loc, inplace=False)
    set_names(font, family, style_key)
    for t in ("DSIG", "hdmx", "LTSH", "VDMX"):
        if t in font:
            del font[t]
    out = io.BytesIO()
    font.save(out)
    return out.getvalue()


def pick_faces(items):
    """Return {style_key: (download_url, is_variable)} for the .ttf files in a folder."""
    ttfs = [i for i in items if i["name"].lower().endswith(".ttf")]
    faces = {}
    var = [i for i in ttfs if "[" in i["name"]]
    if var:
        roman = [i for i in var if "italic" not in i["name"].lower()]
        ital = [i for i in var if "italic" in i["name"].lower()]
        if roman:
            faces["regular"] = faces["bold"] = (roman[0]["download_url"], True)
        if ital:
            faces["italic"] = faces["bolditalic"] = (ital[0]["download_url"], True)
    by = {}
    for i in ttfs:
        if "[" in i["name"]:
            continue
        m = re.search(r"-([A-Za-z]+)\.ttf$", i["name"])
        by[(m.group(1) if m else "Regular").lower()] = i["download_url"]
    for key, names in (("regular", ["regular", "book", "roman"]), ("bold", ["bold"]),
                       ("italic", ["italic"]), ("bolditalic", ["bolditalic"])):
        if key not in faces:
            for n in names:
                if n in by:
                    faces[key] = (by[n], False)
                    break
    if "regular" not in faces and len(ttfs) == 1:
        faces["regular"] = (ttfs[0]["download_url"], "[" in ttfs[0]["name"])
    return faces


def license_of(lic, items):
    for i in items:
        if i["name"].upper() in ("OFL.TXT", "LICENSE.TXT", "UFL.TXT"):
            return get(i["download_url"]).decode("utf-8", "replace")
    return ""


def fetch_family(folder, family, category, matches, styles):
    lic, items = gh_list(folder)
    faces = pick_faces(items)
    entry = {"family": family, "category": category, "matches": matches,
             "license": {"ofl": "OFL-1.1", "apache": "Apache-2.0", "ufl": "UFL-1.0"}[lic],
             "source": f"https://github.com/google/fonts/tree/main/{lic}/{folder}", "files": {}}
    base = family.replace(" ", "")
    for key in styles:
        if key not in faces:
            continue
        url, is_var = faces[key]
        data = make_static(get(url), family, key, is_var)
        rel = f"text/{base}-{STYLE_NAMES[key].replace(' ', '')}.ttf"
        with open(os.path.join(OUT, rel), "wb") as f:
            f.write(data)
        entry["files"][key] = rel
    text = license_of(lic, items)
    if text:
        with open(os.path.join(OUT, "licenses", base + ".txt"), "w", encoding="utf-8") as f:
            f.write(text)
        entry["licenseFile"] = f"licenses/{base}.txt"
    print(f"  {family}: {', '.join(entry['files'])}")
    return entry


# ---------------------------------------------------------------- icon fonts

def npm(pkg, version="latest"):
    meta = json.loads(get(f"https://registry.npmjs.org/{pkg.replace('/', '%2f')}"))
    if version == "latest":
        version = meta["dist-tags"]["latest"]
    elif version.endswith(".x"):
        major = version[:-2] + "."
        version = sorted((v for v in meta["versions"] if v.startswith(major) and "-" not in v),
                         key=lambda s: tuple(int(p) for p in s.split(".")))[-1]
    data = get(meta["versions"][version]["dist"]["tarball"])
    tar = tarfile.open(fileobj=io.BytesIO(data))
    return version, (lambda name: tar.extractfile("package/" + name).read())


def font_family_name(data):
    f = TTFont(io.BytesIO(data))
    return f["name"].getDebugName(1), f


def write_icon_set(key, title, font_bytes, license_id, license_text, source, version, icons, note=""):
    family, font = font_family_name(font_bytes)
    cmap = font.getBestCmap()
    icons = [i for i in icons if i[1] in cmap]
    seen, uniq = set(), []
    for i in sorted(icons, key=lambda i: i[0]):
        if i[0] not in seen:
            seen.add(i[0])
            uniq.append(i)
    out = io.BytesIO()
    font.flavor = None
    font.save(out)
    with open(os.path.join(OUT, "icons", key + ".ttf"), "wb") as f:
        f.write(out.getvalue())
    with open(os.path.join(OUT, "licenses", "icons-" + key + ".txt"), "w", encoding="utf-8") as f:
        f.write(license_text)
    with open(os.path.join(OUT, "icons", key + ".json"), "w", encoding="utf-8") as f:
        json.dump({"key": key, "title": title, "family": family, "font": f"icons/{key}.ttf",
                   "license": license_id, "licenseFile": f"licenses/icons-{key}.txt",
                   "source": source, "version": version, "note": note,
                   "icons": [[n, c, " ".join(str(x) for x in t if x), g] for n, c, t, g in uniq]},
                  f, ensure_ascii=False, separators=(",", ":"))
    print(f"  {title}: {len(uniq)} icons, family '{family}'")
    return {"key": key, "title": title, "file": f"icons/{key}.json"}


def parse_fa_categories(text):
    cats, cur, label = {}, None, None
    for line in text.splitlines():
        if re.match(r"^[a-z0-9-]+:\s*$", line):
            cur = line[:-1].strip()
            label = None
        elif line.strip().startswith("label:") and cur:
            label = line.split(":", 1)[1].strip().strip("'\"")
        elif re.match(r"^\s+- [a-z0-9-]+\s*$", line) and cur:
            cats.setdefault(line.strip()[2:], label or cur)
    return cats


def icons_fontawesome():
    version, rd = npm("@fortawesome/fontawesome-free", "6.x")
    meta = json.loads(rd("metadata/icon-families.json"))
    cats = parse_fa_categories(rd("metadata/categories.yml").decode())
    lic = rd("LICENSE.txt").decode()
    out = []
    for style, fname, title in (("solid", "fa-solid-900.ttf", "Font Awesome (solid)"),
                                ("regular", "fa-regular-400.ttf", "Font Awesome (outline)")):
        icons = []
        for name, m in meta.items():
            free = m.get("familyStylesByLicense", {}).get("free", [])
            if not any(fs.get("family") == "classic" and fs.get("style") == style for fs in free):
                continue
            terms = [t for t in m.get("search", {}).get("terms", []) if isinstance(t, str)]
            icons.append((name, int(m["unicode"], 16), [m.get("label", "")] + terms, cats.get(name, "")))
        out.append(write_icon_set("fontawesome-" + style, title, rd("webfonts/" + fname), "OFL-1.1 (font), CC BY 4.0 (icons)",
                                  lic, "https://fontawesome.com", version, icons,
                                  "Font Awesome Free by Fonticons, Inc. - https://fontawesome.com - icons CC BY 4.0"))
    return out


def icons_material():
    base = "https://raw.githubusercontent.com/google/material-design-icons/master/font/"
    font = get(base + "MaterialIcons-Regular.ttf")
    icons = []
    for line in get(base + "MaterialIcons-Regular.codepoints").decode().splitlines():
        if line.strip():
            n, c = line.split()
            icons.append((n, int(c, 16), [n.replace("_", " ")], ""))
    lic = get("https://raw.githubusercontent.com/google/material-design-icons/master/LICENSE").decode()
    return write_icon_set("material", "Material Icons", font, "Apache-2.0", lic,
                          "https://github.com/google/material-design-icons", "master", icons)


def icons_tabler():
    version, rd = npm("@tabler/icons-webfont")
    _, rd_meta = npm("@tabler/icons")
    meta = json.loads(rd_meta("icons.json"))
    icons = []
    for name, m in meta.items():
        u = m.get("styles", {}).get("outline", {}).get("unicode")
        if u:
            icons.append((name, int(u, 16), [name.replace("-", " ")] + m.get("tags", []), m.get("category", "")))
    return write_icon_set("tabler", "Tabler Icons", rd("dist/fonts/tabler-icons.ttf"), "MIT", rd("LICENSE").decode(),
                          "https://tabler.io/icons", version, icons)


def icons_phosphor():
    version, rd = npm("@phosphor-icons/web")
    out = []
    for folder, fname, key, title in (("regular", "Phosphor.ttf", "phosphor", "Phosphor"),
                                      ("fill", "Phosphor-Fill.ttf", "phosphor-fill", "Phosphor (filled)")):
        sel = json.loads(rd(f"src/{folder}/selection.json"))
        icons = []
        for i in sel["icons"]:
            p = i["properties"]
            name = p["name"].removesuffix("-fill")
            icons.append((name, p["code"], [name.replace("-", " ")] + (i["icon"].get("tags") or []), ""))
        out.append(write_icon_set(key, title, rd(f"src/{folder}/{fname}"), "MIT", rd("LICENSE").decode(),
                                  "https://phosphoricons.com", version, icons))
    return out


def icons_bootstrap():
    version, rd = npm("bootstrap-icons")
    meta = json.loads(rd("font/bootstrap-icons.json"))
    icons = [(n, c, [n.replace("-", " ")], "") for n, c in meta.items()]
    return write_icon_set("bootstrap", "Bootstrap Icons", rd("font/fonts/bootstrap-icons.woff"), "MIT",
                          rd("LICENSE").decode(), "https://icons.getbootstrap.com", version, icons)


def icons_lucide():
    version, rd = npm("lucide-static")
    info = json.loads(rd("font/info.json"))
    tags = json.loads(rd("tags.json"))
    icons = []
    for name, m in info.items():
        code = int(m["encodedCode"].lstrip("\\"), 16)
        icons.append((name, code, [name.replace("-", " ")] + tags.get(name, []), ""))
    return write_icon_set("lucide", "Lucide", rd("font/lucide.ttf"), "ISC", rd("LICENSE").decode(),
                          "https://lucide.dev", version, icons)


def main():
    os.makedirs(CACHE, exist_ok=True)
    for d in ("text", "icons", "licenses"):
        os.makedirs(os.path.join(OUT, d), exist_ok=True)
    catalog = {"families": [], "iconSets": []}
    print("Matching fonts")
    for folder, family, cat, matches in TEXT:
        catalog["families"].append(fetch_family(folder, family, cat, matches, list(STYLES)))
    print("Script & handwriting")
    for folder, family in SCRIPT:
        catalog["families"].append(fetch_family(folder, family, "Script", [], ["regular"]))
    print("Barcodes")
    for folder, family in BARCODE:
        catalog["families"].append(fetch_family(folder, family, "Barcode", [], ["regular"]))
    print("Icon fonts")
    for fn in (icons_fontawesome, icons_material, icons_tabler, icons_phosphor, icons_bootstrap, icons_lucide):
        r = fn()
        catalog["iconSets"] += r if isinstance(r, list) else [r]
    with open(os.path.join(OUT, "fonts.json"), "w", encoding="utf-8") as f:
        json.dump(catalog, f, ensure_ascii=False, indent=1)
    total = sum(os.path.getsize(os.path.join(dp, n)) for dp, _, ns in os.walk(OUT) for n in ns)
    print(f"Done: {total / 1e6:.1f} MB in {OUT}")


if __name__ == "__main__":
    main()
