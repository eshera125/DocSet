let
    Источник = Excel.CurrentWorkbook(){[Name="т_Люди"]}[Content],
    #"Строки с примененным фильтром" = Table.SelectRows(Источник, each [id] <> null)
in
    #"Строки с примененным фильтром"