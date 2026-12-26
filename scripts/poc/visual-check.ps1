# Фаза 1B: визуальная проверка в Microsoft Word (только проверка, не генерация).
# Открывает КОПИИ legacy-43.docx / docset-43.docx / docset-empty.docx только на чтение, ничего не сохраняет.
# Снимает: число страниц и строк, раскладку абзацев (страница, позиция по вертикали, строк в абзаце),
# PNG каждой страницы (EMF страницы из Word); сравнивает раскладку и пиксели legacy ↔ DocSet.
# Результаты: artifacts\phase-1b\visual-check\ (report.md без текста документа; PNG содержат данные акта).
param(
    [string]$Root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,
    [int]$Dpi = 120
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $Root 'artifacts\phase-1b\visual'
$out = Join-Path $Root 'artifacts\phase-1b\visual-check'
$work = Join-Path $out 'work'
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force $work | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class PageImages
{
    // EMF страницы из Word → PNG фиксированного размера (A4 при заданном DPI).
    public static void EmfToPng(byte[] emf, string path, int width, int height)
    {
        using (var ms = new MemoryStream(emf))
        using (var meta = new Metafile(ms))
        using (var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.DrawImage(meta, 0, 0, width, height);
            bmp.Save(path, ImageFormat.Png);
        }
    }

    // Доля отличающихся пикселей (порог по яркости) и картинка отличий: красное — только legacy, синее — только DocSet.
    public static double Diff(string a, string b, string diffPath, out int differing)
    {
        using (var ba = new Bitmap(a))
        using (var bb = new Bitmap(b))
        {
            int w = Math.Min(ba.Width, bb.Width), h = Math.Min(ba.Height, bb.Height);
            byte[] pa = Pixels(ba), pb = Pixels(bb);
            int strideA = ba.Width * 3, strideB = bb.Width * 3;
            differing = 0;
            using (var d = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                var data = d.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                var pd = new byte[data.Stride * h];
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int ia = y * strideA + x * 3, ib = y * strideB + x * 3, id = y * data.Stride + x * 3;
                    bool inkA = pa[ia] + pa[ia + 1] + pa[ia + 2] < 600;
                    bool inkB = pb[ib] + pb[ib + 1] + pb[ib + 2] < 600;
                    byte r = 255, gg = 255, bl = 255;
                    if (inkA && inkB) { r = gg = bl = 170; }
                    else if (inkA) { r = 230; gg = 0; bl = 0; differing++; }
                    else if (inkB) { r = 0; gg = 0; bl = 230; differing++; }
                    pd[id] = bl; pd[id + 1] = gg; pd[id + 2] = r;
                }
                Marshal.Copy(pd, 0, data.Scan0, pd.Length);
                d.UnlockBits(data);
                d.Save(diffPath, ImageFormat.Png);
            }
            return (double)differing / (w * h);
        }
    }

    private static byte[] Pixels(Bitmap b)
    {
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var row = new byte[b.Width * 3];
        var all = new byte[b.Width * 3 * b.Height];
        for (int y = 0; y < b.Height; y++)
        {
            Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
            Buffer.BlockCopy(row, 0, all, y * row.Length, row.Length);
        }
        b.UnlockBits(data);
        return all;
    }
}
'@

function Step([string]$m) { Add-Content -LiteralPath (Join-Path $out 'steps.log') -Value "$(Get-Date -Format 'HH:mm:ss.fff') $m" -Encoding UTF8 }

$names = 'legacy-43', 'docset-43', 'docset-empty'
foreach ($n in $names) { Copy-Item -LiteralPath (Join-Path $source "$n.docx") -Destination (Join-Path $work "$n.docx") }

