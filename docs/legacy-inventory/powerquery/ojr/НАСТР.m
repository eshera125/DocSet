let
    Источник = Excel.CurrentWorkbook(),
    #"Строки с примененным фильтром" = Table.SelectRows(Источник, each Text.Contains([Name], "НАСТР")),
    #"Развернутый элемент Content" = Table.ExpandTableColumn(#"Строки с примененным фильтром", "Content", {"Column1"}, {"1"})
in
    #"Развернутый элемент Content"