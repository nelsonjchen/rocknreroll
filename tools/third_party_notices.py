# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Write csgame/Licenses/THIRD-PARTY-NOTICES.txt: the license notices for
everything the app ships besides REROLL's own files. Also write
csgame/Host/Render/THIRD-PARTY-NOTICES.md, for that folder's code alone.

  uv run tools/third_party_notices.py          # write the file
  uv run tools/third_party_notices.py --check  # fail if it is out of date
  uv run tools/third_party_notices.py --source "ADDRESS"  # for an app with your own changes, whose source is there

The public source tree ships the finished file, and --check only says so there:
it needs the source of every crate, and the release's own library versions.

Sources, all local (no network):
- Godot Engine's own MIT notice (the engine's bundled components are shown in
  the app from the engine itself: Settings -> About -> Licenses).
- MoltenVK (Apache-2.0), which Godot's Mac template contains but the engine's own list leaves out, and cereal
  (BSD-3-Clause) inside it: their licence texts are in csgame/Licenses/sources.
- The .NET runtime the export bundles: LICENSE.TXT and THIRD-PARTY-NOTICES.TXT
  from the NuGet runtime pack for csgame's target framework.
- Unity's built-in shaders, Post Processing v1, KinoObscurance and ACES, which code in csgame/Host/Render follows:
  their licence texts, unchanged, in csgame/Licenses/sources.
- Every NuGet package in csgame's restore graph that the export copies
  (package metadata: authors, copyright, license expression or file).
- pl_mpeg (native/rerollcore/third_party/pl_mpeg.h, MIT).
- SciPy (with upfirdn and Cephes in it), NumPy, Python's difflib and the other projects that code in csgame/Import
  follows: IMPORT_FOLLOWED, with their licence texts, unchanged, in csgame/Licenses/sources.
- UnityPy (MIT), whose class database csgame/Import's Unity class layouts come from, and whose code two files there follow.
- The DualSense tutorial picture (CC BY 4.0, csgame/Art/TutorialDualSense/ATTRIBUTION.md).
- The Godot logo in the start picture (CC BY 4.0, csgame/Art/Splash/ATTRIBUTION.md).
- Cleanroll (LGPL-3.0-only, the cleanroll submodule, ../cleanroll or ../katamari-sim) and the Rust crates in its
  Cargo.lock that the library build can link, read from the local cargo
  registry, plus the Rust standard library.
- This app's own license (LICENSE, GPL-3.0-only), and the MIT one of csgame/Shim and csgame/Host/Render.
"""
import argparse
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
# Cleanroll's checkout: the submodule, or a folder beside this one under its public or its private name.
# KATAMARI_SIM_DIR names another one; set it from a worktree.
SIM = Path(os.environ.get("KATAMARI_SIM_DIR") or next(
    (p for p in (ROOT / "cleanroll", ROOT.parent / "cleanroll", ROOT.parent / "katamari-sim") if (p / "Cargo.lock").is_file()), ROOT / "cleanroll"))
OUT = ROOT / "csgame/Licenses/THIRD-PARTY-NOTICES.txt"
RENDER_OUT = ROOT / "csgame/Host/Render/THIRD-PARTY-NOTICES.md"
NUGET = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")
REGISTRY = Path(os.environ.get("CARGO_HOME") or Path.home() / ".cargo") / "registry/src"
# Crates this Mac never built (Cleanroll builds on Linux) can be unpacked here
# from their crates.io .crate files instead.
EXTRA_CRATES = ROOT / "local/research/crates"
# Only the private checkout has recovered.patch (tools/public_export.py).
PUBLIC_TREE = not (ROOT / "csgame/patches/recovered.patch").is_file()

# Packages in the restore graph that never reach the app: build-time
# analyzers and generators, and the editor-only Godot assembly.
NOT_SHIPPED = {"godot.sourcegenerators", "godotsharpeditor", "microsoft.codeanalysis.analyzers"}
# Cleanroll's optional crates, for its test tools (vector-tools) and checkpoints (native-checkpoint): the library build has neither.
NOT_IN_LIBRARY = {"zstd", "bincode"}

COPYRIGHT = "Copyright (C) 2026 Nelson Chen"  # the port's and Cleanroll's

MIT = """Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE."""

# Zstandard's LICENSE. Cleanroll's library build doesn't need the zstd crate, so a cargo cache may lack it.
ZSTANDARD = """BSD License

