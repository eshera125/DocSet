#!/usr/bin/env python3
"""
Non-destructive VBA extraction for DocSet Phase 0.

Reads vbaProject.bin from a legacy .xlsm (as a ZIP, read-only), writes every
VBA module as UTF-8 text into an output folder, prints the VBA project
references, and optionally compares the result with an existing export
(e.g. legacy/vba, which is Windows-1251 encoded).

Usage:
    python extract_vba.py <workbook.xlsm> <out_dir> [--compare legacy/vba]

Requires: pip install oletools   (BSD-2-Clause; analysis only, not shipped)
"""
import os
import re
import sys
import tempfile
import zipfile

try:
    import olefile
    from oletools.olevba import VBA_Parser, decompress_stream
except ImportError:  # pragma: no cover
    sys.exit("oletools is required: pip install oletools")

HEADER = re.compile(r"^(Attribute VB_|VERSION |BEGIN|END$|\s+MultiUse)")


def _body(text):
    """Code lines only: skip the form designer block (before 'Attribute VB_Name') and header attributes."""
    lines = text.replace("\r", "").split("\n")
    for i, ln in enumerate(lines):
        if ln.startswith("Attribute VB_Name"):
            lines = lines[i:]
            break
    return [ln for ln in lines if not HEADER.match(ln)]


def extract(xlsm, out_dir):
    os.makedirs(out_dir, exist_ok=True)
    with zipfile.ZipFile(xlsm) as z, tempfile.TemporaryDirectory() as tmp:
        bin_path = os.path.join(tmp, "vbaProject.bin")
        with open(bin_path, "wb") as f:
            f.write(z.read("xl/vbaProject.bin"))

        modules = {}
        vp = VBA_Parser(bin_path)
        for _fn, _stream, vname, code in vp.extract_macros():
            if vname.startswith("VBA_P-code"):
                continue
            if isinstance(code, bytes):
                code = code.decode("cp1251", "replace")
            modules[vname] = code.replace("\r", "")
            with open(os.path.join(out_dir, vname), "w", encoding="utf-8") as f:
                f.write(modules[vname])
        vp.close()

        ole = olefile.OleFileIO(bin_path)
        d = decompress_stream(bytearray(ole.openstream("VBA/dir").read())).decode("latin-1")
        ole.close()
        refs = sorted(set(re.findall(r"\*\\G\{[0-9A-F\-]+\}#[\d\.]+#\d+#([^#]*)#([^\x00-\x1f]*)", d)))
    return modules, refs


def compare(modules, export_dir):
    exported = {}
    for sub in ("modules", "forms", "objects"):
        p = os.path.join(export_dir, sub)
        if not os.path.isdir(p):
            continue
        for name in os.listdir(p):
            if name.endswith(".frx"):
                continue
            with open(os.path.join(p, name), "rb") as f:
                exported[name] = f.read().decode("cp1251", "replace")
    only_bin = sorted(set(modules) - set(exported))
    only_export = sorted(set(exported) - set(modules))
    changed = sorted(n for n in set(modules) & set(exported) if _body(modules[n]) != _body(exported[n]))
    return only_bin, only_export, changed


def main():
    if len(sys.argv) < 3:
        sys.exit(__doc__)
    xlsm, out_dir = sys.argv[1], sys.argv[2]
    modules, refs = extract(xlsm, out_dir)
    print(f"# VBA of {os.path.basename(xlsm)}: {len(modules)} modules -> {out_dir}")
    for name in sorted(modules):
        print(f"- {name}: {len(modules[name].splitlines())} lines")
    print("\n# References")
    for path, desc in refs:
        if desc:
            print(f"- {desc} ({path})")
    if "--compare" in sys.argv:
        only_bin, only_export, changed = compare(modules, sys.argv[sys.argv.index("--compare") + 1])
        print("\n# Compare with export")
        print("Only in vbaProject.bin:", ", ".join(only_bin) or "-")
        print("Only in export:", ", ".join(only_export) or "-")
        print("Code differs:", ", ".join(changed) or "-")


if __name__ == "__main__":
    main()
