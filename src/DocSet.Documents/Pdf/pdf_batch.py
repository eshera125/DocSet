"""Local PDF operations. Office layout is exported separately by LibreOffice."""

import json
import math
import sys
import warnings
from pathlib import Path

import PIL
import pypdf
from PIL import Image, ImageFile, ImageOps, UnidentifiedImageError
from pypdf import PdfReader, PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject, NumberObject

EXPECTED_PYPDF_VERSION = "6.21.4"
EXPECTED_PILLOW_VERSION = "13.0.0"
MATERIAL_CONVERTER_VERSION = f"material-image-v1;pypdf={EXPECTED_PYPDF_VERSION};pillow={EXPECTED_PILLOW_VERSION}"
MIN_DPI = 1.0
MAX_DPI = 4800.0
MIN_PAGE_PT = 1.0
MAX_PAGE_PT = 14400.0
A4_PORTRAIT_PT = (595.28, 841.89)
A4_LANDSCAPE_PT = (841.89, 595.28)
MAX_PAGE_SIZE_TOLERANCE_PT = 0.01


class MaterialError(Exception):
    def __init__(self, code, message):
        super().__init__(message)
        self.code = code
        self.message = message


def read_pdf(path):
    reader = PdfReader(path, strict=True)
    if reader.is_encrypted:
        raise ValueError("PDF защищён паролем")
    if not reader.pages:
        raise ValueError("PDF не содержит страниц")
    form = reader.root_object.get("/AcroForm")
    if reader.get_fields() or (form is not None and "/XFA" in form.get_object()):
        raise ValueError("PDF содержит поля формы или цифровую подпись. Нужна отдельная печатная копия")
    return reader


def geometry(page):
    return tuple(page.mediabox), tuple(page.cropbox), page.rotation, page.user_unit


def same_geometry(actual, expected):
    # PDF writers can serialize fractional coordinates with a different precision.
    return actual[2:] == expected[2:] and all(
        math.isclose(a, b, rel_tol=0.0, abs_tol=0.001)
        for left, right in zip(actual[:2], expected[:2], strict=True)
        for a, b in zip(left, right, strict=True)
    )


def bookmark(writer, item, parent=None):
    item_ref = writer.add_outline_item(item["Title"], item["Page"], parent=parent)
    for child in item["Children"]:
        bookmark(writer, child, item_ref)


def check_bookmarks(reader, actual, expected):
    position = 0
    for item in expected:
        mark = actual[position]
        if mark.title != item["Title"] or reader.get_destination_page_number(mark) != item["Page"]:
            raise ValueError("Закладка PDF указывает на неверную страницу")
        position += 1
        if item["Children"]:
            check_bookmarks(reader, actual[position], item["Children"])
            position += 1
    if position != len(actual):
        raise ValueError("Состав закладок PDF отличается от плана")


def merge(request, output):
    plan = json.loads(Path(request).read_text(encoding="utf-8"))
    writer = PdfWriter()
    expected = []
    for source in plan["Sources"]:
        reader = read_pdf(source["Path"])
        if len(reader.pages) != source["Pages"]:
            raise ValueError("Сменилось число страниц исходного PDF")
        expected.extend(geometry(page) for page in reader.pages)
        writer.append(reader, import_outline=False, excluded_fields=["/AA", "/B"])

    for page in writer.pages:
        for ref in page.get("/Annots", []):
            annotation = ref.get_object()
            for key in ("/A", "/AA"):
                annotation.pop(key, None)
    for item in plan["Bookmarks"]:
        bookmark(writer, item)
    with open(output, "xb") as stream:
        writer.write(stream)

    reader = read_pdf(output)
    if len(reader.pages) != len(expected) or any(not same_geometry(geometry(page), planned)
                                                 for page, planned in zip(reader.pages, expected, strict=True)):
        raise ValueError("При объединении изменились число, размеры или ориентация страниц")
    check_bookmarks(reader, reader.outline, plan["Bookmarks"])
    return len(reader.pages)