For Zstandard software

Copyright (c) Meta Platforms, Inc. and affiliates. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

 * Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

 * Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

 * Neither the name Facebook, nor Meta, nor the names of its contributors may
   be used to endorse or promote products derived from this software without
   specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE."""

SOURCE = "https://github.com/nelsonjchen/rocknreroll"


def source_texts(other):
    """Where the source of the app and of its Cleanroll is: the release's own, or the address that --source gives for a changed app."""
    if other:
        code = f"The complete source code of this version is free to download at\n{other}."
        return code, code + "\nThe source of the Cleanroll used here is there too."
    code = f"The complete source code of this version is free to download at\n{SOURCE}, tag v0.1.0."
    return code, code + """
Cleanroll is that repository's "cleanroll" folder: a Git submodule, which names
the exact version used here, of https://github.com/nelsonjchen/cleanroll."""


# Code in csgame/Host/Render that follows other people's: title, address, licence, its text, and the files.
FOLLOWED = [
    ("Unity's built-in shaders (2018.1.9f2)", "https://unity.com/releases/editor/archive", "MIT", "unity-builtin-shaders-LICENSE.txt",
     "The Standard shader's lighting, the light probes and the additive particles.",
     ["MaterialBridge.cs", "MaterialBridge.Standard.cs", "MaterialBridge.Emission.cs", "ParticleBridge.cs", "StandardProbe.cs"]),
    ("Unity Post Processing Stack v1", "https://github.com/Unity-Technologies/PostProcessing/tree/v1", "MIT", "unity-post-processing-v1-LICENSE.txt",
     "The ambient occlusion, the vignette and the color grading.", ["AmbientOcclusion.cs", "CameraEffects.cs"]),
    ("KinoObscurance", "https://github.com/keijiro/KinoObscurance", "MIT", "kino-obscurance-LICENSE.txt",
     "The ambient occlusion, which Post Processing v1 took from it.", ["AmbientOcclusion.cs"]),
    ("Academy Color Encoding System (ACES)", "https://github.com/ampas/aces-dev/tree/v1.0.3", "LicenseRef-ACES", "aces-LICENSE.txt",
     "The color grading's conversions and matrices. Not MIT: the terms are the Academy's own, below.", ["CameraEffects.cs"]),
]

