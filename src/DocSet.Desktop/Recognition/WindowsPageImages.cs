using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.Recognition;

namespace DocSet.Desktop.Recognition;

internal sealed class WindowsPageImages : IPageImages
{
    public Task<IPageImageDocument> OpenAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (new FileInfo(path).Length is 0 or > RecognitionLimits.MaxFileBytes)
            throw new InvalidDataException("Поддерживаются файлы размером до 150 МБ.");
        IPageImageDocument document = Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? new PdfiumPageDocument(path)
            : new ImageFile(path);
        return Task.FromResult(document);
    }

    private sealed class ImageFile : IPageImageDocument, IPageRegionImages, IPageVisionImages
    {
        private readonly string _path;
        public ImageFile(string path)
        {
            _path = path;
            using var file = File.OpenRead(path);
            Count = Decode(file).Frames.Count;
        }

        public int Count { get; }

        public Task<PageImage> RenderAsync(int number, CancellationToken token)
            => RenderAsync(number, null, token);

        public Task<PageImage> RenderRegionAsync(int number, PageRegion region, CancellationToken token)
            => RenderAsync(number, region, token);

        public Task<PageImage> RenderVisionAsync(int number, PageRegion? region, CancellationToken token)
            => RenderAsync(number, region, token, forVision: true);

        private Task<PageImage> RenderAsync(int number, PageRegion? region, CancellationToken token, bool forVision = false)
        {
            token.ThrowIfCancellationRequested();
            if (number < 1 || number > Count) throw new ArgumentOutOfRangeException(nameof(number));
            using var file = File.OpenRead(_path);
            var frame = Decode(file).Frames[number - 1];
            if ((long)frame.PixelWidth * frame.PixelHeight > 64_000_000)
                throw new InvalidDataException("Размер изображения превышает 64 мегапикселя.");
            var transform = Orientation(frame);
            BitmapSource bitmap = transform.IsIdentity ? frame : new TransformedBitmap(frame, new MatrixTransform(transform));
            if (region is not null)
                bitmap = new CroppedBitmap(bitmap, PixelRegion(region, bitmap.PixelWidth, bitmap.PixelHeight));
            int limit = forVision ? region is null ? 1180 : 1040 : RecognitionLimits.MaxImageSide;
            var (width, height) = Dimensions(bitmap.PixelWidth, bitmap.PixelHeight, limit);
            double magnification = region is null || forVision ? 1 : Math.Min(2, (double)limit / Math.Max(width, height));
            double scaleX = magnification * width / bitmap.PixelWidth;
            double scaleY = magnification * height / bitmap.PixelHeight;
            if (scaleX != 1 || scaleY != 1)
                bitmap = new TransformedBitmap(bitmap, new ScaleTransform(scaleX, scaleY));
            return Task.FromResult(Encode(bitmap, token));
        }

        private static BitmapDecoder Decode(Stream file) =>
            BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.None);

        private static Matrix Orientation(BitmapFrame frame)
        {
            if (frame.Metadata is not BitmapMetadata metadata) return Matrix.Identity;
            string query = metadata.Format == "jpg" ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
            ushort orientation = metadata.ContainsQuery(query) && metadata.GetQuery(query) is ushort value ? value : (ushort)1;
            return orientation switch
            {
                2 => new(-1, 0, 0, 1, 0, 0),
                3 => new(-1, 0, 0, -1, 0, 0),
                4 => new(1, 0, 0, -1, 0, 0),
                5 => new(0, 1, 1, 0, 0, 0),
                6 => new(0, 1, -1, 0, 0, 0),
                7 => new(0, -1, -1, 0, 0, 0),
                8 => new(0, -1, 1, 0, 0, 0),
                _ => Matrix.Identity
            };
        }

        public void Dispose() { }
    }

    internal static Int32Rect PixelRegion(PageRegion region, int width, int height)
    {
        int x = Math.Clamp((int)Math.Floor(region.X * width), 0, width - 1);
        int y = Math.Clamp((int)Math.Floor(region.Y * height), 0, height - 1);
        int right = Math.Clamp((int)Math.Ceiling((region.X + region.Width) * width), x + 1, width);
        int bottom = Math.Clamp((int)Math.Ceiling((region.Y + region.Height) * height), y + 1, height);
        return new(x, y, right - x, bottom - y);
    }

    internal static PageImage Encode(BitmapSource bitmap, CancellationToken token)
    {
        var converted = new FormatConvertedBitmap(bitmap, PixelFormats.Pbgra32, null, 0);
        int width = converted.PixelWidth;
        int height = converted.PixelHeight;
        int stride = checked(width * 4);
        var bytes = new byte[checked(stride * height)];
        var grayscale = new byte[checked(width * height)];
        converted.CopyPixels(bytes, stride, 0);
        for (int index = 0; index < bytes.Length; index += 4)
        {
            int white = 255 - bytes[index + 3];
            bytes[index] += (byte)white;
            bytes[index + 1] += (byte)white;
            bytes[index + 2] += (byte)white;
            bytes[index + 3] = 255;
            grayscale[index / 4] = (byte)((bytes[index] * 29 + bytes[index + 1] * 150 + bytes[index + 2] * 77 + 128) >> 8);
        }
        token.ThrowIfCancellationRequested();
        var flattened = BitmapSource.Create(width, height, 288, 288, PixelFormats.Bgr32, null, bytes, stride);
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(flattened));
        using var output = new MemoryStream();
        encoder.Save(output);
        return new(output.ToArray(), width, height, grayscale);
    }

    internal static (int Width, int Height) Dimensions(double width, double height, int limit = RecognitionLimits.MaxImageSide)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1)
            throw new InvalidDataException("Некорректный размер страницы.");
        double scale = Math.Min(1, limit / Math.Max(width, height));
        return ((int)Math.Max(1, Math.Round(width * scale)), (int)Math.Max(1, Math.Round(height * scale)));
    }
}
