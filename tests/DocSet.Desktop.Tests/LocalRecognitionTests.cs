using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DocSet.Application.Recognition;
using DocSet.Desktop.Recognition;
using DocSet.Documents.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit.Abstractions;

namespace DocSet.Desktop.Tests;

public sealed class LocalRecognitionTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Mixed_pdf_uses_text_and_actual_scan_with_russian_and_english()
    {
        using var files = new SyntheticFiles();
        var timer = Stopwatch.StartNew();
        var result = await Read(files.Mixed);
        output.WriteLine($"{timer.Elapsed.TotalMilliseconds:F0} ms for two mixed pages. Peak process working set: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB.");
        Assert.Empty(result.Errors);
        Assert.Collection(result.Pages,
            text =>
            {
                Assert.Equal(RecognitionProvider.LocalPdfText, text.Provider);
                Assert.Contains(text.Blocks, block => block.Text.Contains("Technical description") && block.Region is not null && block.Confidence is null);
            },
            scan =>
            {
                Assert.Equal(RecognitionProvider.LocalOcr, scan.Provider);
                Assert.Contains(scan.Blocks, block => block.Text.Contains("ПАСПОРТ") && block.Confidence is { Percent: > 0 and <= 100 } && block.Region is not null);
                Assert.Contains(scan.Blocks, block => block.Text.Contains("PUMP"));
            });
        Assert.Equal(files.Hash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(files.Mixed))));
    }

    [Fact]
    public void Scan_work_keeps_dispatcher_progressing_while_two_pipelines_run()
    {
        using var files = new SyntheticFiles();
        string scan = Path.Combine(files.Root, "six-page-scan.pdf");
        using (var builder = new PdfDocumentBuilder())
        {
            byte[] jpeg = File.ReadAllBytes(files.Jpeg);
            for (int page = 0; page < 6; page++)
                builder.AddPage(595, 842).AddJpeg(jpeg, new PdfRectangle(0, 0, 595, 842));
            File.WriteAllBytes(scan, builder.Build());
        }
        DesktopHarness.Sta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Input, dispatcher) { Interval = TimeSpan.FromMilliseconds(20) };
            var wall = Stopwatch.StartNew();
            TimeSpan last = TimeSpan.Zero, maxGap = TimeSpan.Zero;
            int ticks = 0;
            timer.Tick += (_, _) =>
            {
                var elapsed = wall.Elapsed;
                maxGap = TimeSpan.FromTicks(Math.Max(maxGap.Ticks, (elapsed - last).Ticks));
                last = elapsed;
                ticks++;
            };
            timer.Start();
            var work = Task.WhenAll(Task.Run(() => Read(scan)), Task.Run(() => Read(scan)));
            _ = work.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            timer.Stop();
            output.WriteLine($"PDF={new FileInfo(scan).Length} bytes, 2 × 6 raster pages, OCR wall={wall.Elapsed.TotalMilliseconds:F1} ms, " +
                $"Dispatcher 20 ms samples={ticks}, max gap={maxGap.TotalMilliseconds:F1} ms, " +
                $"peak working set={Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
            Assert.True(ticks > 0);
            Assert.All(work.GetAwaiter().GetResult(), result =>
            {
                Assert.Empty(result.Errors);
                Assert.Equal(6, result.Pages.Count);
                Assert.All(result.Pages, page => Assert.Equal(RecognitionProvider.LocalOcr, page.Provider));
            });
        });
    }

    [Fact]
    public async Task Jpeg_png_and_multiframe_tiff_keep_order_and_assemble_pdf()
    {
        using var files = new SyntheticFiles();
        var images = new WindowsPageImages();
        Assert.Equal(1, await images.CountAsync(files.Jpeg, default));
        Assert.Equal(1, await images.CountAsync(files.Png, default));
        Assert.Equal(2, await images.CountAsync(files.Tiff, default));
        foreach (string path in new[] { files.Jpeg, files.Png, files.Tiff })
        {
            var result = await Read(path);
            Assert.Empty(result.Errors);
            Assert.All(result.Pages, page => Assert.Equal(RecognitionProvider.LocalOcr, page.Provider));
            Assert.Equal(RecognizedKind.Passport, result.Kind);
        }

        string pdf = Path.Combine(files.Root, "собрано.pdf");
        await new LocalPageGroupWriter(images).WriteAsync([new(files.Tiff, 2), new(files.Tiff, 1), new(files.Jpeg, 1)], pdf, default);
        using var document = PdfDocument.Open(pdf);
        Assert.Equal(3, document.NumberOfPages);
        var scanned = await Read(pdf);
        Assert.Empty(scanned.Errors);
        Assert.Contains(scanned.Pages[0].Blocks, block => block.Text.Contains("This is a synthetic test document"));
        Assert.Contains(scanned.Pages[1].Blocks, block => block.Text.Contains("ПАСПОРТ"));
    }

    [Fact]
    public async Task Upside_down_scan_is_read_with_coordinates_on_original()
    {
        using var files = new SyntheticFiles();
        var result = await Read(files.Rotated);
        Assert.Empty(result.Errors);
        var page = Assert.Single(result.Pages);
        Assert.Contains("180", page.Warning);
        Assert.Contains(page.Blocks, block => block.Text.Contains("ПАСПОРТ") && block.Region is { Y: > .8 });
    }

    [Fact]
    public async Task Automatic_selection_classifies_a_pdf_without_a_text_layer()
    {
        using var files = new SyntheticFiles();
        string path = Path.Combine(files.Root, "скан без текста.pdf");
        var images = new WindowsPageImages();
        await new LocalPageGroupWriter(images).WriteAsync([new(files.Jpeg, 1)], path, default);
        var selected = await new DocumentPageSelector(new LocalPdfText(), images, new TesseractImageOcr())
            .PrepareAsync(path, default);
        Assert.Equal(RecognitionProvider.LocalOcr, Assert.Single(selected.Pages).Provider);
        var group = Assert.Single(selected.Groups);
        Assert.Equal(RecognizedKind.Passport, group.Kind);
        Assert.Equal([1], group.SelectedPages);
        Assert.True(selected.CanApplyToSingleCard);
    }

    private static Task<RecognitionResult> Read(string path)
    {
        var rules = new RequisiteRules();
        return new RecognitionPipeline(new LocalPdfText(), new WindowsPageImages(), new TesseractImageOcr(), rules, rules, rules, [])
            .ReadAsync(Guid.NewGuid(), path, new(), default);
    }

    private sealed class SyntheticFiles : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "DocSet-OCR-" + Guid.NewGuid().ToString("N"), "Синтетика");
        public string Jpeg => Path.Combine(Root, new string('я', 172) + ".jpg");
        public string Png => Path.Combine(Root, "страница.png");
        public string Tiff => Path.Combine(Root, "две страницы.tiff");
        public string Mixed => Path.Combine(Root, "текст и скан.pdf");
        public string Rotated => Path.Combine(Root, "перевёрнутый.png");
        public string Hash { get; }

        public SyntheticFiles()
        {
            Directory.CreateDirectory(Root);
            DesktopHarness.Sta(() =>
            {
                var first = Draw("ПАСПОРТ", "Номер: б/н", "Дата: б/д", "Модель: PUMP-25", "Обозначения: ГОСТ 12345-2024");
                var second = Draw("SECOND PAGE", "Model: PUMP-25", "This is a synthetic test document");
                Save(new JpegBitmapEncoder { QualityLevel = 93 }, Jpeg, first);
                Save(new PngBitmapEncoder(), Png, first);
                Save(new TiffBitmapEncoder(), Tiff, first, second);
                Save(new PngBitmapEncoder(), Rotated, new TransformedBitmap(first, new RotateTransform(180)));
            });
            using var builder = new PdfDocumentBuilder();
            var text = builder.AddPage(PageSize.A4);
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            text.AddText("Technical description", 24, new PdfPoint(45, 730), font);
            text.AddText("Model: PUMP-25", 19, new PdfPoint(45, 680), font);
            builder.AddPage(595, 842).AddJpeg(File.ReadAllBytes(Jpeg), new PdfRectangle(0, 0, 595, 842));
            byte[] bytes = builder.Build();
            File.WriteAllBytes(Mixed, bytes);
            Hash = Convert.ToHexString(SHA256.HashData(bytes));
        }

        private static BitmapSource Draw(params string[] lines)
        {
            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen())
            {
                canvas.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 1414));
                for (int i = 0; i < lines.Length; i++)
                    canvas.DrawText(new FormattedText(lines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface("Arial"), 39, Brushes.Black, 1), new Point(70, 90 + i * 65));
            }
            var image = new RenderTargetBitmap(1000, 1414, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            return image;
        }

        private static void Save(BitmapEncoder encoder, string path, params BitmapSource[] frames)
        {
            foreach (var item in frames) encoder.Frames.Add(BitmapFrame.Create(item));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }

        public void Dispose() => Directory.Delete(Path.GetDirectoryName(Root)!, recursive: true);
    }
}