# The same for csgame/Import: title, address, what follows it, and its licence text.
IMPORT_FOLLOWED = [
    ("SciPy", "https://scipy.org",
     "Setup resamples the US disc's voices as SciPy's resample_poly, firwin and upfirdn do.\n"
     "csgame/Import/UsVoices.cs follows their code, rewritten in C#.", "scipy-LICENSE.txt"),
    ("upfirdn (in SciPy)", "https://github.com/scipy/scipy/blob/main/scipy/signal/_upfirdn_apply.pyx",
     "SciPy's upfirdn, which csgame/Import/UsVoices.cs follows, is adapted from this library.", "upfirdn-LICENSE.txt"),
    ("Cephes Math Library (in SciPy)", "https://netlib.org/cephes/",
     "csgame/Import/UsVoices.cs has its function i0 and that function's table, rewritten in C#.\n\n"
     "Copyright 1984, 1987, 2000 by Stephen L. Moshier\n\n"
     "SciPy distributes it under the 3-clause BSD license with permission from the author\n"
     "(https://lists.debian.org/debian-legal/2004/12/msg00295.html). SciPy's own copy of that license:", "scipy-LICENSE.txt"),
    ("NumPy", "https://numpy.org",
     "csgame/Import/UsVoices.cs adds numbers up in the order of NumPy's pairwise summation,\nrewritten in C#.", "numpy-LICENSE.txt"),
    ("FFmpeg (vorbis_parser.c)", "https://github.com/FFmpeg/FFmpeg/blob/n7.0/libavcodec/vorbis_parser.c",
     "The method ModeBlockFlags in csgame/Import/FsbVorbis.cs, which finds the packet sizes of REROLL's\n"
     "music, follows parse_setup_header there. Changes: rewritten in C#, for the block flags alone.\n"
     "No other part of FFmpeg is in the app.\n\n"
     "Copyright (c) 2012 Justin Ruggles\n\n"
     "FFmpeg is free software; you can redistribute it and/or modify it under the terms of the\n"
     "GNU Lesser General Public License as published by the Free Software Foundation; either\n"
     "version 2.1 of the License, or (at your option) any later version.", "lgpl-2.1-LICENSE.txt"),
    ("AssetStudio (Texture2DDecoder)", "https://github.com/Perfare/AssetStudio",
     "DecodeReroll in csgame/Import/UsTextures.cs, which reads REROLL's signs, follows its DXT1 decoder\n"
     "(Texture2DDecoderNative: bcn.cpp and color.h), rewritten in C#.", "assetstudio-LICENSE.txt"),
    ("mikunyan (in AssetStudio's Texture2DDecoder)", "https://github.com/Ishotihadus/mikunyan",
     "The DXT1 decoder that csgame/Import/UsTextures.cs follows came to AssetStudio from here\n"
     "(ext/decoders/native: dxtc.c and color.h).", "mikunyan-LICENSE.txt"),
    ("Pillow", "https://python-pillow.github.io",
     "ResizeNearest in csgame/Import/UsTextures.cs follows its ImagingScaleAffine\n"
     "(src/libImaging/Geometry.c), rewritten in C#.", "pillow-LICENSE.txt"),
    ("Python (difflib)", "https://www.python.org",
     "Setup compares texts as SequenceMatcher in Python's difflib does. The class Matcher in\n"
     "csgame/Import/PyText.cs follows its code. Changes: rewritten in C#, for strings only,\n"
     "without the junk handling and the functions that setup doesn't need.\n\n"
     "Copyright (c) 2001-2024 Python Software Foundation; All Rights Reserved", "python-LICENSE.txt"),
]

RULE = "=" * 78


def section(title, body):
    return f"{RULE}\n{title}\n{RULE}\n\n{body.strip()}\n\n"


def followed_text(name):
    return (ROOT / "csgame/Licenses/sources" / name).read_text(encoding="utf-8").strip()


def followed():
    return "".join(section(title, f"{address}\n\nCode in csgame/Host/Render follows it ({', '.join(files)}):\n{what}\n\n{followed_text(text)}")
                   for title, address, _, text, what, files in FOLLOWED)


def import_followed():
    return "".join(section(title, f"{address}\n\n{what}\n\n{followed_text(text)}") for title, address, what, text in IMPORT_FOLLOWED)


def render_notices():
    """The same notices for the drawing code alone, for whoever copies that folder."""
    out = ["# Third-party notices\n\nSome files in this folder follow other people's code. Keep these notices when you copy them.\n"
           "Written by `tools/third_party_notices.py`.\n"]
    for title, address, licence, text, what, files in FOLLOWED:
        out.append(f"\n## {title}\n\n<{address}>\n\n{what}\n\nFiles: {', '.join(f'`{f}`' for f in files)}. License: {licence}.\n\n"
                   f"```text\n{followed_text(text)}\n```\n")
    return "".join(out)


def mit_folders():
    licence = (ROOT / "csgame/Shim/LICENSE").read_text()
    assert licence == (ROOT / "csgame/Host/Render/LICENSE").read_text()
    return ("The files in csgame/Shim and csgame/Host/Render are under the MIT license below,\n"
            "unless the line at the top of a file names another license.\n\n" + licence.strip())