$wordBefore = @(Get-Process WINWORD -ErrorAction SilentlyContinue).Count
$word = New-Object -ComObject Word.Application
$results = @{}
try {
    $wordVersion = $word.Version
    $word.Visible = $false
    $word.DisplayAlerts = 0              # wdAlertsNone
    $word.AutomationSecurity = 3         # msoAutomationSecurityForceDisable — макросы не запускаются
    foreach ($n in $names) {
        $path = Join-Path $work "$n.docx"
        $r = [ordered]@{ Name = $n; Opened = $false; Error = '' }
        try {
            # FileName, ConfirmConversions, ReadOnly, AddToRecentFiles, PasswordDocument, PasswordTemplate, Revert,
            # WritePasswordDocument, WritePasswordTemplate, Format, Encoding, Visible, OpenAndRepair, DocumentDirection, NoEncodingDialog
            $doc = $word.Documents.Open($path, $false, $true, $false, '', '', $false, '', '', 0, [Type]::Missing, $false, $false, 0, $true)
            $r.Opened = $true
            $doc.ActiveWindow.View.Type = 3   # wdPrintView
            $doc.Repaginate()
            $r.Pages = $doc.ComputeStatistics(2)       # wdStatisticPages
            $r.Lines = $doc.ComputeStatistics(1)       # wdStatisticLines
            $r.Paragraphs = $doc.Paragraphs.Count
            $r.Tables = $doc.Tables.Count
            $r.Sections = $doc.Sections.Count
            $sec = $doc.Sections.Item(1).PageSetup
            $r.Page = '{0}x{1} pt, поля {2}/{3}/{4}/{5}' -f $sec.PageWidth, $sec.PageHeight, $sec.TopMargin, $sec.RightMargin, $sec.BottomMargin, $sec.LeftMargin
            $footers = @()
            foreach ($i in 1..3) { $f = $doc.Sections.Item(1).Footers.Item($i); if ($f.Exists) { $footers += $f.Range.Text.Trim() } }
            $r.FooterHash = ($footers -join '|').GetHashCode()

            # Раскладка абзацев: страница, вертикальная позиция начала (pt), строк в абзаце.
            $layout = New-Object System.Collections.Generic.List[string]
            $i = 0
            foreach ($p in $doc.Paragraphs) {
                $i++
                $start = $p.Range.Characters.Item(1)
                $layout.Add(("{0}`t{1}`t{2:0.0}`t{3}" -f $i, $start.Information(3), $start.Information(6), $p.Range.ComputeStatistics(1)))
            }
            $r.Layout = $layout
            Set-Content -LiteralPath (Join-Path $out "layout-$n.tsv") -Value (@("абзац`tстраница`ty_pt`tстрок") + $layout) -Encoding UTF8

            Step "$n раскладка снята"
            $pages = $doc.ActiveWindow.Panes.Item(1).Pages
            $w = [int][Math]::Round($sec.PageWidth / 72 * $Dpi); $h = [int][Math]::Round($sec.PageHeight / 72 * $Dpi)
            for ($pg = 1; $pg -le $pages.Count; $pg++) {
                Step "$n страница ${pg}: EMF"
                [PageImages]::EmfToPng([byte[]]$pages.Item($pg).EnhMetaFileBits, (Join-Path $out "$n-p$pg.png"), $w, $h)
            }
            # ExportAsFixedFormat (PDF) в невидимом Word на этом компьютере зависает — для сравнения хватает PNG страниц.
            Step "$n готово"
            $r.Saved = $doc.Saved
            $doc.Close(0)   # wdDoNotSaveChanges
        }
        catch { $r.Error = $_.Exception.Message }
        $results[$n] = $r
    }
}
finally {
    $word.Quit([ref]0)
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($word)
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
}

$L = $results['legacy-43']; $D = $results['docset-43']; $E = $results['docset-empty']
$md = New-Object System.Collections.Generic.List[string]
$md.Add('# Фаза 1B — визуальная проверка в Word (копии, только чтение)')
$md.Add('')
$md.Add("- Дата: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); Word $wordVersion не сохранял документы; макросы отключены")
$md.Add('')
$md.Add('| Показатель | legacy-43 | docset-43 | docset-empty |')
$md.Add('|---|---|---|---|')
foreach ($k in 'Opened', 'Error', 'Pages', 'Lines', 'Paragraphs', 'Tables', 'Sections', 'Page', 'FooterHash', 'Saved') {
    $md.Add("| $k | $($L[$k]) | $($D[$k]) | $($E[$k]) |")
}
$md.Add('')

# Раскладка: совпадение страницы, позиции и числа строк каждого абзаца.
$layoutDiff = 0
$n = [Math]::Max($L.Layout.Count, $D.Layout.Count)
for ($i = 0; $i -lt $n; $i++) {
    if ($i -ge $L.Layout.Count -or $i -ge $D.Layout.Count -or $L.Layout[$i] -ne $D.Layout[$i]) {
        $layoutDiff++
        if ($layoutDiff -le 20) { $md.Add("- раскладка отличается: legacy «$($L.Layout[$i])» / docset «$($D.Layout[$i])»") }
    }
}
$md.Add("- Абзацев с отличающейся раскладкой (страница / y / строк): $layoutDiff из $n")
$md.Add('')
$md.Add('| Страница | Отличающихся пикселей | Доля |')
$md.Add('|---|---|---|')
for ($pg = 1; $pg -le [Math]::Max([int]$L.Pages, [int]$D.Pages); $pg++) {
    $a = Join-Path $out "legacy-43-p$pg.png"; $b = Join-Path $out "docset-43-p$pg.png"
    if ((Test-Path -LiteralPath $a) -and (Test-Path -LiteralPath $b)) {
        $cnt = 0
        $share = [PageImages]::Diff($a, $b, (Join-Path $out "diff-p$pg.png"), [ref]$cnt)
        $md.Add(('| {0} | {1} | {2:P4} |' -f $pg, $cnt, $share))
    }
    else { $md.Add("| $pg | страница есть только в одном документе | — |") }
}
$md.Add('')
$md.Add("- Процессов WINWORD до/после: $wordBefore / $(@(Get-Process WINWORD -ErrorAction SilentlyContinue).Count)")
Set-Content -LiteralPath (Join-Path $out 'report.md') -Value $md -Encoding UTF8
$md
