"""Builds THIRD-PARTY-NOTICES.md (summary) and src/Licenses/ALL-LICENSES.txt (every licence in full,
embedded in the app and shown from Help > Third-party licences) from src/Fonts/fonts.json.

Run after tools/fetch_fonts.py:  py -3 tools/build_notices.py
"""
import json, os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FONTS = os.path.join(ROOT, "src", "Fonts")
LIC = os.path.join(ROOT, "src", "Licenses")
cat = json.load(open(os.path.join(FONTS, "fonts.json"), encoding="utf-8"))

NAMES = {"OFL-1.1": "SIL Open Font License 1.1", "Apache-2.0": "Apache License 2.0", "UFL-1.0": "Ubuntu Font Licence 1.0",
         "MIT": "MIT", "ISC": "ISC", "CC-BY-4.0 + OFL-1.1": "Icons CC BY 4.0, font OFL 1.1"}

md = ["# Third-party notices", "",
      "D.Orlo's PDF Markup Pro is MIT licensed (see [LICENSE](LICENSE)). It includes the software, fonts and icon sets below.",
      "Every licence text is included in full in [src/Licenses/ALL-LICENSES.txt](src/Licenses/ALL-LICENSES.txt), which is built into the app",
      "(**Help → Third-party licenses**) and shipped in the download .zip.", "",
      "## PDFium (PDF engine)", "",
      "- Copyright © 2014 The PDFium Authors; parts © Foxit Software",
      "- License: BSD-3-Clause and Apache-2.0 (see [src/Licenses/PDFium.txt](src/Licenses/PDFium.txt))",
      "- <https://pdfium.googlesource.com/pdfium/>", "",
      "PDFium reads, draws and changes the PDF files. PDFium itself includes FreeType (FreeType License), libjpeg-turbo (IJG / BSD-3-Clause),",
      "zlib (zlib License), Little CMS (MIT), OpenJPEG (BSD-2-Clause), libpng (libpng License) and Abseil (Apache-2.0).", "",
      "## pdfium-binaries", "",
      "- Copyright © 2014-2025 Benoit Blanchon",
      "- License: MIT (build scripts), Apache-2.0 (NuGet package)",
      "- <https://github.com/bblanchon/pdfium-binaries>", "",
      "Prebuilt PDFium for Windows, used through the `bblanchon.PDFium.Win32` package.", "",
      "## .NET and WPF", "",
      "- Copyright © .NET Foundation and Contributors",
      "- License: MIT",
      "- <https://github.com/dotnet/runtime>, <https://github.com/dotnet/wpf>", "",
      "The release `.exe` is self-contained and includes the .NET runtime under the MIT license.", "",
      "## Fonts", "",
      "All bundled fonts are free to use, embed in PDFs and redistribute. Each font's name, copyright and licence are listed below. Fonts that come with Windows are **not** bundled; the app uses them from your PC.", "",
      "| Font | Use | License | Source |", "|---|---|---|---|"]

full = ["D.Orlo's PDF Markup Pro - third-party licences", "=" * 46, "",
        "This file contains the full licence text for everything bundled with the app.", ""]

def section(title, path):
    full.extend(["", "#" * 78, "# " + title, "#" * 78, "", open(path, encoding="utf-8").read().strip(), ""])

section("PDFium (BSD-3-Clause / Apache-2.0)", os.path.join(LIC, "PDFium.txt"))
section("pdfium-binaries (MIT)", os.path.join(LIC, "pdfium-binaries.txt"))

for f in cat["families"]:
    use = {"Script": "Signatures & handwriting", "Barcode": "Barcodes"}.get(f["category"], "Matching fonts (" + f["category"].lower() + ")")
    md.append(f"| {f['family']} | {use} | {NAMES.get(f['license'], f['license'])} | <{f['source']}> |")
    section(f"Font: {f['family']} ({f['license']})", os.path.join(FONTS, f["licenseFile"]))

md += ["", "## Icon sets", "",
       "Icons are drawn into the PDF as shapes (the icon font itself is not embedded in your PDFs).", "",
       "| Icon set | Icons | License | Source |", "|---|---|---|---|"]
for ref in cat["iconSets"]:
    s = json.load(open(os.path.join(FONTS, ref["file"]), encoding="utf-8"))
    md.append(f"| {s['title']} {s.get('version', '').replace('master', '')} | {len(s['icons']):,} | {NAMES.get(s['license'], s['license'])} | <{s['source']}> |")
    section(f"Icons: {s['title']} ({s['license']})", os.path.join(FONTS, s["licenseFile"]))

md += ["", "**Font Awesome Free** by Fonticons, Inc. (<https://fontawesome.com>): icons licensed under CC BY 4.0",
       "(<https://creativecommons.org/licenses/by/4.0/>), font under the SIL OFL 1.1. Brand icons are not included.", "",
       "**Material Icons** by Google, Apache License 2.0.", "",
       "Icons from Windows' own symbol fonts (Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol and Emoji, Wingdings, Webdings, Symbol) are",
       "used from your PC and are not bundled.", ""]

open(os.path.join(ROOT, "THIRD-PARTY-NOTICES.md"), "w", encoding="utf-8", newline="\n").write("\n".join(md))
open(os.path.join(LIC, "ALL-LICENSES.txt"), "w", encoding="utf-8", newline="\r\n").write("\n".join(full))
print("fonts", len(cat["families"]), "icon sets", len(cat["iconSets"]))