def rtf_to_text(rtf):
    text = re.sub(r"\\par[d]?\b ?", "\n", rtf)
    text = re.sub(r"\{\\\*[^{}]*\}", "", text)
    text = re.sub(r"\{\\fonttbl[^{}]*\{[^{}]*\}\}|\{\\colortbl[^{}]*\}", "", text)
    text = re.sub(r"\\'([0-9a-f]{2})", lambda m: bytes.fromhex(m.group(1)).decode("cp1252"), text)
    text = re.sub(r"\\[a-zA-Z]+-?\d* ?", "", text)
    text = text.replace("{", "").replace("}", "").replace("\x00", "")
    text = re.sub(r'\\\*\s*HYPERLINK\s+"?\S+?"?\s+', "", text)  # field codes: keep the shown link
    return re.sub(r"\n{3,}", "\n\n", text).strip()


def dotnet_pack():
    framework = re.search(r"<TargetFramework>net(\d+)\.", (ROOT / "csgame/KatamariReroll.csproj").read_text()).group(1)
    packs = NUGET / "microsoft.netcore.app.runtime.osx-arm64"
    versions = sorted((p for p in packs.iterdir() if p.name.startswith(framework + ".")),
                      key=lambda p: [int(x) for x in re.findall(r"\d+", p.name)])
    if not versions:
        sys.exit(f"no .NET {framework} runtime pack in {packs}; get it with: dotnet restore csgame/KatamariReroll.csproj -r osx-arm64 -p:SelfContained=true")
    return versions[-1]


# Microsoft's list of the files in .NET for Windows that are not under the MIT license, for those that the app ships:
# https://github.com/dotnet/core/blob/main/license-information-windows.md (read 2026-12-27)
MICROSOFT_TERMS = """Two files of the runtime in the Windows app are not under the MIT license below:
coreclr.dll and Microsoft.DiaSymReader.Native.amd64.dll. They are Microsoft's, under
the .NET Library License: https://dotnet.microsoft.com/dotnet_library_license.htm
Microsoft's list: https://github.com/dotnet/core/blob/main/license-information-windows.md"""


def dotnet_runtime():
    pack = dotnet_pack()
    return section(f".NET runtime {pack.name} (Microsoft.NETCore.App)",
                   MICROSOFT_TERMS + "\n\n" + (pack / "LICENSE.TXT").read_text() + "\n\n" + (pack / "THIRD-PARTY-NOTICES.TXT").read_text())


def zstandard():
    return "This package is a port of Zstandard (https://github.com/facebook/zstd):\n\n" + ZSTANDARD


def humanizer():
    source = next(iter(sorted((NUGET / "microsoft.codeanalysis.analyzers").glob("*/ThirdPartyNotices.txt"), reverse=True)), None)
    found = source and re.search(r"%% Humanizer NOTICES AND INFORMATION BEGIN HERE\s+=+\s+(.*?)\s+(?:=+\s+)+END OF Humanizer",
                                 source.read_text(encoding="utf-8-sig"), re.S)
    if not found:
        sys.exit("Humanizer's licence is read from microsoft.codeanalysis.analyzers' ThirdPartyNotices.txt, which has none")
    return "This package contains code from Humanizer (https://github.com/Humanizr/Humanizer):\n\n" + found.group(1).replace("\r", "")


def light_json():
    """ILSpy's list: https://github.com/icsharpcode/ILSpy/blob/v8.2/doc/third-party-notices.txt. The change notice is in its files."""
    return ("This package contains LightJson (https://github.com/MarcosLopezC/LightJson), with changes that are\n"
            "Copyright (c) Tunnel Vision Laboratories, LLC, under the Apache License 2.0. LightJson's license:\n\n"
            "The MIT License (MIT)\n\nCopyright (c) 2018 Marcos López C.\n\n" + MIT
            + "\n\nThe license of the changes:\n\n" + followed_text("apache-2.0-LICENSE.txt"))


