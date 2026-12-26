let
    Источник = Excel.CurrentWorkbook(){[Name="т_Протоколы"]}[Content],
    #"Измененный тип" = Table.TransformColumnTypes(Источник,{{"Дата", type date}}),
    #"Вставлено: объединенный столбец" = Table.AddColumn(#"Измененный тип", "Сведено", each Text.Combine({[Тип документа], Text.From([#"№ документа"], "ru-RU")}, " №"), type text),
    #"Вставлено: объединенный столбец1" = Table.AddColumn(#"Вставлено: объединенный столбец", "Сведено.2", each Text.Combine({[Сведено], Text.From([Дата], "ru-RU")}, " от "), type text),
    #"Вставлено: объединенный столбец3" = Table.AddColumn(#"Вставлено: объединенный столбец1", "Сведено.3", each Text.Combine({[Сведено.2], [#"Название документа (локация)"]}, " - "), type text),
    #"Измененный тип1" = Table.TransformColumnTypes(#"Вставлено: объединенный столбец3",{{"id", type text}})
in
    #"Измененный тип1"