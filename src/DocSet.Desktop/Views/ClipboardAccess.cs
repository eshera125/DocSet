using System.Runtime.InteropServices;
using System.Windows;

namespace DocSet.Desktop.Views;

/// <summary>
/// Доступ к буферу обмена Windows. Буфер может быть кратковременно занят другим процессом
/// (CLIPBRD_E_CANT_OPEN) — тогда несколько повторов с короткой паузой. Это не искусственная
/// задержка интерфейса: при свободном буфере пауз нет.
/// </summary>
internal static class ClipboardAccess
{
    private const int Attempts = 10;

    public static string? GetText()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return Clipboard.ContainsText(TextDataFormat.UnicodeText)
                    ? Clipboard.GetText(TextDataFormat.UnicodeText)
                    : null;
            }
            catch (COMException) when (attempt < Attempts)
            {
                Thread.Sleep(15);
            }
        }
    }

    public static void SetText(string text)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), copy: true);
                return;
            }
            catch (COMException) when (attempt < Attempts)
            {
                Thread.Sleep(15);
            }
        }
    }
}