def lz4():
    """AssetsTools.NET has lz4net's C# version of LZ4. lz4net's licence is also among the .NET runtime's notices."""
    found = re.search(r"License notice for lz4net\s+-+\s+lz4net\s+(Copyright.*?)\s+License notice for ",
                      (dotnet_pack() / "THIRD-PARTY-NOTICES.TXT").read_text(), re.S)
    if not found:
        sys.exit("lz4net's licence is read from the .NET runtime's THIRD-PARTY-NOTICES.TXT, which has none")
    return ("This package contains LZMA code from the 7-Zip LZMA SDK, which is in the public domain, and\n"
            "LZ4 code from lz4net (https://github.com/MiloszKrajewski/lz4net):\n\n" + found.group(1)
            + "\n\nlz4net is a C# version of LZ4 (https://github.com/lz4/lz4):\n\n" + followed_text("lz4-LICENSE.txt"))


# Other projects' code inside a package that its own metadata doesn't name.
BUNDLED = {"zstdsharp.port": zstandard, "icsharpcode.decompiler": lambda: light_json() + "\n\n" + humanizer(),
           "assetstools.net": lz4}


def nuget_packages():
    assets = json.loads((ROOT / "csgame/.godot/mono/temp/obj/project.assets.json").read_text())
    out = []
    for key, info in sorted(assets["libraries"].items(), key=lambda kv: kv[0].lower()):
        name, version = key.split("/")
        low = name.lower()
        if info.get("type") != "package" or low in NOT_SHIPPED:
            continue
        if low.startswith(("microsoft.netcore.", "microsoft.net.", "system.", "runtime.", "netstandard")):
            continue  # covered by the .NET runtime's notices
        folder = NUGET / low / version
        spec = ET.parse(next(folder.glob("*.nuspec"))).getroot()
        meta = spec.find("{*}metadata")
        get = lambda tag: (meta.findtext(f"{{*}}{tag}") or "").strip()
        lic = meta.find("{*}license")
        lines = [f"{name} {version}", get("projectUrl")]
        if lic is not None and lic.get("type") == "file":
            text = (folder / lic.text).read_text(encoding="utf-8-sig")
        else:
            expression = lic.text if lic is not None else "MIT"
            if expression != "MIT" and "mit-license" not in get("licenseUrl"):
                sys.exit(f"{name}: license {expression!r} needs its text added by hand")
            holder = get("copyright") or f"Copyright (c) {get('authors')}"
            text = f"MIT License\n\n{holder}\n\n{MIT}"
        if low == "godotsharp":
            lines += ["", "Modified: frees engine values at addresses that cannot move (docs/godotsharp-pin.md)."]
        lines.append("")
        lines.append(text)
        if low in BUNDLED:
            lines += ["", BUNDLED[low]()]
        notices = folder / "ThirdPartyNotices.rtf"
        if notices.exists():
            lines += ["", rtf_to_text(notices.read_text(encoding="utf-8", errors="replace"))]
        out.append(section(lines[0], "\n".join(lines[1:])))
    return "".join(out)


def molten_vk():
    return (section("MoltenVK (in Godot Engine, Mac only)",
                    "https://github.com/KhronosGroup/MoltenVK\n\nCopyright (c) 2015-2025 The Brenwill Workshop Ltd.\n\n" + followed_text("apache-2.0-LICENSE.txt"))
            + section("cereal (in MoltenVK, Mac only)", "https://github.com/USCiLab/cereal\n\n" + followed_text("cereal-LICENSE.txt")))


def pl_mpeg():
    header = (ROOT / "native/rerollcore/third_party/pl_mpeg.h").read_text()
    assert "SPDX-License-Identifier: MIT" in header
    return section("pl_mpeg (MPEG1 video and MP2 audio decoder, patched)",
                   "https://github.com/phoboslab/pl_mpeg\n\nMIT License\n\nCopyright (c) Dominic Szablewski\n\n" + MIT)