def image(input_path, output):
    warnings.simplefilter("error", Image.DecompressionBombWarning)
    with Image.open(input_path) as source:
        check_image_format(source)
        dpi = source.info.get("dpi")
        if dpi and source.getexif().get(274) in (5, 6, 7, 8):
            dpi = dpi[::-1]
        rgba = ImageOps.exif_transpose(source).convert("RGBA")
        rgb = Image.new("RGB", rgba.size, "white")
        rgb.paste(rgba, mask=rgba.getchannel("A"))
        width, height = rgb.size
        if dpi and all(1 <= value <= 4800 for value in dpi):
            page_size = (72 * width / dpi[0], 72 * height / dpi[1])
        else:
            paper = (841.89, 595.28) if width > height else (595.28, 841.89)
            scale = min(paper[0] / width, paper[1] / height)
            page_size = (scale * width, scale * height)

        writer = PdfWriter()
        page = writer.add_blank_page(width=page_size[0], height=page_size[1])
        pixels = DecodedStreamObject()
        pixels.set_data(rgb.tobytes())
        pixels.update({
            NameObject("/Type"): NameObject("/XObject"), NameObject("/Subtype"): NameObject("/Image"),
            NameObject("/Width"): NumberObject(width), NameObject("/Height"): NumberObject(height),
            NameObject("/ColorSpace"): NameObject("/DeviceRGB"), NameObject("/BitsPerComponent"): NumberObject(8),
        })
        page[NameObject("/Resources")] = DictionaryObject({NameObject("/XObject"): DictionaryObject({
            NameObject("/Picture"): writer._add_object(pixels.flate_encode()),
        })})
        content = DecodedStreamObject()
        content.set_data(f"q {page_size[0]:.8f} 0 0 {page_size[1]:.8f} 0 0 cm /Picture Do Q\n".encode("ascii"))
        page.replace_contents(content)
        with open(output, "xb") as stream:
            writer.write(stream)

    return len(read_pdf(output).pages)


def validate_image(path):
    warnings.simplefilter("error", Image.DecompressionBombWarning)
    with Image.open(path) as source:
        check_image_format(source)
        source.load()


def check_image_format(source):
    if source.format not in ("PNG", "JPEG") or getattr(source, "n_frames", 1) != 1:
        raise ValueError("Поддерживаются однокадровые изображения PNG и JPEG")


def _to_finite_float(value):
    if isinstance(value, bool) or value is None:
        return None
    try:
        number = float(value)
    except (TypeError, ValueError, ZeroDivisionError, OverflowError):
        return None
    return number if math.isfinite(number) else None


def _extract_material_dpi(source, exif):
    if source.format == "JPEG" and source.info.get("jfif_unit") not in (1, 2):
        if 282 in exif and 283 in exif:
            x_res = _to_finite_float(exif.get(282))
            y_res = _to_finite_float(exif.get(283))
            unit = exif.get(296, 2)
            if x_res is None or y_res is None:
                return None
            if unit == 2:
                return (x_res, y_res)
            if unit == 3:
                return (x_res * 2.54, y_res * 2.54)
            return None
    raw = source.info.get("dpi")
    if not isinstance(raw, (tuple, list)) or len(raw) != 2:
        return None
    dpi_x = _to_finite_float(raw[0])
    dpi_y = _to_finite_float(raw[1])
    if dpi_x is None or dpi_y is None:
        return None
    return (dpi_x, dpi_y)


