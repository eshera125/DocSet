"""Compare J1/J1.1 JSON reports against transcriptions checked on the PDF images."""

import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import re
import unicodedata


def read(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def comparable(field, value):
    if not value:
        return ""
    value = unicodedata.normalize("NFC", value).upper()
    if field == "Manufacturer":
        return " ".join(re.findall(r"[^\W_]+", value, flags=re.UNICODE))
    if field in ("Date", "Expiration"):
        value = re.sub(r"\s+", "", value)
        iso = re.fullmatch(r"(\d{4})-(\d\d)-(\d\d)", value)
        if iso:
            year, month, day = iso.groups()
            return f"{day}.{month}.{year}"
        parts = re.fullmatch(r"(\d{1,2})[./-](\d{1,2})[./-](\d{4})", value)
        if parts:
            day, month, year = parts.groups()
            return f"{day.zfill(2)}.{month.zfill(2)}.{year}"
        return value
    return re.sub(r"\s+", "", value).translate(str.maketrans("–—−", "---"))


def edits(expected, actual):
    """Minimum edit alignment with positions in the expected compact number, starting at 1."""
    rows, cols = len(expected), len(actual)
    cost = [[0] * (cols + 1) for _ in range(rows + 1)]
    for i in range(rows + 1):
        cost[i][0] = i
    for j in range(cols + 1):
        cost[0][j] = j
    for i in range(1, rows + 1):
        for j in range(1, cols + 1):
            cost[i][j] = min(cost[i - 1][j] + 1, cost[i][j - 1] + 1,
                             cost[i - 1][j - 1] + (expected[i - 1] != actual[j - 1]))
    result = []
    i, j = rows, cols
    while i or j:
        if i and j and cost[i][j] == cost[i - 1][j - 1] + (expected[i - 1] != actual[j - 1]):
            if expected[i - 1] != actual[j - 1]:
                result.append((i, "substitute", expected[i - 1], actual[j - 1]))
            i, j = i - 1, j - 1
        elif i and cost[i][j] == cost[i - 1][j] + 1:
            result.append((i, "delete", expected[i - 1], ""))
            i -= 1
        else:
            result.append((i + 1, "insert", "", actual[j - 1]))
            j -= 1
    return reversed(result)


def index(path):
    documents = read(path)["Documents"]
    result = {item["Name"]: item for item in documents}
    if len(result) != len(documents):
        raise ValueError(f"Repeated filenames in {path}")
    return result


def compare(references, baseline, report, fields_key, label, errors, local):
    counts = Counter()
    for reference in references:
        name = reference["name"]
        original, document = baseline[name], report[name]
        for item in (original, document):
            if item.get("Sha256", "").upper() != reference["sha256"].upper():
                raise ValueError(f"SHA-256 differs or document could not be read: {name}")
        actual = document.get(fields_key) or {}
        counts["documents"] += 1
        counts["documents_with_errors"] += bool(document.get("Errors"))
        expected = reference["fields"]
        correct_card = True
        for field, value in expected.items():
            target, observed = comparable(field, value), comparable(field, actual.get(field))
            match = target == observed
            correct_card &= match
            counts[f"{field}_total"] += 1
            counts[f"{field}_correct"] += match
            counts[f"{field}_missing"] += bool(target and not observed)
            if field != "Number":
                continue
            before = comparable(field, (original.get("Fields") or {}).get(field))
            counts["previously_correct_numbers"] += bool(target and before == target)
            counts["false_corrections"] += bool(target and before == target and observed and observed != target)
            counts["previously_correct_now_missing"] += bool(target and before == target and not observed)
            if local is not None:
                local_doc = local[name]
                if local_doc.get("Sha256", "").upper() != reference["sha256"].upper():
                    raise ValueError(f"SHA-256 differs in the local reference run: {name}")
                local_number = comparable(field, (local_doc.get("Fields") or {}).get(field))
                counts["locally_correct_numbers"] += bool(target and local_number == target)
                counts["locally_correct_replaced_by_wrong"] += bool(target and local_number == target and observed and not match)
                counts["locally_correct_now_missing"] += bool(target and local_number == target and not observed)
            candidates = document.get("NumberCandidates") or []
            if fields_key == "ModelFields":
                # RecognitionProvider.Ollama is the third enum value in the evidence JSON.
                candidates = [item for item in candidates if item["Provider"] in (2, "Ollama")]
            counts["correct_number_in_candidates"] += bool(target and (match or any(
                comparable(field, item["Normalized"] or item["Raw"]) == target for item in candidates)))
            if target and observed:
                errors.extend((label, name, *edit) for edit in edits(target, observed))
        counts["correct_cards"] += correct_card
    return dict(sorted(counts.items()))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", help="JSON array of name, sha256, verified and fields")
    parser.add_argument("baseline", help="Original J1 --ocr-benchmark JSON")
    parser.add_argument("output", help="New summary JSON (must not already exist)")
    parser.add_argument("--run", nargs=3, action="append", required=True, metavar=("LABEL", "REPORT", "FIELDS_KEY"))
    parser.add_argument("--local", help="J1.1 local JSON for measuring changes relative to its OCR")
    args = parser.parse_args()
    references = read(args.reference)
    if not references or any(not reference.get("verified") or not reference.get("fields") for reference in references):
        parser.error("Each reference requires verification provenance and at least one field")
    if len({reference["name"] for reference in references}) != len(references):
        parser.error("Reference filenames must be unique")
    baseline = index(args.baseline)
    local = index(args.local) if args.local else None
    errors = []
    summary = {label: compare(references, baseline, index(report), field, label, errors, local)
               for label, report, field in args.run}
    out = Path(args.output)
    with out.with_suffix(".characters.csv").open("x", encoding="utf-8-sig", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(("mode", "document", "position", "operation", "expected", "actual"))
        writer.writerows(errors)
    with out.open("x", encoding="utf-8") as stream:
        json.dump(summary, stream, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