def unity_classes():
    layouts = ROOT / "csgame/Import/unity-2018.1.9f2-classes.json"
    with open(layouts) as f:
        source = json.loads(f.read())["source"]
    assert source == "UnityPy 1.25.4 bundled class database (AssetRipper TypeTreeDumps)", source
    return section("UnityPy (reading Unity's files)",
                   "https://github.com/K0lb3/UnityPy\n\n"
                   "Setup reads REROLL's files with a table of how Unity stores its classes. The table was\n"
                   "made from the class database in UnityPy 1.25.4, which comes from AssetRipper's\n"
                   "TypeTreeDumps. The code that reads objects and meshes with it, TypeTree.cs and\n"
                   "MeshExport.cs in csgame/Import, follows UnityPy's, rewritten in C#.\n\n"
                   "MIT License\n\nCopyright (c) 2019-2026 K0lb3\n\n" + MIT)


def dualsense_art():
    attribution = (ROOT / "csgame/Art/TutorialDualSense/ATTRIBUTION.md").read_text()
    assert "CC BY 4.0" in attribution
    return section("DualSense tutorial picture (csgame/Art/TutorialDualSense)",
                   attribution.split("\n", 1)[1].strip() + "\n\n"
                   "Creative Commons Attribution 4.0 International: https://creativecommons.org/licenses/by/4.0/")


def start_picture():
    attribution = (ROOT / "csgame/Art/Splash/ATTRIBUTION.md").read_text()
    assert "CC BY 4.0" in attribution
    return section("Godot Engine logo (csgame/Art/Splash)",
                   attribution.split("\n", 1)[1].strip() + "\n\n"
                   "Creative Commons Attribution 4.0 International: https://creativecommons.org/licenses/by/4.0/")


def cargo_lock():
    packages, current = [], None
    for line in (SIM / "Cargo.lock").read_text().splitlines():
        if line == "[[package]]":
            current = {"deps": []}
            packages.append(current)
        elif current is not None and (m := re.match(r'(name|version|source) = "(.*)"', line)):
            current[m.group(1)] = m.group(2)
        elif current is not None and (m := re.match(r'\s+"([^" ]+)', line)):
            current["deps"].append(m.group(1))
    return {p["name"]: p for p in packages}


def rust_standard_library():
    """From the toolchain's own share/doc/rust/COPYRIGHT-library.html, and the LICENSE-MIT of addr2line and object, which that leaves out.
    The names of the crates in it are in the library's strings, as /rust/deps/NAME-VERSION, or only in its symbols: tools/test_public_texts.py looks."""
    return section("Rust standard library (compiled into Cleanroll)",
                   "https://www.rust-lang.org\n\nLicense: MIT OR Apache-2.0, and Unicode-3.0 for its tables of Unicode's characters\n\n"
                   "Copyright (c) The Rust Project Developers\n"
                   "Copyright (c) 2014 Alex Crichton (backtrace and rustc-demangle)\n"
                   "Copyright (c) 2015 The Rust Project Developers (gimli)\n"
                   "Copyright (c) 2016-2018 The gimli Developers (addr2line)\n"
                   "Copyright (c) 2015 The Gimli Developers (object)\n"
                   "Copyright (c) 2016 Amanieu d'Antras (hashbrown)\n"
                   "Copyright (c) 2019 The Crossbeam Project Developers (std::sync::mpmc)\n\n" + MIT
                   + "\n\nThe tables of Unicode's characters (library/core/src/unicode), Copyright 1991-2024 Unicode, Inc.:\n\n"
                   + followed_text("unicode-3.0-LICENSE.txt"))