def _compute_material_page_size(width, height, dpi, orientation):
    if dpi is not None:
        dpi_x, dpi_y = dpi
        if orientation in (5, 6, 7, 8):
            dpi_x, dpi_y = dpi_y, dpi_x
        if (MIN_DPI <= dpi_x <= MAX_DPI and MIN_DPI <= dpi_y <= MAX_DPI
                and math.isclose(dpi_x, dpi_y, rel_tol=1e-6, abs_tol=1e-6)):
            cand_w = 72.0 * width / dpi_x
            cand_h = 72.0 * height / dpi_y
            if MIN_PAGE_PT <= cand_w <= MAX_PAGE_PT and MIN_PAGE_PT <= cand_h <= MAX_PAGE_PT:
                return (cand_w, cand_h)
    paper = A4_LANDSCAPE_PT if width > height else A4_PORTRAIT_PT
    scale = min(paper[0] / width, paper[1] / height)
    page_w = scale * width
    page_h = scale * height
    if not (MIN_PAGE_PT <= page_w <= MAX_PAGE_PT and MIN_PAGE_PT <= page_h <= MAX_PAGE_PT):
        raise MaterialError("INVALID_IMAGE", "Пропорции изображения выходят за допустимые границы страницы PDF")
    return (page_w, page_h)


def _write_deterministic_rgb_pdf_to_stream(raw_rgb_bytes, width, height, page_size, stream):
    writer = PdfWriter()
    writer.metadata = None
    page = writer.add_blank_page(width=page_size[0], height=page_size[1])
    pixels = DecodedStreamObject()
    pixels.set_data(raw_rgb_bytes)
    pixels.update({
        NameObject("/Type"): NameObject("/XObject"),
        NameObject("/Subtype"): NameObject("/Image"),
        NameObject("/Width"): NumberObject(width),
        NameObject("/Height"): NumberObject(height),
        NameObject("/ColorSpace"): NameObject("/DeviceRGB"),
        NameObject("/BitsPerComponent"): NumberObject(8),
    })
    encoded = pixels.flate_encode(level=6)
    del pixels
    page[NameObject("/Resources")] = DictionaryObject({
        NameObject("/XObject"): DictionaryObject({
            NameObject("/Picture"): writer._add_object(encoded),
        }),
    })
    content = DecodedStreamObject()
    content.set_data(f"q {page_size[0]:.8f} 0 0 {page_size[1]:.8f} 0 0 cm /Picture Do Q\n".encode("ascii"))
    page.replace_contents(content)
    writer.write(stream)


def _verify_material_pdf(output_path, expected_page_size, expected_width, expected_height):
    try:
        reader = PdfReader(output_path, strict=True)
        if reader.is_encrypted:
            raise MaterialError("INVALID_IMAGE", "Сформированный PDF оказался зашифрован")
        if len(reader.pages) != 1:
            raise MaterialError("INVALID_IMAGE", "Сформированный PDF должен содержать ровно одну страницу")
        page = reader.pages[0]
        if page.rotation != 0 or page.user_unit != 1:
            raise MaterialError("INVALID_IMAGE", "Некорректная геометрия страницы сформированного PDF")
        actual_w = float(page.mediabox.width)
        actual_h = float(page.mediabox.height)
        if (abs(actual_w - expected_page_size[0]) > MAX_PAGE_SIZE_TOLERANCE_PT
                or abs(actual_h - expected_page_size[1]) > MAX_PAGE_SIZE_TOLERANCE_PT):
            raise MaterialError("INVALID_IMAGE", "Размеры страницы сформированного PDF отклоняются более чем на 0.01 pt")
        contents = page.get_contents()
        if contents is None:
            raise MaterialError("INVALID_IMAGE", "Отсутствует содержимое страницы сформированного PDF")
        contents.get_data()
        resources = page.get("/Resources")
        resources_obj = resources.get_object() if resources is not None else None
        xobjects_ref = resources_obj.get("/XObject") if resources_obj is not None else None
        xobjects = xobjects_ref.get_object() if xobjects_ref is not None else None
        picture_ref = xobjects.get("/Picture") if xobjects is not None else None
        picture = picture_ref.get_object() if picture_ref is not None else None
        if picture is None:
            raise MaterialError("INVALID_IMAGE", "В сформированном PDF отсутствует изображение")
        if (int(picture["/Width"]) != expected_width
                or int(picture["/Height"]) != expected_height
                or str(picture["/ColorSpace"]) != "/DeviceRGB"):
            raise MaterialError("INVALID_IMAGE", "Параметры растра в сформированном PDF не совпадают с ожидаемыми")
    except MaterialError:
        raise
    except Exception as exc:
        raise MaterialError("INVALID_IMAGE", "Не удалось проверить сформированный PDF") from exc


