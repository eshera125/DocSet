"""Synthetic PDF inputs and visual regression. No Golden Case personal data is exported."""

import json
import subprocess
import sys
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw
from pypdf import PdfReader, PdfWriter
from pypdf.generic import DecodedStreamObject


def fixtures(root):
    folder = root / "input"
    folder.mkdir(parents=True)
    writer = PdfWriter()
    for width, height, rotation in ((595, 842, 0), (595, 842, 90)):
        page = writer.add_blank_page(width, height)
        page.rotate(rotation)
        content = DecodedStreamObject()
        content.set_data(b"0.1 0.3 0.6 RG 4 w 90 96 m 175 400 l 380 470 l S\n")
        page.replace_contents(content)
    with (folder / "attachment.pdf").open("xb") as stream:
        writer.write(stream)
    for name, size in (("portrait.png", (540, 720)), ("landscape.jpg", (800, 480))):
        image = Image.new("RGB", size, "white")
        draw = ImageDraw.Draw(image)
        w, h = size
        draw.rectangle((20, 20, w-20, h-20), outline="black", width=3)
        draw.line([(40, h-40), (w//2, 60), (w-40, h-80)], fill="#003679", width=8)
        image.save(folder / name, dpi=(90, 90))


def render(path, folder, prefix):
    subprocess.run(["pdftoppm", "-r", "85", "-png", str(path), str(folder / prefix)], check=True)
    return sorted(folder.glob(prefix + "-*.png"), key=lambda file: int(file.stem.split("-")[-1]))


def equal_pixels(first, second):
    with Image.open(first) as left, Image.open(second) as right:
        if left.size != right.size or ImageChops.difference(left, right).getbbox():
            raise AssertionError(f"Raster differs: {first.name} / {second.name}")


def verify(root):
    manifest_path, = (root / "output").glob("*/.docset-batch.json")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    folder = manifest_path.parent
    pdf = manifest["CombinedPdf"]
    reader = PdfReader(folder / pdf["Name"], strict=True)
    assert len(reader.pages) == pdf["Pages"] == 11
    assert [act["Pdf"]["Pages"] for act in manifest["Acts"]] == [2, 9]
    assert len(reader.outline) == 3  # act 27, act 14 and its child outline
    assert "27" in reader.outline[0].title and "14" in reader.outline[1].title
    assert [entry.title for entry in reader.outline[2]] == ["Реестры", "Протоколы испытаний", "Исполнительные схемы"]
    text = " ".join(page.extract_text() for page in reader.pages)
    assert "герметичность" in text and "трубопровода" in text and "Реестр" in text
    raster = root / "raster"
    raster.mkdir()
    combined = render(folder / pdf["Name"], raster, "combined")
    position = 0
    for index, act in enumerate(manifest["Acts"], start=1):
        act_pdf = act["Pdf"]
        act_pages = render(folder / act["Folder"] / act_pdf["Name"], raster, f"act{index}")
        for expected, actual in zip(act_pages, combined[position:position + len(act_pages)], strict=True):
            equal_pixels(expected, actual)
        position += len(act_pages)
        for control in sorted((root / "controls").glob(f"{index:03d}-*.pdf")):
            part = act_pdf["Parts"][0 if control.stem.endswith("-act") else 1]
            start = part["FirstPage"] - 1
            reference = render(control, raster, control.stem)
            assert len(reference) == part["Pages"]
            if control.stem.endswith("-registry"):
                assert len(reference) > 1
            for expected, actual in zip(reference, act_pages[start:start + len(reference)], strict=True):
                equal_pixels(expected, actual)
    last = manifest["Acts"][1]["Pdf"]["Parts"]
    assert [part["Pages"] for part in last[-3:]] == [1, 2, 1]
    imported = PdfReader(root / "input" / "attachment.pdf")
    offset = pdf["Parts"][1]["FirstPage"] + last[-2]["FirstPage"] - 2
    for index, page in enumerate(imported.pages):
        assert reader.pages[offset + index].rotation == page.rotation
        assert reader.pages[offset + index].mediabox == page.mediabox
    print(f"PDF: {len(combined)} pages, Cyrillic text, nested outlines and raster comparison passed")


if __name__ == "__main__":
    action = {"fixtures": fixtures, "verify": verify}[sys.argv[1]]
    action(Path(sys.argv[2]).resolve())
