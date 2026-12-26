let
    Источник = Excel.CurrentWorkbook(){[Name="откуда_брать"]}[Content],
    Column1 = Источник{0}[Column1]
in
    Column1