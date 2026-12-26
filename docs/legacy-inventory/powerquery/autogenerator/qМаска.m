let
    Источник = Excel.CurrentWorkbook(){[Name="qМаска"]}[Content],
    #"Пониженные заголовки" = Table.DemoteHeaders(Источник),
    #"Транспонированная таблица" = Table.Transpose(#"Пониженные заголовки"),
    #"Замененное значение" = Table.ReplaceValue(#"Транспонированная таблица","Столбец","",Replacer.ReplaceText,{"Column1"}),
    #"Измененный тип" = Table.TransformColumnTypes(#"Замененное значение",{{"Column1", Int64.Type}}),
    #"Отмечено как четное" = Table.TransformColumns(#"Измененный тип",{{"Column1", Number.IsEven, type logical}}),
    #"Строки с примененным фильтром" = Table.SelectRows(#"Отмечено как четное", each [Column2] <> null and [Column2] <> ""),
    #"Добавлен пользовательский объект" = Table.AddColumn(#"Строки с примененным фильтром", "Связь", each 1)
in
    #"Добавлен пользовательский объект"