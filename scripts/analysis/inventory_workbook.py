#!/usr/bin/env python3
"""
Non-destructive inventory of a legacy .xlsm workbook (DocSet Phase 0).

Reads the workbook package as a ZIP (never writes to it) and prints a
Markdown report: sheets (with visibility), ListObjects (tables) with
columns and calculated-column formulas, defined names, connections,
Power Query (DataMashup) M code, customUI ribbon callbacks, data
validations and sheet-level formula counts.

Usage:
    python inventory_workbook.py <workbook.xlsm> [--m-out DIR]

--m-out writes every Power Query section (Section1.m) to DIR.
Requires: Python 3.9+, lxml (optional; falls back to xml.etree).
"""
import base64
import io
import re
import sys
import zipfile
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import PurePosixPath

NS = {
    "m": "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
    "r": "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
    "rel": "http://schemas.openxmlformats.org/package/2006/relationships",
}


def read_xml(z, name):
    with z.open(name) as f:
        return ET.parse(f).getroot()


def rels_of(z, part):
    p = PurePosixPath(part)
    rp = str(p.parent / "_rels" / (p.name + ".rels"))
    if rp not in z.namelist():
        return {}
    root = read_xml(z, rp)
    out = {}
    for r in root.findall("rel:Relationship", NS):
        tgt = r.get("Target")
        if r.get("TargetMode") == "External":
            out[r.get("Id")] = ("EXTERNAL", tgt, r.get("Type"))
            continue
        full = str((p.parent / tgt)) if not tgt.startswith("/") else tgt.lstrip("/")
        # normalise ../
        parts = []
        for seg in full.split("/"):
            if seg == "..":
                parts.pop()
            else:
                parts.append(seg)
        out[r.get("Id")] = ("/".join(parts), tgt, r.get("Type"))
    return out


def extract_datamashup(z):
    """Return dict of {file_in_package: text} from the Power Query DataMashup."""
    for name in z.namelist():
        if not name.startswith("customXml/item") or not name.endswith(".xml") or "Props" in name:
            continue
        raw = z.read(name)
        try:
            txt = raw.decode("utf-16")
        except UnicodeDecodeError:
            txt = raw.decode("utf-8", "replace")
        if "DataMashup" not in txt:
            continue
        b64 = re.sub(r"<[^>]+>", "", txt).strip()
        data = base64.b64decode(b64)
        # MS-QDEFF: version(4) pkgLen(4) pkg ...
        pkg_len = int.from_bytes(data[4:8], "little")
        pkg = data[8:8 + pkg_len]
        out = {}
        with zipfile.ZipFile(io.BytesIO(pkg)) as pz:
            for n in pz.namelist():
                out[n] = pz.read(n).decode("utf-8-sig", "replace")
        return out
    return {}


def split_m_queries(section_text):
    """Split Section1.m into {query_name: m_code}."""
    queries = {}
    pattern = re.compile(r'^shared\s+(#"(?:[^"]|"")+"|[\w\.]+)\s*=', re.M)
    matches = list(pattern.finditer(section_text))
    for i, mt in enumerate(matches):
        name = mt.group(1)
        if name.startswith('#"'):
            name = name[2:-1].replace('""', '"')
        end = matches[i + 1].start() if i + 1 < len(matches) else len(section_text)
        queries[name] = section_text[mt.end():end].strip().rstrip(";")
    return queries