def material_image(input_path, output_path, expected_format, max_pixels_raw, max_output_bytes_raw):
    if (pypdf.__version__, PIL.__version__) != (EXPECTED_PYPDF_VERSION, EXPECTED_PILLOW_VERSION):
        raise MaterialError("UNAVAILABLE", f"Требуются pypdf {EXPECTED_PYPDF_VERSION} и Pillow {EXPECTED_PILLOW_VERSION}")

    expected = expected_format.strip().upper()
    if expected not in ("JPEG", "PNG"):
        raise MaterialError("INVALID_FORMAT", "Поддерживаются только однокадровые изображения JPEG и PNG")

    try:
        max_pixels = int(max_pixels_raw)
        max_output_bytes = int(max_output_bytes_raw)
    except (TypeError, ValueError) as exc:
        raise MaterialError("INVALID_IMAGE", "Некорректные параметры ограничений конвертации") from exc
    if max_pixels < 1 or max_output_bytes < 1:
        raise MaterialError("INVALID_IMAGE", "Некорректные параметры ограничений конвертации")

    ImageFile.LOAD_TRUNCATED_IMAGES = False
    warnings.simplefilter("error", Image.DecompressionBombWarning)

    raw_rgb_bytes = None
    out_w = 0
    out_h = 0
    page_size = None

    try:
        if expected == "PNG":
            # verify() проверяет CRC блоков до IEND, но не гарантирует целостность самого IEND.
            with open(input_path, "rb") as snapshot:
                snapshot.seek(-12, 2)
                if snapshot.read(12) != b"\x00\x00\x00\x00IEND\xaeB\x60\x82":
                    raise MaterialError("INVALID_IMAGE", "Отсутствует или повреждён завершающий блок PNG")
                snapshot.seek(0)
                with Image.open(snapshot, formats=["PNG"]) as png:
                    png.verify()

        # После verify() для декодирования нужен новый экземпляр изображения.
        with Image.open(input_path) as source:
            if source.format != expected:
                raise MaterialError("INVALID_FORMAT", "Содержимое файла не соответствует ожидаемому формату изображения")
            if getattr(source, "is_animated", False) or getattr(source, "n_frames", 1) != 1:
                raise MaterialError("MULTI_FRAME", "Многокадровые изображения (включая APNG) не поддерживаются")

            width, height = source.size
            if width < 1 or height < 1:
                raise MaterialError("INVALID_IMAGE", "Некорректные размеры изображения")
            if width * height > max_pixels:
                raise MaterialError("PIXEL_LIMIT", f"Размер изображения превышает предел {max_pixels} пикселей")

            exif = source.getexif()
            orientation = exif.get(274, 1)
            dpi = _extract_material_dpi(source, exif)

            # Полное декодирование без разрешения усечённых изображений.
            source.load()

            transposed = ImageOps.exif_transpose(source)
            rgb = None
            try:
                out_w, out_h = transposed.size
                if out_w < 1 or out_h < 1:
                    raise MaterialError("INVALID_IMAGE", "Некорректные размеры изображения после ориентации EXIF")
                if out_w * out_h > max_pixels:
                    raise MaterialError("PIXEL_LIMIT", f"Размер изображения превышает предел {max_pixels} пикселей")

                has_transparency = (
                    transposed.mode in ("RGBA", "LA", "PA", "RGBa", "La")
                    or "transparency" in transposed.info
                )
                if has_transparency:
                    rgba = transposed.convert("RGBA")
                    try:
                        rgb = Image.new("RGB", rgba.size, (255, 255, 255))
                        rgb.paste(rgba, mask=rgba.getchannel("A"))
                    finally:
                        rgba.close()
                elif transposed.mode == "RGB":
                    rgb = transposed
                else:
                    rgb = transposed.convert("RGB")

                page_size = _compute_material_page_size(out_w, out_h, dpi, orientation)
                raw_rgb_bytes = rgb.tobytes()
            finally:
                if rgb is not None and rgb is not transposed:
                    rgb.close()
                if transposed is not source:
                    transposed.close()
    except MaterialError:
        raise
    except (Image.DecompressionBombWarning, Image.DecompressionBombError) as exc:
        raise MaterialError("DECOMPRESSION_BOMB", "Изображение отклонено защитой от декомпрессионной бомбы") from exc
    except (UnidentifiedImageError, OSError, ValueError, EOFError, SyntaxError, TypeError, KeyError, IndexError) as exc:
        raise MaterialError("INVALID_IMAGE", "Изображение повреждено, усечено или имеет неподдерживаемую структуру") from exc

    output_file = Path(output_path)
    created_output = False
    try:
        with open(output_path, "xb") as stream:
            created_output = True
            _write_deterministic_rgb_pdf_to_stream(raw_rgb_bytes, out_w, out_h, page_size, stream)
        del raw_rgb_bytes
        raw_rgb_bytes = None

        output_size = output_file.stat().st_size
        if output_size < 1 or output_size > max_output_bytes:
            output_file.unlink(missing_ok=True)
            raise MaterialError("OUTPUT_TOO_LARGE", "Размер сформированного PDF превышает допустимый предел")

        _verify_material_pdf(output_path, page_size, out_w, out_h)
        return {
            "Pages": 1,
            "WidthPt": page_size[0],
            "HeightPt": page_size[1],
            "PixelWidth": out_w,
            "PixelHeight": out_h,
            "OutputBytes": output_size,
            "ConverterVersion": MATERIAL_CONVERTER_VERSION,
        }
    except MaterialError:
        if created_output:
            output_file.unlink(missing_ok=True)
        raise
    except Exception as exc:
        if created_output:
            output_file.unlink(missing_ok=True)
        raise MaterialError("CONVERTER_FAILED", "Не удалось записать подготовленный PDF") from exc


