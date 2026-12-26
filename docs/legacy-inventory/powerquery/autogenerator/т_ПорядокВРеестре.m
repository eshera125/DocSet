let
    Источник = Excel.CurrentWorkbook(){[Name="т_ПорядокВРеестре"]}[Content],
    #"Удаленные дубликаты" = Table.Distinct(Источник),
    #"Добавлен индекс" = Table.AddIndexColumn(#"Удаленные дубликаты", "Порядок", 1, 1)
in
    #"Добавлен индекс"