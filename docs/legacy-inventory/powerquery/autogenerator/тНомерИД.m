let
    Источник = Excel.CurrentWorkbook(){[Name="тНомерИД"]}[Content],
    ИД = Источник{0}[ИД]
in
    ИД