def main(path, m_out=None):
    z = zipfile.ZipFile(path)
    wb = read_xml(z, "xl/workbook.xml")
    wb_rels = rels_of(z, "xl/workbook.xml")
    shared = []
    if "xl/sharedStrings.xml" in z.namelist():
        ss = read_xml(z, "xl/sharedStrings.xml")
        for si in ss.findall("m:si", NS):
            shared.append("".join(t.text or "" for t in si.iter("{%s}t" % NS["m"])))

    print(f"# Inventory: {path}\n")

    # ---- sheets
    print("## Sheets\n")
    print("| # | Sheet | State | Part | Tables | Formulas | Data validations |")
    print("|---|---|---|---|---|---|---|")
    sheet_parts = {}
    table_info = []
    for i, s in enumerate(wb.find("m:sheets", NS)):
        rid = s.get("{%s}id" % NS["r"])
        part = wb_rels[rid][0]
        sheet_parts[s.get("name")] = part
        root = read_xml(z, part)
        nform = len(root.findall(".//m:f", NS))
        ndv = len(root.findall(".//m:dataValidation", NS))
        srels = rels_of(z, part)
        tparts = [v[0] for v in srels.values() if v[2].endswith("/table")]
        tnames = []
        for tp in tparts:
            t = read_xml(z, tp)
            tnames.append(t.get("name"))
            trels = rels_of(z, tp)
            qt = [v[0] for v in trels.values() if v[2].endswith("/queryTable")]
            cols = []
            for c in t.find("m:tableColumns", NS):
                ccf = c.find("m:calculatedColumnFormula", NS)
                cols.append((c.get("name"), ccf.text if ccf is not None else None))
            conn_id = None
            for q in qt:
                conn_id = read_xml(z, q).get("connectionId")
            table_info.append(dict(sheet=s.get("name"), name=t.get("name"), ref=t.get("ref"),
                                   cols=cols, query=bool(qt), conn=conn_id))
        print(f"| {i+1} | {s.get('name')} | {s.get('state') or 'visible'} | {PurePosixPath(part).name} | "
              f"{', '.join(tnames)} | {nform} | {ndv} |")

    # ---- tables
    print(f"\n## Structured tables ({len(table_info)})\n")
    for t in table_info:
        flag = f" — Power Query output (connectionId={t['conn']})" if t["query"] else ""
        print(f"### {t['name']}  (`{t['sheet']}`!{t['ref']}){flag}\n")
        for n, f in t["cols"]:
            print(f"- {n}" + (f"  `= {f}`" if f else ""))
        print()

    # ---- defined names
    dn = wb.find("m:definedNames", NS)
    print("## Defined names\n")
    if dn is not None:
        for d in dn:
            hid = " (hidden)" if d.get("hidden") == "1" else ""
            scope = f" [local sheet {d.get('localSheetId')}]" if d.get("localSheetId") else ""
            print(f"- `{d.get('name')}`{hid}{scope}: `{d.text}`")
    print()

    # ---- connections
    if "xl/connections.xml" in z.namelist():
        cx = read_xml(z, "xl/connections.xml")
        conns = cx.findall("m:connection", NS)
        print(f"## Connections ({len(conns)})\n")
        for c in conns:
            dbpr = c.find("m:dbPr", NS)
            cmd = dbpr.get("command") if dbpr is not None else ""
            print(f"- id={c.get('id')} `{c.get('name')}` refreshOnLoad={c.get('refreshOnLoad')} "
                  f"background={c.get('background')} cmd=`{cmd}`")
        print()

    # ---- power query
    mash = extract_datamashup(z)
    sec = mash.get("Formulas/Section1.m", "")
    queries = split_m_queries(sec) if sec else {}
    print(f"## Power Query (DataMashup) — {len(queries)} queries\n")
    for q in queries:
        print(f"- {q}")
    if m_out and sec:
        import os
        os.makedirs(m_out, exist_ok=True)
        with open(os.path.join(m_out, "Section1.m"), "w", encoding="utf-8") as f:
            f.write(sec)
    print()

    # ---- ribbon
    for name in z.namelist():
        if name.startswith("customUI/") and name.endswith(".xml"):
            txt = z.read(name).decode("utf-8", "replace")
            cbs = sorted(set(re.findall(r'on(?:Action|Load|GetVisible|GetEnabled|GetLabel|GetImage|Change|GetPressed|GetText)="([^"]+)"', txt)))
            print(f"## Ribbon {name}\n")
            for lab, act in re.findall(r'label="([^"]*)"[^>]*?onAction="([^"]+)"', txt):
                print(f"- {lab} -> {act}")
            print(f"\nCallbacks: {', '.join(cbs)}\n")


if __name__ == "__main__":
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)
    mo = None
    if "--m-out" in sys.argv:
        mo = sys.argv[sys.argv.index("--m-out") + 1]
    main(sys.argv[1], mo)
