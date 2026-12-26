using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DocSet.Application.Recognition;

namespace DocSet.Desktop.Recognition;

internal sealed class PdfiumPageDocument : IPageImageDocument, IPageRegionImages, IPageVisionImages
{
    private static readonly object Native = new();
    private GCHandle _input;
    private IntPtr _document;

    static PdfiumPageDocument() => FPDF_InitLibrary();

    public PdfiumPageDocument(string path)
    {
        var bytes = File.ReadAllBytes(path);
        _input = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            lock (Native)
            {
                _document = FPDF_LoadMemDocument64(_input.AddrOfPinnedObject(), (nuint)bytes.Length, IntPtr.Zero);
                if (_document == IntPtr.Zero)
                    throw new InvalidDataException($"PDFium не открыл документ. Код {FPDF_GetLastError()}.");
                Count = FPDF_GetPageCount(_document);
            }
        }
        catch { Dispose(); throw; }
    }

    public int Count { get; }

    public Task<PageImage> RenderAsync(int number, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (number < 1 || number > Count) throw new ArgumentOutOfRangeException(nameof(number));
        var image = Render(number, token, null);
        return Task.FromResult(WindowsPageImages.Encode(image, token));
    }

    public Task<PageImage> RenderRegionAsync(int number, PageRegion region, CancellationToken token)
    {
        if (number < 1 || number > Count) throw new ArgumentOutOfRangeException(nameof(number));
        return Task.FromResult(WindowsPageImages.Encode(Render(number, token, region), token));
    }

    public Task<PageImage> RenderVisionAsync(int number, PageRegion? region, CancellationToken token)
    {
        if (number < 1 || number > Count) throw new ArgumentOutOfRangeException(nameof(number));
        return Task.FromResult(WindowsPageImages.Encode(Render(number, token, region, forVision: true), token));
    }

    private BitmapSource Render(int number, CancellationToken token, PageRegion? region, bool forVision = false)
    {
        lock (Native)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_document == IntPtr.Zero, this);
            IntPtr page = FPDF_LoadPage(_document, number - 1);
            if (page == IntPtr.Zero) throw new InvalidDataException($"PDFium не открыл страницу {number}.");
            try
            {
                var (pageWidth, pageHeight) = WindowsPageImages.Dimensions(FPDF_GetPageWidthF(page) * 4, FPDF_GetPageHeightF(page) * 4);
                var area = region ?? new PageRegion(0, 0, 1, 1);
                if (region is not null)
                {
                    pageWidth *= 2;
                    pageHeight *= 2;
                }
                if (forVision)
                {
                    double scale = Math.Min(1, (region is null ? 1180 : 1040) /
                        Math.Max(pageWidth * area.Width, pageHeight * area.Height));
                    pageWidth = Math.Max(1, (int)Math.Floor(pageWidth * scale));
                    pageHeight = Math.Max(1, (int)Math.Floor(pageHeight * scale));
                }
                var crop = WindowsPageImages.PixelRegion(area, pageWidth, pageHeight);
                int width = crop.Width;
                int height = crop.Height;
                int stride = checked(width * 4);
                var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * height), pinned: true);
                const int bgrx = 3;
                IntPtr bitmap = FPDFBitmap_CreateEx(width, height, bgrx, Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), stride);
                if (bitmap == IntPtr.Zero) throw new InvalidDataException("PDFium не создал растровую страницу.");
                try
                {
                    FPDFBitmap_FillRect(bitmap, 0, 0, width, height, uint.MaxValue);
                    const int renderAnnotations = 1;
                    FPDF_RenderPageBitmap(bitmap, page, -crop.X, -crop.Y, pageWidth, pageHeight, 0, renderAnnotations);
                    return BitmapSource.Create(width, height, 288, 288, PixelFormats.Bgr32, null, pixels, stride);
                }
                finally { FPDFBitmap_Destroy(bitmap); }
            }
            finally { FPDF_ClosePage(page); }
        }
    }

    public void Dispose()
    {
        lock (Native)
        {
            if (_document != IntPtr.Zero)
            {
                FPDF_CloseDocument(_document);
                _document = IntPtr.Zero;
            }
            if (_input.IsAllocated) _input.Free();
        }
    }

    private const string Dll = "pdfium";

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void FPDF_InitLibrary();

    [DllImport(Dll, ExactSpelling = true)]
    private static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, IntPtr password);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern uint FPDF_GetLastError();

    [DllImport(Dll, ExactSpelling = true)]
    private static extern int FPDF_GetPageCount(IntPtr document);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern IntPtr FPDF_LoadPage(IntPtr document, int index);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern float FPDF_GetPageWidthF(IntPtr page);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern float FPDF_GetPageHeightF(IntPtr page);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr buffer, int stride);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int left, int top, int width, int height,
        int rotation, int flags);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void FPDFBitmap_Destroy(IntPtr bitmap);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void FPDF_ClosePage(IntPtr page);

    [DllImport(Dll, ExactSpelling = true)]
    private static extern void FPDF_CloseDocument(IntPtr document);
}
