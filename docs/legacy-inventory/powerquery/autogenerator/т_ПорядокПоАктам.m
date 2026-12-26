let
    Источник = Excel.CurrentWorkbook(){[Name="т_ПорядокПоАктам"]}[Content],
    #"Удаленные дубликаты" = Table.Distinct(Источник),
    #"Добавлен индекс" = Table.AddIndexColumn(#"Удаленные дубликаты", "Порядок", 1, 1)
in
    #"Добавлен индекс"