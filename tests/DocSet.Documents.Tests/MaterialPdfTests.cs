using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DocSet.Application.Library;
using DocSet.Application.Objects;
using DocSet.Application.Recognition;
using DocSet.Documents.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Writer;

namespace DocSet.Documents.Tests;

public sealed class MaterialPdfTests
{
    private const double PageTolerancePt = 0.01;

    [Fact]
    public async Task Probe_succeeds_without_LibreOffice_using_resolved_python_worker()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        Assert.Equal(PdfComponentSource.Missing, resolution.LibreOffice.Source);
        Assert.NotEqual(PdfComponentSource.Missing, resolution.Python.Source);

        var engine = new LocalPdfBatchEngine(resolution);
        string syncVersion = engine.CheckPythonAvailability(CancellationToken.None);
        Assert.Contains("pypdf 6.21.4", syncVersion);
        Assert.Contains("Pillow 13.0.0", syncVersion);

        // CheckAvailability по-прежнему требует LibreOffice для пакетного выпуска.
        var officeError = Assert.Throws<IOException>(() => engine.CheckAvailability(CancellationToken.None));
        Assert.Contains("LibreOffice", officeError.Message);

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);
        string asyncVersion = await preparer.CheckWorkerAvailabilityAsync();
        Assert.Contains("pypdf 6.21.4", asyncVersion);
        Assert.Contains("Pillow 13.0.0", asyncVersion);
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Pdf_1_and_250_pages_and_AcroForm_pass_without_rebuilding_and_without_python_worker()
    {
        using var dir = new TempDir();
        var noWorkerResolution = new PdfRuntimeResolution(
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            Path.Combine(dir.Root, "missing_worker.py"));
        var preparer = new LocalMaterialPdfPreparer(noWorkerResolution, tempRoot: dir.PrepTempRoot);

        string onePagePath = Path.Combine(dir.Inputs, "single.pdf");
        WriteSimplePdf(onePagePath, pageCount: 1);

        string maxPagesPath = Path.Combine(dir.Inputs, "max_250.PDF");
        WriteSimplePdf(maxPagesPath, pageCount: RecognitionLimits.MaxPagesPerFile);

        string acroFormPath = Path.Combine(dir.Inputs, "with_form.pdf");
        RunPythonScript(
            RequirePythonResolution().Python.Path,
            """
            import sys
            from pypdf import PdfWriter
            from pypdf.generic import ArrayObject, DictionaryObject, NameObject, NumberObject, TextStringObject

            writer = PdfWriter()
            page = writer.add_blank_page(width=595.28, height=841.89)
            field = DictionaryObject({
                NameObject("/FT"): NameObject("/Tx"),
                NameObject("/T"): TextStringObject("DocNumber"),
                NameObject("/V"): TextStringObject("A-01"),
                NameObject("/Subtype"): NameObject("/Widget"),
                NameObject("/Rect"): ArrayObject([NumberObject(50), NumberObject(700), NumberObject(200), NumberObject(720)]),
            })
            field_ref = writer._add_object(field)
            page[NameObject("/Annots")] = ArrayObject([field_ref])
            writer.root_object[NameObject("/AcroForm")] = DictionaryObject({
                NameObject("/Fields"): ArrayObject([field_ref]),
            })
            with open(sys.argv[1], "wb") as stream:
                writer.write(stream)
            """,
            acroFormPath);

        foreach (var (path, expectedPages, expectedVersionName) in new[]
        {
            (onePagePath, 1, "single.pdf"),
            (maxPagesPath, 250, "max_250.pdf"),
            (acroFormPath, 1, "with_form.pdf"),
        })
        {
            byte[] originalBytes = File.ReadAllBytes(path);
            string expectedSha = Convert.ToHexString(SHA256.HashData(originalBytes));

            using var result = await preparer.PrepareAsync(path);
            Assert.True(result.IsSuccess, result.FailureMessage);
            var prepared = result.Prepared!;

            Assert.False(prepared.WasConverted);
            Assert.Equal(expectedPages, prepared.PageCount);
            Assert.Equal(originalBytes.LongLength, prepared.PdfLength);
            Assert.Equal(expectedSha, prepared.SourceSha256);
            Assert.Equal(expectedSha, prepared.PdfSha256);
            Assert.Equal(expectedVersionName, prepared.VersionFileName);
            Assert.NotEqual(Path.GetFullPath(path), Path.GetFullPath(prepared.PdfPath));
            Assert.StartsWith(dir.PrepTempRoot, Path.GetFullPath(prepared.PdfPath),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            Assert.Equal(originalBytes, File.ReadAllBytes(prepared.PdfPath));

            prepared.Dispose();
            Assert.True(prepared.IsDisposed);
            Assert.Throws<ObjectDisposedException>(() => _ = prepared.PdfPath);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Exif_orientations_1_through_8_orient_asymmetric_color_table_and_swap_dpi_5_to_8(int orientation)
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        string imagePath = Path.Combine(dir.Inputs, $"exif_{orientation}.JPG");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import ExifTags, Image, ImageDraw
            from PIL.TiffImagePlugin import IFDRational

            out_path = sys.argv[1]
            orientation = int(sys.argv[2])

            # Асимметричная таблица 120x80: 4 цветных угла + белый центр + рамка таблицы.
            upright = Image.new("RGB", (120, 80), (255, 255, 255))
            draw = ImageDraw.Draw(upright)
            draw.rectangle((0, 0, 39, 29), fill=(255, 0, 0))       # Top-Left: Red
            draw.rectangle((80, 0, 119, 29), fill=(0, 255, 0))     # Top-Right: Green
            draw.rectangle((0, 50, 39, 79), fill=(0, 0, 255))      # Bottom-Left: Blue
            draw.rectangle((80, 50, 119, 79), fill=(255, 255, 0))  # Bottom-Right: Yellow
            draw.rectangle((44, 34, 76, 46), outline=(20, 20, 20), width=1)

            inverse_ops = {
                1: None,
                2: Image.Transpose.FLIP_LEFT_RIGHT,
                3: Image.Transpose.ROTATE_180,
                4: Image.Transpose.FLIP_TOP_BOTTOM,
                5: Image.Transpose.TRANSPOSE,
                6: Image.Transpose.ROTATE_90,
                7: Image.Transpose.TRANSVERSE,
                8: Image.Transpose.ROTATE_270,
            }
            op = inverse_ops[orientation]
            stored = upright if op is None else upright.transpose(op)

            exif = Image.Exif()
            exif[ExifTags.Base.Orientation] = orientation
            exif[ExifTags.Base.Make] = "TestCameraMake"
            exif[ExifTags.Base.Model] = "TestCameraModel"
            exif[ExifTags.Base.Software] = "SecretSoftware"
            exif[ExifTags.IFD.GPSInfo] = {
                ExifTags.GPS.GPSVersionID: bytes((2, 3, 0, 0)),
                ExifTags.GPS.GPSLatitudeRef: "N",
                ExifTags.GPS.GPSLatitude: tuple(map(IFDRational, (55, 45, 12))),
                ExifTags.GPS.GPSLongitudeRef: "E",
                ExifTags.GPS.GPSLongitude: tuple(map(IFDRational, (37, 37, 4))),
            }

            stored.save(out_path, format="JPEG", quality=98, subsampling=0, dpi=(144, 144), exif=exif)
            """,
            imagePath,
            orientation.ToString(CultureInfo.InvariantCulture));

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);
        using (var result = await preparer.PrepareAsync(imagePath))
        {
            Assert.True(result.IsSuccess, result.FailureMessage);
            var prepared = result.Prepared!;

            Assert.True(prepared.WasConverted);
            Assert.Equal(1, prepared.PageCount);
            Assert.Equal($"exif_{orientation}.pdf", prepared.VersionFileName);
            Assert.Equal(LocalMaterialPdfPreparer.ConverterVersion, prepared.ConverterVersion);
            Assert.NotEqual(prepared.SourceSha256, prepared.PdfSha256);

            // Проверка декодированного потока и геометрии через PdfPig (не только заголовка).
            using (var stream = File.OpenRead(prepared.PdfPath))
            using (var doc = PdfDocument.Open(stream))
            {
                Assert.Equal(1, doc.NumberOfPages);
                var page = doc.GetPage(1);
                // 72 * 120 / 144 = 60.0 pt; 72 * 80 / 144 = 40.0 pt
                Assert.InRange(Math.Abs(page.Width - 60.0), 0.0, PageTolerancePt);
                Assert.InRange(Math.Abs(page.Height - 40.0), 0.0, PageTolerancePt);

                var pdfImage = Assert.Single(page.GetImages());
                Assert.Equal(120, pdfImage.WidthInSamples);
                Assert.Equal(80, pdfImage.HeightInSamples);
                Assert.Equal(8, pdfImage.BitsPerComponent);
                Assert.True(pdfImage.TryGetBytesAsMemory(out var decoded));
                Assert.Equal(120 * 80 * 3, decoded.Length);

                AssertPixelNear(decoded.Span, 120, 15, 15, 255, 0, 0, tolerance: 25);     // TL Red
                AssertPixelNear(decoded.Span, 120, 100, 15, 0, 255, 0, tolerance: 25);    // TR Green
                AssertPixelNear(decoded.Span, 120, 15, 65, 0, 0, 255, tolerance: 25);     // BL Blue
                AssertPixelNear(decoded.Span, 120, 100, 65, 255, 255, 0, tolerance: 25);  // BR Yellow
                AssertPixelNear(decoded.Span, 120, 60, 40, 255, 255, 255, tolerance: 15); // Center White
            }

            // В PDF не должно быть EXIF/GPS/путей/метаданных.
            string rawAscii = Encoding.Latin1.GetString(File.ReadAllBytes(prepared.PdfPath));
            Assert.DoesNotContain("TestCameraMake", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain("TestCameraModel", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain("SecretSoftware", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain($"exif_{orientation}", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain("/Producer", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain("/CreationDate", rawAscii, StringComparison.Ordinal);
            Assert.DoesNotContain("prep-", rawAscii, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Color_modes_progressive_cmyk_jpeg_and_transparent_palette_grayscale_png_flatten_to_rgb_on_white()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        string progressiveJpg = Path.Combine(dir.Inputs, "progressive.jpg");
        string cmykJpg = Path.Combine(dir.Inputs, "cmyk.jpeg");
        string rgbaPng = Path.Combine(dir.Inputs, "transparent_rgba.png");
        string palettePng = Path.Combine(dir.Inputs, "palette_trns.png");
        string grayscalePng = Path.Combine(dir.Inputs, "grayscale.png");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import Image, ImageDraw

            prog_path, cmyk_path, rgba_path, pal_path, gray_path = sys.argv[1:6]

            # 1. Progressive JPEG
            prog = Image.new("RGB", (60, 40), (255, 255, 255))
            d = ImageDraw.Draw(prog)
            d.rectangle((0, 0, 29, 19), fill=(255, 0, 0))
            d.rectangle((30, 0, 59, 19), fill=(0, 255, 0))
            d.rectangle((0, 20, 29, 39), fill=(0, 0, 255))
            prog.save(prog_path, format="JPEG", quality=98, subsampling=0, progressive=True)

            # 2. CMYK JPEG
            cmyk = Image.new("CMYK", (60, 40), (0, 0, 0, 0))
            dc = ImageDraw.Draw(cmyk)
            dc.rectangle((0, 0, 29, 19), fill=(0, 255, 255, 0))    # Red
            dc.rectangle((30, 0, 59, 19), fill=(255, 0, 255, 0))   # Green
            dc.rectangle((0, 20, 29, 39), fill=(255, 255, 0, 0))   # Blue
            cmyk.save(cmyk_path, format="JPEG", quality=95)

            # 3. Transparent RGBA PNG
            rgba = Image.new("RGBA", (60, 40), (0, 0, 0, 0))       # Fully transparent -> white
            dr = ImageDraw.Draw(rgba)
            dr.rectangle((0, 0, 29, 19), fill=(255, 0, 0, 255))    # Opaque Red
            dr.rectangle((0, 20, 29, 39), fill=(255, 0, 0, 128))   # 50% Red over white -> ~(255, 127, 127)
            dr.rectangle((30, 20, 59, 39), fill=(0, 0, 255, 255))  # Opaque Blue
            rgba.save(rgba_path, format="PNG")

            # 4. Palette PNG with tRNS transparency (index 0 transparent)
            pal = Image.new("P", (40, 40), 0)
            palette = [0, 0, 0,  255, 0, 0,  0, 0, 255] + [0] * (256 * 3 - 9)
            pal.putpalette(palette)
            for y in range(20):
                for x in range(20):
                    pal.putpixel((x, y), 1)
            for y in range(20, 40):
                for x in range(20, 40):
                    pal.putpixel((x, y), 2)
            pal.save(pal_path, format="PNG", transparency=0)

            # 5. Grayscale PNG
            gray = Image.new("L", (40, 40), 255)
            dg = ImageDraw.Draw(gray)
            dg.rectangle((0, 0, 19, 19), fill=40)
            gray.save(gray_path, format="PNG")
            """,
            progressiveJpg, cmykJpg, rgbaPng, palettePng, grayscalePng);

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        // Progressive JPEG
        using (var res = await preparer.PrepareAsync(progressiveJpg))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            var (w, h, bytes) = ReadSinglePdfImageRgb(res.Prepared!.PdfPath);
            Assert.Equal((60, 40), (w, h));
            AssertPixelNear(bytes, w, 10, 10, 255, 0, 0, 25);
            AssertPixelNear(bytes, w, 45, 10, 0, 255, 0, 25);
            AssertPixelNear(bytes, w, 10, 30, 0, 0, 255, 25);
            AssertPixelNear(bytes, w, 45, 30, 255, 255, 255, 15);
        }

        // CMYK JPEG
        using (var res = await preparer.PrepareAsync(cmykJpg))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            var (w, h, bytes) = ReadSinglePdfImageRgb(res.Prepared!.PdfPath);
            Assert.Equal((60, 40), (w, h));
            AssertPixelNear(bytes, w, 10, 10, 255, 0, 0, 25);
            AssertPixelNear(bytes, w, 45, 10, 0, 255, 0, 25);
            AssertPixelNear(bytes, w, 10, 30, 0, 0, 255, 25);
            AssertPixelNear(bytes, w, 45, 30, 255, 255, 255, 15);
        }

        // Transparent RGBA PNG -> белый фон
        using (var res = await preparer.PrepareAsync(rgbaPng))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            var (w, h, bytes) = ReadSinglePdfImageRgb(res.Prepared!.PdfPath);
            Assert.Equal((60, 40), (w, h));
            AssertPixelNear(bytes, w, 10, 10, 255, 0, 0, 0);        // Opaque Red
            AssertPixelNear(bytes, w, 45, 10, 255, 255, 255, 0);    // Transparent -> pure White
            AssertPixelNear(bytes, w, 10, 30, 255, 127, 127, 3);    // 50% Red over White
            AssertPixelNear(bytes, w, 45, 30, 0, 0, 255, 0);        // Opaque Blue
        }

        // Palette P + tRNS -> белый фон
        using (var res = await preparer.PrepareAsync(palettePng))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            var (w, h, bytes) = ReadSinglePdfImageRgb(res.Prepared!.PdfPath);
            Assert.Equal((40, 40), (w, h));
            AssertPixelNear(bytes, w, 5, 5, 255, 0, 0, 0);          // Palette Red
            AssertPixelNear(bytes, w, 30, 5, 255, 255, 255, 0);     // Transparent index 0 -> pure White
            AssertPixelNear(bytes, w, 30, 30, 0, 0, 255, 0);        // Palette Blue
        }

        // Grayscale L -> RGB
        using (var res = await preparer.PrepareAsync(grayscalePng))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            var (w, h, bytes) = ReadSinglePdfImageRgb(res.Prepared!.PdfPath);
            Assert.Equal((40, 40), (w, h));
            AssertPixelNear(bytes, w, 5, 5, 40, 40, 40, 0);
            AssertPixelNear(bytes, w, 30, 30, 255, 255, 255, 0);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Dpi_geometry_uses_isotropic_dpi_1_to_4800_and_falls_back_to_a4_when_missing_anisotropic_or_implausible()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();

        string iso300 = Path.Combine(dir.Inputs, "iso300.png");
        string noDpiPortrait = Path.Combine(dir.Inputs, "nodpi_portrait.png");
        string noDpiLandscape = Path.Combine(dir.Inputs, "nodpi_landscape.png");
        string anisoDpi = Path.Combine(dir.Inputs, "aniso.jpg");
        string tooHighDpi = Path.Combine(dir.Inputs, "highdpi.jpg");
        string hugeGeomDpi = Path.Combine(dir.Inputs, "huge_geom.jpg");
        string tinyGeomDpi = Path.Combine(dir.Inputs, "tiny_geom.png");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import Image

            iso300, nodpi_p, nodpi_l, aniso, high_dpi, huge_geom, tiny_geom = sys.argv[1:8]

            Image.new("RGB", (300, 600), "white").save(iso300, format="PNG", dpi=(300, 300))
            Image.new("RGB", (200, 400), "white").save(nodpi_p, format="PNG")
            Image.new("RGB", (400, 200), "white").save(nodpi_l, format="PNG")
            Image.new("RGB", (300, 200), "white").save(aniso, format="JPEG", dpi=(300, 150))
            Image.new("RGB", (600, 400), "white").save(high_dpi, format="JPEG", dpi=(6000, 6000))
            Image.new("RGB", (300, 200), "white").save(huge_geom, format="JPEG", dpi=(1, 1))
            Image.new("RGB", (10, 10), "white").save(tiny_geom, format="PNG", dpi=(4800, 4800))
            """,
            iso300, noDpiPortrait, noDpiLandscape, anisoDpi, tooHighDpi, hugeGeomDpi, tinyGeomDpi);

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        // 1. Isotropic 300 DPI: 72 * 300 / 300 = 72 pt, 72 * 600 / 300 = 144 pt
        await AssertPageSizeAsync(preparer, iso300, 72.0, 144.0);
        // 2. Missing DPI portrait 200x400 -> A4 portrait scale = 841.89/400 = 2.104725 -> 420.945 x 841.89
        await AssertPageSizeAsync(preparer, noDpiPortrait, 420.945, 841.89);
        // 3. Missing DPI landscape 400x200 -> A4 landscape scale = 841.89/400 = 2.104725 -> 841.89 x 420.945
        await AssertPageSizeAsync(preparer, noDpiLandscape, 841.89, 420.945);
        // 4. Anisotropic DPI (300, 150) on 300x200 -> A4 landscape 841.89 x 561.26
        await AssertPageSizeAsync(preparer, anisoDpi, 841.89, 561.26);
        // 5. Out-of-range DPI (6000, 6000) on 600x400 -> A4 landscape 841.89 x 561.26
        await AssertPageSizeAsync(preparer, tooHighDpi, 841.89, 561.26);
        // 6. Implausible geometry (> 14400 pt: 72*300/1 = 21600 pt) -> A4 landscape 841.89 x 561.26
        await AssertPageSizeAsync(preparer, hugeGeomDpi, 841.89, 561.26);
        // 7. Implausible geometry (< 1 pt: 72*10/4800 = 0.15 pt) -> A4 portrait square 595.28 x 595.28
        await AssertPageSizeAsync(preparer, tinyGeomDpi, 595.28, 595.28);

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Deterministic_sha_matches_across_separate_processes_and_renamed_copies_without_leaking_metadata()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();

        string folderA = Directory.CreateDirectory(Path.Combine(dir.Inputs, "folder_a")).FullName;
        string folderB = Directory.CreateDirectory(Path.Combine(dir.Inputs, "folder_b")).FullName;
        string pathA = Path.Combine(folderA, "Секретный_договор_999.JPG");
        string pathB = Path.Combine(folderB, "renamed_copy_abc.jpeg");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import ExifTags, Image, ImageDraw
            from PIL.TiffImagePlugin import IFDRational

            im = Image.new("RGB", (80, 60), (245, 245, 245))
            d = ImageDraw.Draw(im)
            d.rectangle((5, 5, 35, 25), fill=(180, 30, 40))
            d.rectangle((45, 30, 75, 55), fill=(20, 90, 170))
            exif = Image.Exif()
            exif[ExifTags.Base.Make] = "UniqueSecretCamera"
            exif[ExifTags.Base.Software] = "UniqueSecretEditor"
            exif[ExifTags.IFD.GPSInfo] = {
                ExifTags.GPS.GPSLatitudeRef: "N",
                ExifTags.GPS.GPSLatitude: tuple(map(IFDRational, (55, 45, 0))),
            }
            im.save(sys.argv[1], format="JPEG", quality=92, dpi=(150, 150), exif=exif)
            """,
            pathA);
        File.Copy(pathA, pathB, overwrite: false);

        string tempRootA = Path.Combine(dir.Root, "temp_a");
        string tempRootB = Path.Combine(dir.Root, "temp_b");

        // Два независимых экземпляра preparer -> два отдельных процесса worker и два разных temp-каталога.
        var preparerA = new LocalMaterialPdfPreparer(resolution, tempRoot: tempRootA);
        var preparerB = new LocalMaterialPdfPreparer(resolution, tempRoot: tempRootB);

        using var resultA = await preparerA.PrepareAsync(pathA);
        using var resultB = await preparerB.PrepareAsync(pathB);

        Assert.True(resultA.IsSuccess, resultA.FailureMessage);
        Assert.True(resultB.IsSuccess, resultB.FailureMessage);

        Assert.Equal(resultA.Prepared!.SourceSha256, resultB.Prepared!.SourceSha256);
        Assert.Equal(resultA.Prepared.PdfSha256, resultB.Prepared.PdfSha256);
        byte[] bytesA = File.ReadAllBytes(resultA.Prepared.PdfPath);
        byte[] bytesB = File.ReadAllBytes(resultB.Prepared.PdfPath);
        Assert.Equal(bytesA, bytesB);

        string rawPdf = Encoding.Latin1.GetString(bytesA);
        Assert.DoesNotContain("UniqueSecretCamera", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("UniqueSecretEditor", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("renamed_copy_abc", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("temp_a", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("temp_b", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("prep-", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("/Producer", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("/CreationDate", rawPdf, StringComparison.Ordinal);
        Assert.DoesNotContain("/ModDate", rawPdf, StringComparison.Ordinal);

        resultA.Dispose();
        resultB.Dispose();
        Assert.Empty(Directory.GetFileSystemEntries(tempRootA));
        Assert.Empty(Directory.GetFileSystemEntries(tempRootB));
    }

    [Fact]
    public async Task File_size_limits_accept_150_MiB_and_reject_empty_and_150_MiB_plus_one_and_oversized_output()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        // 1. 0 байт -> EmptyFile
        string emptyPdf = Path.Combine(dir.Inputs, "empty.pdf");
        string emptyPng = Path.Combine(dir.Inputs, "empty.png");
        File.WriteAllBytes(emptyPdf, []);
        File.WriteAllBytes(emptyPng, []);

        using (var res = await preparer.PrepareAsync(emptyPdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.EmptyFile, res.FailureKind);
        using (var res = await preparer.PrepareAsync(emptyPng))
            Assert.Equal(MaterialPdfPreparationFailureKind.EmptyFile, res.FailureKind);

        // 2. Ровно 150 MiB (157_286_400 байт) валидный PDF -> успех без пересборки
        string exactMaxPdf = Path.Combine(dir.Inputs, "exact_150mib.pdf");
        WriteExactSizeValidPdf(exactMaxPdf, RecognitionLimits.MaxFileBytes);
        Assert.Equal(RecognitionLimits.MaxFileBytes, new FileInfo(exactMaxPdf).Length);
        using (var res = await preparer.PrepareAsync(exactMaxPdf))
        {
            Assert.True(res.IsSuccess, res.FailureMessage);
            Assert.Equal(RecognitionLimits.MaxFileBytes, res.Prepared!.PdfLength);
            Assert.Equal(1, res.Prepared.PageCount);
            Assert.False(res.Prepared.WasConverted);
            Assert.Equal(res.Prepared.SourceSha256, res.Prepared.PdfSha256);
        }
        File.Delete(exactMaxPdf);

        // 3. 150 MiB + 1 байт -> FileTooLarge до хеширования
        string overMaxPdf = Path.Combine(dir.Inputs, "over_150mib.pdf");
        using (var fs = new FileStream(overMaxPdf, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            fs.Write("%PDF-1.4\n"u8);
            fs.SetLength(RecognitionLimits.MaxFileBytes + 1);
        }
        using (var res = await preparer.PrepareAsync(overMaxPdf))
        {
            Assert.Equal(MaterialPdfPreparationFailureKind.FileTooLarge, res.FailureKind);
            Assert.Null(res.SourceSha256);
        }
        File.Delete(overMaxPdf);

        // 4. Выходной PDF превышает предел -> OutputTooLarge
        string noiseJpg = Path.Combine(dir.Inputs, "noise.jpg");
        RunPythonScript(
            resolution.Python.Path,
            """
            import random, sys
            from PIL import Image

            rng = random.Random(42)
            raw = bytes(rng.getrandbits(8) for _ in range(64 * 64 * 3))
            im = Image.frombytes("RGB", (64, 64), raw)
            im.save(sys.argv[1], format="JPEG", quality=45)
            """,
            noiseJpg);
        Assert.True(new FileInfo(noiseJpg).Length < 4096);

        var tightOutputPreparer = new LocalMaterialPdfPreparer(
            resolution,
            tempRoot: dir.PrepTempRoot,
            maxFileBytes: RecognitionLimits.MaxFileBytes,
            maxOutputBytes: 4096);
        using (var res = await tightOutputPreparer.PrepareAsync(noiseJpg))
        {
            Assert.Equal(MaterialPdfPreparationFailureKind.OutputTooLarge, res.FailureKind);
            Assert.NotNull(res.SourceSha256);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Pixel_limits_accept_64_MP_and_reject_above_64_MP_and_decompression_bomb()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        string exact64Mp = Path.Combine(dir.Inputs, "exact_64mp.png");
        string over64Mp = Path.Combine(dir.Inputs, "over_64mp.png");
        string bombPng = Path.Combine(dir.Inputs, "bomb_144mp.png");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import Image

            Image.MAX_IMAGE_PIXELS = None
            p64, p_over, p_bomb = sys.argv[1:4]
            Image.new("1", (8000, 8000), 1).save(p64, format="PNG")
            Image.new("1", (8001, 8000), 1).save(p_over, format="PNG")
            Image.new("1", (12000, 12000), 1).save(p_bomb, format="PNG")
            """,
            exact64Mp, over64Mp, bombPng);

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        using (var ok = await preparer.PrepareAsync(exact64Mp))
        {
            Assert.True(ok.IsSuccess, ok.FailureMessage);
            Assert.Equal(1, ok.Prepared!.PageCount);
            Assert.True(ok.Prepared.WasConverted);
            using var stream = File.OpenRead(ok.Prepared.PdfPath);
            using var doc = PdfDocument.Open(stream);
            var image = Assert.Single(doc.GetPage(1).GetImages());
            Assert.Equal(8000, image.WidthInSamples);
            Assert.Equal(8000, image.HeightInSamples);
        }

        using (var over = await preparer.PrepareAsync(over64Mp))
            Assert.Equal(MaterialPdfPreparationFailureKind.ImagePixelLimitExceeded, over.FailureKind);

        using (var bomb = await preparer.PrepareAsync(bombPng))
            Assert.Equal(MaterialPdfPreparationFailureKind.DecompressionBomb, bomb.FailureKind);

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Invalid_inputs_reject_251_pages_password_pdf_apng_truncated_corrupt_and_spoofed_extensions()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        string pdf251 = Path.Combine(dir.Inputs, "pages_251.pdf");
        WriteSimplePdf(pdf251, pageCount: RecognitionLimits.MaxPagesPerFile + 1);

        string encryptedPdf = Path.Combine(dir.Inputs, "encrypted.pdf");
        string apngPath = Path.Combine(dir.Inputs, "animated.png");
        string validJpg = Path.Combine(dir.Inputs, "valid.jpg");
        string validPng = Path.Combine(dir.Inputs, "valid.png");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import Image, ImageDraw
            from pypdf import PdfWriter

            enc_pdf, apng_path, jpg_path, png_path = sys.argv[1:5]

            writer = PdfWriter()
            writer.add_blank_page(width=595.28, height=841.89)
            writer.encrypt("secret-pass-123")
            with open(enc_pdf, "wb") as stream:
                writer.write(stream)

            f1 = Image.new("RGB", (32, 32), (255, 0, 0))
            f2 = Image.new("RGB", (32, 32), (0, 0, 255))
            f1.save(apng_path, format="PNG", save_all=True, append_images=[f2], duration=100, loop=0)

            im = Image.new("RGB", (200, 200), (240, 240, 240))
            d = ImageDraw.Draw(im)
            for i in range(0, 200, 7):
                d.line([(0, i), (199, 199 - i)], fill=(i % 255, (i * 3) % 255, (i * 7) % 255), width=2)
            im.save(jpg_path, format="JPEG", quality=95)
            im.save(png_path, format="PNG")
            """,
            encryptedPdf, apngPath, validJpg, validPng);

        string truncatedJpg = Path.Combine(dir.Inputs, "truncated.jpg");
        byte[] jpgBytes = File.ReadAllBytes(validJpg);
        File.WriteAllBytes(truncatedJpg, jpgBytes[..(jpgBytes.Length / 2)]);

        string truncatedPng = Path.Combine(dir.Inputs, "truncated.png");
        byte[] pngBytes = File.ReadAllBytes(validPng);
        File.WriteAllBytes(truncatedPng, pngBytes[..(pngBytes.Length / 2)]);

        // Растр целиком декодируется, отсутствует только IEND либо повреждена контрольная сумма.
        Assert.True(pngBytes.AsSpan(pngBytes.Length - 8, 4).SequenceEqual("IEND"u8));
        string missingEnd = Path.Combine(dir.Inputs, "missing_iend.png");
        File.WriteAllBytes(missingEnd, pngBytes[..^12]);
        string badEnd = Path.Combine(dir.Inputs, "bad_iend_crc.png");
        byte[] badCrc = (byte[])pngBytes.Clone();
        badCrc[^1] ^= 1;
        File.WriteAllBytes(badEnd, badCrc);
        string badData = Path.Combine(dir.Inputs, "bad_idat_crc.png");
        int idat = pngBytes.AsSpan().IndexOf("IDAT"u8);
        Assert.True(idat >= 4);
        int dataLength = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(idat - 4, 4));
        badCrc = (byte[])pngBytes.Clone();
        badCrc[idat + 4 + dataLength] ^= 1;
        File.WriteAllBytes(badData, badCrc);

        string corruptPdf = Path.Combine(dir.Inputs, "corrupt.pdf");
        File.WriteAllBytes(corruptPdf, Encoding.ASCII.GetBytes("%PDF-1.4\nthis is not valid pdf content\n%%EOF"));

        string pngAsJpg = Path.Combine(dir.Inputs, "spoof_png_as.jpg");
        File.WriteAllBytes(pngAsJpg, pngBytes);

        string jpgAsPng = Path.Combine(dir.Inputs, "spoof_jpg_as.png");
        File.WriteAllBytes(jpgAsPng, jpgBytes);

        string pngAsPdf = Path.Combine(dir.Inputs, "spoof_png_as.pdf");
        File.WriteAllBytes(pngAsPdf, pngBytes);

        string unsupportedTxt = Path.Combine(dir.Inputs, "notes.txt");
        File.WriteAllText(unsupportedTxt, "text");

        string missingPdf = Path.Combine(dir.Inputs, "does_not_exist.pdf");

        using (var r = await preparer.PrepareAsync(pdf251))
            Assert.Equal(MaterialPdfPreparationFailureKind.TooManyPages, r.FailureKind);
        using (var r = await preparer.PrepareAsync(encryptedPdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.PasswordProtectedPdf, r.FailureKind);
        using (var r = await preparer.PrepareAsync(apngPath))
            Assert.Equal(MaterialPdfPreparationFailureKind.MultiFrameImage, r.FailureKind);
        using (var r = await preparer.PrepareAsync(truncatedJpg))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidImage, r.FailureKind);
        using (var r = await preparer.PrepareAsync(truncatedPng))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidImage, r.FailureKind);
        foreach (string damaged in new[] { missingEnd, badEnd, badData })
        {
            using var result = await preparer.PrepareAsync(damaged);
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidImage, result.FailureKind);
            Assert.Null(result.Prepared);
            Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
        }
        using (var valid = await preparer.PrepareAsync(validPng))
            Assert.True(valid.IsSuccess, valid.FailureMessage);
        using (var r = await preparer.PrepareAsync(corruptPdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidPdf, r.FailureKind);
        using (var r = await preparer.PrepareAsync(pngAsJpg))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidImage, r.FailureKind);
        using (var r = await preparer.PrepareAsync(jpgAsPng))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidImage, r.FailureKind);
        using (var r = await preparer.PrepareAsync(pngAsPdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.InvalidPdf, r.FailureKind);
        using (var r = await preparer.PrepareAsync(unsupportedTxt))
            Assert.Equal(MaterialPdfPreparationFailureKind.UnsupportedFormat, r.FailureKind);
        using (var r = await preparer.PrepareAsync(missingPdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.SourceNotFound, r.FailureKind);

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Source_tampering_and_links_are_rejected_and_temp_cleaned()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        string targetDir = Directory.CreateDirectory(Path.Combine(dir.Inputs, "real_dir")).FullName;
        string realPdf = Path.Combine(targetDir, "doc.pdf");
        WriteSimplePdf(realPdf, pageCount: 1);

        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        if (OperatingSystem.IsWindows())
        {
            string junctionDir = Path.Combine(dir.Inputs, "dir_junction");
            string hardLink = Path.Combine(dir.Inputs, "hardlink.pdf");
            CreateWindowsLink("Junction", junctionDir, targetDir);
            CreateWindowsLink("HardLink", hardLink, realPdf);
            try
            {
                using (var viaJunction = await preparer.PrepareAsync(Path.Combine(junctionDir, "doc.pdf")))
                    Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, viaJunction.FailureKind);
                using (var viaHardLink = await preparer.PrepareAsync(hardLink))
                    Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, viaHardLink.FailureKind);
            }
            finally
            {
                if (new DirectoryInfo(junctionDir).LinkTarget is not null)
                    Directory.Delete(junctionDir);
            }
        }
        else
        {
            string fileLink = Path.Combine(dir.Inputs, "file_symlink.pdf");
            string dirLink = Path.Combine(dir.Inputs, "dir_symlink");
            string brokenLink = Path.Combine(dir.Inputs, "broken_symlink.pdf");
            File.CreateSymbolicLink(fileLink, realPdf);
            Directory.CreateSymbolicLink(dirLink, targetDir);
            File.CreateSymbolicLink(brokenLink, Path.Combine(dir.Inputs, "nonexistent_target.pdf"));

            using (var r1 = await preparer.PrepareAsync(fileLink))
                Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, r1.FailureKind);
            using (var r2 = await preparer.PrepareAsync(Path.Combine(dirLink, "doc.pdf")))
                Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, r2.FailureKind);
            using (var r3 = await preparer.PrepareAsync(brokenLink))
                Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, r3.FailureKind);

            if (OperatingSystem.IsLinux())
            {
                string hardLink = Path.Combine(dir.Inputs, "hardlink.pdf");
                RunPythonScript(resolution.Python.Path, "import os, sys; os.link(sys.argv[1], sys.argv[2])", realPdf, hardLink);
                foreach (string path in new[] { realPdf, hardLink })
                {
                    using var result = await preparer.PrepareAsync(path);
                    Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, result.FailureKind);
                    Assert.Null(result.SourceSha256);
                }
                Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
            }
        }

        // Подмена содержимого исходника после снятия снимка -> SourceChangedDuringRead
        string mutablePdf = Path.Combine(dir.Inputs, "mutable.pdf");
        WriteSimplePdf(mutablePdf, pageCount: 1);
        var tamperingPreparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot)
        {
            OnAfterSnapshotBeforeValidation = path =>
            {
                WriteSimplePdf(path, pageCount: 2);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));
            }
        };
        using (var changed = await tamperingPreparer.PrepareAsync(mutablePdf))
            Assert.Equal(MaterialPdfPreparationFailureKind.SourceChangedDuringRead, changed.FailureKind);

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Linux_symlink_swap_during_open_never_reads_the_redirected_file()
    {
        if (!OperatingSystem.IsLinux())
            return;

        using var dir = new TempDir();
        string parent = Directory.CreateDirectory(Path.Combine(dir.Inputs, "parent")).FullName;
        string redirect = Directory.CreateDirectory(Path.Combine(dir.Inputs, "redirect")).FullName;
        string source = Path.Combine(parent, "doc.pdf");
        string other = Path.Combine(redirect, "doc.pdf");
        string saved = Path.Combine(parent, "saved.pdf");
        WriteSimplePdf(source, pageCount: 1);
        WriteSimplePdf(other, pageCount: 2);
        string originalSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));

        var swapFile = new LocalMaterialPdfPreparer(tempRoot: dir.PrepTempRoot)
        {
            OnBeforeLinuxFileOpen = () =>
            {
                File.Move(source, saved);
                File.CreateSymbolicLink(source, other);
            }
        };
        using (var result = await swapFile.PrepareAsync(source))
        {
            Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, result.FailureKind);
            Assert.Null(result.SourceSha256);
        }
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));

        File.Delete(source);
        File.Move(saved, source);
        var swapParent = new LocalMaterialPdfPreparer(tempRoot: dir.PrepTempRoot)
        {
            OnBeforeLinuxFileOpen = () =>
            {
                Directory.Move(parent, Path.Combine(dir.Inputs, "saved_parent"));
                Directory.CreateSymbolicLink(parent, redirect);
            }
        };
        using (var result = await swapParent.PrepareAsync(source))
        {
            // Снимок прочитан из уже открытого каталога, при повторном открытии обнаружена ссылка.
            Assert.Equal(MaterialPdfPreparationFailureKind.SymlinkOrUnsafePath, result.FailureKind);
            Assert.Equal(originalSha, result.SourceSha256);
        }
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
        using (var next = await LocalMaterialPdfPreparer.FromEnvironment(dir.PrepTempRoot).PrepareAsync(other))
            Assert.True(next.IsSuccess, next.FailureMessage);
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Source_tampering_preserving_length_and_timestamp_is_detected_by_sha_and_cleans_temp()
    {
        using var dir = new TempDir();
        string pdfPath = Path.Combine(dir.Inputs, "same_len_mtime.pdf");
        WriteExactSizeValidPdf(pdfPath, 4096);

        DateTime fixedWriteUtc = new(2026, 1, 15, 12, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(pdfPath, fixedWriteUtc);

        byte[] originalBytes = File.ReadAllBytes(pdfPath);
        Assert.Equal(4096, originalBytes.Length);
        Assert.Equal((byte)'4', originalBytes[7]);

        byte[] tamperedBytes = (byte[])originalBytes.Clone();
        tamperedBytes[7] = (byte)'5';
        Assert.Equal(originalBytes.Length, tamperedBytes.Length);
        Assert.NotEqual(originalBytes, tamperedBytes);

        var noWorkerResolution = new PdfRuntimeResolution(
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            Path.Combine(dir.Root, "missing_worker.py"));

        var preparer = new LocalMaterialPdfPreparer(noWorkerResolution, tempRoot: dir.PrepTempRoot)
        {
            OnAfterSnapshotBeforeValidation = path =>
            {
                // Перезаписываем содержимое на месте с той же длиной и восстанавливаем LastWriteTimeUtc.
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    fs.Write(tamperedBytes, 0, tamperedBytes.Length);
                    fs.Flush();
                }
                File.SetLastWriteTimeUtc(path, fixedWriteUtc);
            }
        };

        using (var result = await preparer.PrepareAsync(pdfPath))
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(MaterialPdfPreparationFailureKind.SourceChangedDuringRead, result.FailureKind);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(originalBytes)), result.SourceSha256);
        }

        Assert.Equal(originalBytes.Length, new FileInfo(pdfPath).Length);
        Assert.Equal(fixedWriteUtc, File.GetLastWriteTimeUtc(pdfPath));
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Owner_marker_write_failure_cleans_up_partially_created_prep_directory()
    {
        using var dir = new TempDir();
        string pdfPath = Path.Combine(dir.Inputs, "marker_fail.pdf");
        WriteSimplePdf(pdfPath, pageCount: 1);

        var noWorkerResolution = new PdfRuntimeResolution(
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            Path.Combine(dir.Root, "missing_worker.py"));

        string? createdPrepDir = null;
        string? createdMarkerPath = null;
        var preparer = new LocalMaterialPdfPreparer(noWorkerResolution, tempRoot: dir.PrepTempRoot)
        {
            OwnerMarkerWriterOverride = (stream, markerPath) =>
            {
                createdMarkerPath = markerPath;
                createdPrepDir = Path.GetDirectoryName(markerPath);
                // Имитируем обрыв записи маркера владельца (например, при заполнении диска).
                stream.Write("{\"Marker\":\"DocSet.MaterialPdf"u8);
                stream.Flush();
                throw new IOException("Simulated disk full while writing owner marker.");
            }
        };

        using (var result = await preparer.PrepareAsync(pdfPath))
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(MaterialPdfPreparationFailureKind.SourceUnreadable, result.FailureKind);
        }

        Assert.NotNull(createdPrepDir);
        Assert.NotNull(createdMarkerPath);
        Assert.False(File.Exists(createdMarkerPath));
        Assert.False(Directory.Exists(createdPrepDir));
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Unicode_long_names_double_suffixes_and_same_named_different_bytes_normalize_safely()
    {
        using var dir = new TempDir();
        var resolution = RequirePythonResolution();
        var preparer = new LocalMaterialPdfPreparer(resolution, tempRoot: dir.PrepTempRoot);

        string unicodeJpg = Path.Combine(dir.Inputs, "Лист.01.JPG");
        string doubleSuffixPng = Path.Combine(dir.Inputs, "scan.jpg.PNG");
        // Превышаем лимит DocSet, сохраняя имя в пределах 255 байт UTF-8 на Linux.
        string longStem = new('Щ', MaterialAttachmentSourceExtensions.MaxStemLength + 1);
        string longUnicodePng = Path.Combine(dir.Inputs, longStem + ".png");
        string sameA = Path.Combine(Directory.CreateDirectory(Path.Combine(dir.Inputs, "dirA")).FullName, "scan.png");
        string sameB = Path.Combine(Directory.CreateDirectory(Path.Combine(dir.Inputs, "dirB")).FullName, "scan.png");

        RunPythonScript(
            resolution.Python.Path,
            """
            import sys
            from PIL import Image

            u_jpg, dbl_png, long_png, same_a, same_b = sys.argv[1:6]
            Image.new("RGB", (30, 20), (200, 10, 10)).save(u_jpg, format="JPEG")
            Image.new("RGB", (30, 20), (10, 200, 10)).save(dbl_png, format="PNG")
            Image.new("RGB", (30, 20), (10, 10, 200)).save(long_png, format="PNG")
            Image.new("RGB", (30, 20), (100, 100, 10)).save(same_a, format="PNG")
            Image.new("RGB", (30, 20), (10, 100, 100)).save(same_b, format="PNG")
            """,
            unicodeJpg, doubleSuffixPng, longUnicodePng, sameA, sameB);

        using (var r = await preparer.PrepareAsync(unicodeJpg))
        {
            Assert.True(r.IsSuccess, r.FailureMessage);
            Assert.Equal("Лист.01.JPG", r.Prepared!.OriginalName);
            Assert.Equal("Лист.01.pdf", r.Prepared.VersionFileName);
        }

        using (var r = await preparer.PrepareAsync(doubleSuffixPng))
        {
            Assert.True(r.IsSuccess, r.FailureMessage);
            Assert.Equal("scan.pdf", r.Prepared!.VersionFileName);
        }

        using (var r = await preparer.PrepareAsync(longUnicodePng))
        {
            Assert.True(r.IsSuccess, r.FailureMessage);
            Assert.Equal(longStem[..MaterialAttachmentSourceExtensions.MaxStemLength] + ".pdf", r.Prepared!.VersionFileName);
            Assert.True(StoragePath.IsWindowsSegment(r.Prepared.VersionFileName));
        }

        using (var rA = await preparer.PrepareAsync(sameA))
        using (var rB = await preparer.PrepareAsync(sameB))
        {
            Assert.True(rA.IsSuccess, rA.FailureMessage);
            Assert.True(rB.IsSuccess, rB.FailureMessage);
            Assert.Equal("scan.pdf", rA.Prepared!.VersionFileName);
            Assert.Equal("scan.pdf", rB.Prepared!.VersionFileName);
            Assert.NotEqual(rA.Prepared.SourceSha256, rB.Prepared.SourceSha256);
            Assert.NotEqual(rA.Prepared.PdfSha256, rB.Prepared.PdfSha256);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Missing_worker_fails_images_cleanly_while_subsequent_pdf_succeeds()
    {
        using var dir = new TempDir();
        var realPython = RequirePythonResolution().Python.Path;
        string pngPath = Path.Combine(dir.Inputs, "photo.png");
        string pdfPath = Path.Combine(dir.Inputs, "pass.pdf");
        RunPythonScript(
            realPython,
            """
            import sys
            from PIL import Image
            Image.new("RGB", (20, 20), (255, 255, 255)).save(sys.argv[1], format="PNG")
            """,
            pngPath);
        WriteSimplePdf(pdfPath, pageCount: 1);

        string missingPy = Path.Combine(dir.Root, "no_such_python", "python.exe");
        var missingResolution = LocalPdfBatchEngine.ResolvePythonOnly(
            baseDirectory: dir.Root,
            explicitPython: missingPy,
            allowSystemFallback: false,
            pathVariable: "");
        var preparer = new LocalMaterialPdfPreparer(missingResolution, tempRoot: dir.PrepTempRoot);

        using (var imgResult = await preparer.PrepareAsync(pngPath))
        {
            Assert.False(imgResult.IsSuccess);
            Assert.Equal(MaterialPdfPreparationFailureKind.ConverterUnavailable, imgResult.FailureKind);
            Assert.DoesNotContain(dir.Root, imgResult.FailureMessage ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // Следующий PDF проходит без worker.
        using (var pdfResult = await preparer.PrepareAsync(pdfPath))
        {
            Assert.True(pdfResult.IsSuccess, pdfResult.FailureMessage);
            Assert.False(pdfResult.Prepared!.WasConverted);
            Assert.Equal(1, pdfResult.Prepared.PageCount);
        }

        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public async Task Worker_timeout_and_cancellation_kill_child_process_and_clean_temp()
    {
        using var dir = new TempDir();
        string pythonExe = RequirePythonResolution().Python.Path;
        string pngPath = Path.Combine(dir.Inputs, "hang.png");
        string pdfPath = Path.Combine(dir.Inputs, "cancel.pdf");
        RunPythonScript(
            pythonExe,
            """
            import sys
            from PIL import Image
            Image.new("RGB", (20, 20), (255, 255, 255)).save(sys.argv[1], format="PNG")
            """,
            pngPath);
        WriteSimplePdf(pdfPath, pageCount: 1);

        string stubWorker = Path.Combine(dir.Root, "hanging_worker.py");
        File.WriteAllText(stubWorker, """
            import json, sys, time
            action = sys.argv[1]
            if action == "probe":
                print(json.dumps({"Version": "Python 3.13.14, pypdf 6.21.4, Pillow 13.0.0"}))
            elif action == "material_image":
                time.sleep(30)
            else:
                sys.exit(1)
            """);

        var stubResolution = new PdfRuntimeResolution(
            new PdfComponentResolution(PdfComponentSource.Missing, ""),
            new PdfComponentResolution(PdfComponentSource.ExplicitPath, pythonExe),
            stubWorker);

        // 1. Тайм-аут worker
        var timeoutPreparer = new LocalMaterialPdfPreparer(
            stubResolution,
            tempRoot: dir.PrepTempRoot,
            conversionTimeout: TimeSpan.FromMilliseconds(400));
        var sw = Stopwatch.StartNew();
        using (var timeoutResult = await timeoutPreparer.PrepareAsync(pngPath))
        {
            sw.Stop();
            Assert.Equal(MaterialPdfPreparationFailureKind.ConverterTimeout, timeoutResult.FailureKind);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"Ожидалось быстрое завершение по тайм-ауту, прошло {sw.Elapsed}.");
        }
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));

        // 2. Отмена во время работы worker (предварительно прогреваем probe, чтобы отмена пришлась на material_image)
        var cancelPreparer = new LocalMaterialPdfPreparer(
            stubResolution,
            tempRoot: dir.PrepTempRoot,
            conversionTimeout: TimeSpan.FromSeconds(30));
        await cancelPreparer.CheckWorkerAvailabilityAsync();
        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            sw.Restart();
            using var cancelResult = await cancelPreparer.PrepareAsync(pngPath, cts.Token);
            sw.Stop();
            Assert.Equal(MaterialPdfPreparationFailureKind.Cancelled, cancelResult.FailureKind);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"Ожидалось быстрое прерывание по отмене, прошло {sw.Elapsed}.");
        }
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));

        // 3. Предварительно отменённый токен на PDF и изображении
        using (var preCancelled = new CancellationTokenSource())
        {
            preCancelled.Cancel();
            using var pdfCancel = await cancelPreparer.PrepareAsync(pdfPath, preCancelled.Token);
            Assert.Equal(MaterialPdfPreparationFailureKind.Cancelled, pdfCancel.FailureKind);
            using var imgCancel = await cancelPreparer.PrepareAsync(pngPath, preCancelled.Token);
            Assert.Equal(MaterialPdfPreparationFailureKind.Cancelled, imgCancel.FailureKind);
        }
        Assert.Empty(Directory.GetFileSystemEntries(dir.PrepTempRoot));
    }

    [Fact]
    public void Orphaned_temp_cleanup_removes_only_verified_dead_prep_dirs_and_preserves_live_and_unrelated()
    {
        using var dir = new TempDir();
        string pythonExe = RequirePythonResolution().Python.Path;

        // Получаем гарантированно завершившийся PID и заведомо старое время запуска.
        int deadPid;
        long deadStartTicks;
        using (var shortProc = Process.Start(new ProcessStartInfo(pythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-I", "-B", "-c", "pass" }
        })!)
        {
            deadPid = shortProc.Id;
            try
            {
                deadStartTicks = shortProc.StartTime.ToUniversalTime().Ticks - TimeSpan.FromMinutes(10).Ticks;
            }
            catch (InvalidOperationException)
            {
                // Процесс уже завершён и недоступен для чтения на Linux; мёртвый PID самодостаточен для маркера.
                deadStartTicks = 0;
            }
            Assert.True(shortProc.WaitForExit(10_000));
        }

        string orphanDir = Directory.CreateDirectory(Path.Combine(dir.PrepTempRoot, "prep-orphan001")).FullName;
        File.WriteAllText(
            Path.Combine(orphanDir, ".docset-prep-owner.json"),
            JsonSerializer.Serialize(new
            {
                Marker = "DocSet.MaterialPdf.PrepV1",
                Pid = deadPid,
                ProcessStartUtcTicks = deadStartTicks,
                CreatedUtcTicks = deadStartTicks
            }));
        File.WriteAllText(Path.Combine(orphanDir, "source.pdf"), "stale");

        string liveDir = Directory.CreateDirectory(Path.Combine(dir.PrepTempRoot, "prep-live001")).FullName;
        long currentStartTicks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
        File.WriteAllText(
            Path.Combine(liveDir, ".docset-prep-owner.json"),
            JsonSerializer.Serialize(new
            {
                Marker = "DocSet.MaterialPdf.PrepV1",
                Pid = Environment.ProcessId,
                ProcessStartUtcTicks = currentStartTicks,
                CreatedUtcTicks = DateTime.UtcNow.Ticks
            }));
        File.WriteAllText(Path.Combine(liveDir, "prepared.pdf"), "live");

        string operationsDir = Directory.CreateDirectory(Path.Combine(dir.PrepTempRoot, ".operations")).FullName;
        File.WriteAllText(Path.Combine(operationsDir, "keep.txt"), "keep");

        string noMarkerDir = Directory.CreateDirectory(Path.Combine(dir.PrepTempRoot, "prep-nomarker")).FullName;
        File.WriteAllText(Path.Combine(noMarkerDir, "keep.txt"), "keep");

        var preparer = new LocalMaterialPdfPreparer(RequirePythonResolution(), tempRoot: dir.PrepTempRoot);
        int cleaned = preparer.CleanupOrphanedTempDirectories();

        Assert.Equal(1, cleaned);
        Assert.False(Directory.Exists(orphanDir));
        Assert.True(Directory.Exists(liveDir));
        Assert.True(File.Exists(Path.Combine(operationsDir, "keep.txt")));
        Assert.True(File.Exists(Path.Combine(noMarkerDir, "keep.txt")));
    }

    private static PdfRuntimeResolution RequirePythonResolution()
    {
        var resolution = LocalPdfBatchEngine.ResolvePythonOnlyFromEnvironment(probeSystemPython: true);
        Assert.True(
            resolution.Python.Source != PdfComponentSource.Missing && File.Exists(resolution.Python.Path),
            "Для запуска MaterialPdfTests требуется изолированный Python 3.13 с pypdf 6.21.4 и Pillow 13.0.0 " +
            "(укажите DOCSET_PDF_PYTHON или подготовьте встроенный runtime).");
        Assert.True(File.Exists(resolution.WorkerPath), $"Не найден worker: {resolution.WorkerPath}");
        return resolution;
    }

    private static async Task AssertPageSizeAsync(
        LocalMaterialPdfPreparer preparer,
        string imagePath,
        double expectedWidthPt,
        double expectedHeightPt)
    {
        using var result = await preparer.PrepareAsync(imagePath);
        Assert.True(result.IsSuccess, $"{Path.GetFileName(imagePath)}: {result.FailureMessage}");
        using var stream = File.OpenRead(result.Prepared!.PdfPath);
        using var doc = PdfDocument.Open(stream);
        Assert.Equal(1, doc.NumberOfPages);
        var page = doc.GetPage(1);
        Assert.InRange(Math.Abs(page.Width - expectedWidthPt), 0.0, PageTolerancePt);
        Assert.InRange(Math.Abs(page.Height - expectedHeightPt), 0.0, PageTolerancePt);
    }

    private static (int Width, int Height, byte[] RgbBytes) ReadSinglePdfImageRgb(string pdfPath)
    {
        using var stream = File.OpenRead(pdfPath);
        using var doc = PdfDocument.Open(stream);
        Assert.Equal(1, doc.NumberOfPages);
        var image = Assert.Single(doc.GetPage(1).GetImages());
        Assert.Equal(8, image.BitsPerComponent);
        Assert.True(image.TryGetBytesAsMemory(out var decoded));
        Assert.Equal(image.WidthInSamples * image.HeightInSamples * 3, decoded.Length);
        return (image.WidthInSamples, image.HeightInSamples, decoded.ToArray());
    }

    private static void AssertPixelNear(
        ReadOnlySpan<byte> rgb,
        int width,
        int x,
        int y,
        int expectedR,
        int expectedG,
        int expectedB,
        int tolerance)
    {
        int offset = (y * width + x) * 3;
        int r = rgb[offset];
        int g = rgb[offset + 1];
        int b = rgb[offset + 2];
        Assert.True(
            Math.Abs(r - expectedR) <= tolerance &&
            Math.Abs(g - expectedG) <= tolerance &&
            Math.Abs(b - expectedB) <= tolerance,
            $"Пиксель ({x},{y}) = ({r},{g},{b}), ожидалось ({expectedR},{expectedG},{expectedB}) ± {tolerance}.");
    }

    private static void WriteSimplePdf(string path, int pageCount)
    {
        using var builder = new PdfDocumentBuilder();
        for (int i = 0; i < pageCount; i++)
            builder.AddPage(PageSize.A4);
        File.WriteAllBytes(path, builder.Build());
    }

    /// <summary>
    /// Создаёт валидный 1-страничный PDF точного размера <paramref name="targetLength"/> байт
    /// с неиспользуемым потоковым объектом 5 0 obj, чтобы PdfPig открывал документ мгновенно через seekable stream.
    /// </summary>
    private static void WriteExactSizeValidPdf(string path, long targetLength)
    {
        string header = "%PDF-1.4\n";
        string obj1 = "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
        string obj2 = "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n";
        string obj3 = "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595.28 841.89] /Contents 4 0 R >>\nendobj\n";
        string obj4 = "4 0 obj\n<< /Length 0 >>\nstream\n\nendstream\nendobj\n";

        long off1 = header.Length;
        long off2 = off1 + obj1.Length;
        long off3 = off2 + obj2.Length;
        long off4 = off3 + obj3.Length;
        long off5 = off4 + obj4.Length;

        string obj5Suffix = "\nendstream\nendobj\n";
        long paddingLen = targetLength - off5 - 400;
        string obj5Prefix = "";
        string trailerBlock = "";

        for (int pass = 0; pass < 4; pass++)
        {
            obj5Prefix = $"5 0 obj\n<< /Length {paddingLen} >>\nstream\n";
            long xrefOffset = off5 + obj5Prefix.Length + paddingLen + obj5Suffix.Length;
            trailerBlock =
                "xref\n0 6\n" +
                "0000000000 65535 f \n" +
                $"{off1:D10} 00000 n \n" +
                $"{off2:D10} 00000 n \n" +
                $"{off3:D10} 00000 n \n" +
                $"{off4:D10} 00000 n \n" +
                $"{off5:D10} 00000 n \n" +
                "trailer\n<< /Size 6 /Root 1 0 R >>\n" +
                $"startxref\n{xrefOffset}\n%%EOF\n";
            long total = xrefOffset + trailerBlock.Length;
            long delta = targetLength - total;
            if (delta == 0) break;
            paddingLen += delta;
        }

        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024);
        fs.Write(Encoding.ASCII.GetBytes(header + obj1 + obj2 + obj3 + obj4 + obj5Prefix));
        byte[] chunk = new byte[1024 * 1024];
        Array.Fill(chunk, (byte)' ');
        long remaining = paddingLen;
        while (remaining > 0)
        {
            int count = (int)Math.Min(chunk.Length, remaining);
            fs.Write(chunk, 0, count);
            remaining -= count;
        }
        fs.Write(Encoding.ASCII.GetBytes(obj5Suffix + trailerBlock));
    }

    private static void RunPythonScript(string pythonExe, string script, params string[] arguments)
    {
        var start = new ProcessStartInfo(pythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-X");
        start.ArgumentList.Add("utf8");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(script);
        foreach (string arg in arguments)
            start.ArgumentList.Add(arg);

        using var proc = Process.Start(start)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        Assert.True(proc.WaitForExit(30_000), "Вспомогательный Python-скрипт фикстур превысил тайм-аут.");
        Assert.True(proc.ExitCode == 0, $"Ошибка генерации фикстуры ({proc.ExitCode}): {stderr} {stdout}");
    }

    private static void CreateWindowsLink(string itemType, string linkPath, string targetPath)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment["DOCSET_MAT_TEST_LINK"] = linkPath;
        start.Environment["DOCSET_MAT_TEST_TARGET"] = targetPath;
        foreach (string arg in new[]
        {
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            $"New-Item -ItemType {itemType} -Path $env:DOCSET_MAT_TEST_LINK -Target $env:DOCSET_MAT_TEST_TARGET -ErrorAction Stop | Out-Null"
        })
        {
            start.ArgumentList.Add(arg);
        }
        using var proc = Process.Start(start)!;
        Assert.True(proc.WaitForExit(15_000));
        Assert.Equal(0, proc.ExitCode);
    }

    private sealed class TempDir : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("docset-matpdf-test-");
        public string Root => _dir.FullName;
        public string Inputs { get; }
        public string PrepTempRoot { get; }

        public TempDir()
        {
            Inputs = Directory.CreateDirectory(Path.Combine(Root, "inputs")).FullName;
            PrepTempRoot = Directory.CreateDirectory(Path.Combine(Root, "prep-temp")).FullName;
        }

        public void Dispose()
        {
            try { _dir.Delete(recursive: true); }
            catch { }
        }
    }
}