def rust_crates():
    lock = cargo_lock()
    seen, todo = set(), [d for d in lock["cleanroll"]["deps"] if d not in NOT_IN_LIBRARY]
    while todo:
        name = todo.pop()
        if name in seen:
            continue
        seen.add(name)
        todo += lock[name]["deps"]
    out = []
    for name in sorted(seen):
        version = lock[name]["version"]
        source = next(REGISTRY.glob(f"*/{name}-{version}"), None) or next(EXTRA_CRATES.glob(f"{name}-{version}"), None)
        if source is None:
            sys.exit(f"crate {name} {version} is not in {REGISTRY}; run 'cargo fetch --locked' in {SIM}, or unpack https://static.crates.io/crates/{name}/{name}-{version}.crate into {EXTRA_CRATES.relative_to(ROOT)}")
        manifest = (source / "Cargo.toml").read_text()
        license_expr = re.search(r'^license\s*=\s*"([^"]+)"', manifest, re.M)
        license_expr = license_expr.group(1) if license_expr else "see its license file"
        files = sorted(p for p in source.iterdir() if re.match(r"(?i)(licen[cs]e|copying|unlicense)", p.name))
        mit = [p for p in files if "MIT" in p.name.upper()]
        others = [p for p in files if p not in mit and "APACHE" not in p.name.upper()]
        # MIT is enough where a crate offers a choice; what stands after AND comes on top of it.
        chosen = (mit + others if " AND " in license_expr else mit) or others or files
        body = f"License: {license_expr}\n\n" + "\n\n".join(p.read_text(errors="replace").strip() for p in chosen)
        out.append(section(f"Rust crate {name} {version}", body))
    return "".join(out)


def build(other_source=None):
    source_code, cleanroll_source = source_texts(other_source)
    parts = [
        "ROCK AND REROLL FOR KATAMARI DAMACY: THIRD-PARTY NOTICES\n\n"
        "Rock and Reroll ships the software below. It contains none of Katamari\n"
        "Damacy REROLL's code or content; those come from the player's own copy.\n"
        "Generated by tools/third_party_notices.py.\n\n",
        section("Godot Engine", "https://godotengine.org\n\n"
                "Copyright (c) 2014-present Godot Engine contributors.\n"
                "Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.\n\n" + MIT +
                "\n\nThe third-party components that Godot names, and their licenses, are listed\n"
                "in the app under Settings -> About -> Licenses, from the engine itself. On a Mac,\n"
                "Godot also contains MoltenVK, which its list leaves out. It is next here."),
        molten_vk(),
        dotnet_runtime(),
        nuget_packages(),
        pl_mpeg(),
        unity_classes(),
        import_followed(),
        followed(),
        dualsense_art(),
        start_picture(),
        section("Cleanroll (the game simulation)",
                COPYRIGHT + "\n\n"
                "Cleanroll is licensed under the GNU Lesser General Public License, version 3\n"
                "only (LGPL-3.0-only).\n\n" + cleanroll_source + "\n\n"
                + (SIM / "COPYING.LESSER").read_text() + "\n\n" + (SIM / "COPYING").read_text()),
        rust_standard_library(),
        rust_crates(),
        section("Rock and Reroll for Katamari Damacy",
                COPYRIGHT + "\n\n"
                "Rock and Reroll itself is licensed under the GNU General Public License,\n"
                "version 3 only (GPL-3.0-only), except for two folders of its source code.\n\n"
                + source_code + "\n\n" + mit_folders() + "\n\n" + (ROOT / "LICENSE").read_text()),
    ]
    return "".join(parts)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="fail if a file is out of date")
    parser.add_argument("--source", metavar="ADDRESS", help="where the source of your changed app and its Cleanroll is, in place of the release's")
    args = parser.parse_args()
    if args.check and PUBLIC_TREE and OUT.is_file():
        print(f"notices not checked: this source tree ships {OUT.relative_to(ROOT)} as made for the release")
        return
    if not (SIM / "Cargo.lock").is_file():
        sys.exit(f"no Cleanroll checkout at {SIM}; get the submodule with 'git submodule update --init', or set KATAMARI_SIM_DIR to another checkout")
    texts = {OUT: build(args.source), RENDER_OUT: render_notices()}
    for path, text in texts.items():
        if args.check:
            if not path.exists() or path.read_text() != text:
                sys.exit(f"{path.relative_to(ROOT)} is out of date; run tools/third_party_notices.py")
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text)
            print(f"wrote {path.relative_to(ROOT)} ({len(text):,} bytes)")
    if args.check:
        print("notices up to date")
    elif not args.source:
        print(f"They say that the source is at {SOURCE}, tag v0.1.0. For an app with your own changes, give yours with --source.")


if __name__ == "__main__":
    main()