def main(action, *args):
    if action == "probe":
        if (pypdf.__version__, PIL.__version__) != (EXPECTED_PYPDF_VERSION, EXPECTED_PILLOW_VERSION):
            raise ValueError(f"Требуются pypdf {EXPECTED_PYPDF_VERSION} и Pillow {EXPECTED_PILLOW_VERSION}")
        return {"Version": f"Python {sys.version.split()[0]}, pypdf {pypdf.__version__}, Pillow {PIL.__version__}"}
    if action == "inspect":
        reader = read_pdf(args[0])
        for page in reader.pages:
            geometry(page)
            contents = page.get_contents()
            if contents is not None:
                contents.get_data()
        return {"Pages": len(reader.pages)}
    if action == "image":
        return {"Pages": image(*args)}
    if action == "material_image":
        if len(args) != 5:
            raise MaterialError("CONVERTER_FAILED", "Некорректное число аргументов операции material_image")
        return material_image(*args)
    if action == "check_image":
        validate_image(*args)
        return {}
    if action == "merge":
        return {"Pages": merge(*args)}
    raise ValueError("Неизвестная операция PDF")


if __name__ == "__main__":
    try:
        print(json.dumps(main(*sys.argv[1:]), ensure_ascii=False))
    except MaterialError as exc:
        print(f"MATERIAL_ERROR:{exc.code}:{exc.message}", file=sys.stderr)
        sys.exit(1)
    except Exception as exc:
        print(f"{type(exc).__name__}: {exc}", file=sys.stderr)
        sys.exit(1)
