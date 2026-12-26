let
    src = Table.SelectRows(Source, each Text.Contains([Item], "График") and [Kind]="Table"),
    #"Вызвана настраиваемая функция" = Table.AddColumn(src, "фГрафик", each if Text.Contains([Адрес графиков], "http") or Text.Contains([Адрес графиков], ":\") then фГрафик([Data]) else [Data] ),
    #"Другие удаленные столбцы" = Table.SelectColumns(#"Вызвана настраиваемая функция",{"Item","фГрафик"}),
    #"Развернутый элемент фГрафик" = Table.ExpandTableColumn(#"Другие удаленные столбцы", "фГрафик", {"Статус", "1", "2",  "Объем", "Ед. изм.", "Начало", "Окончание", "id"}),
    #"Вставлено: объединенный столбец" = Table.AddColumn(#"Развернутый элемент фГрафик", "id_уникальный", each Text.Combine({[Item], Text.From([id], "ru-RU")}, "_"), type text),
    #"Измененный тип" = Table.TransformColumnTypes(#"Вставлено: объединенный столбец",{{"Начало", type date}, {"Окончание", type date}}),
    #"Объединенные запросы" = Table.NestedJoin(#"Измененный тип", {"id_уникальный"}, т_База_актов, {"id графика"}, "т_База_актов", JoinKind.LeftOuter),
    #"Развернутый элемент т_База_актов" = Table.ExpandTableColumn(#"Объединенные запросы", "т_База_актов", {"Тип"}, {"Тип"}),
    #"Строки с примененным фильтром" = Table.SelectRows(#"Развернутый элемент т_База_актов", each [Тип] = null)
in
    #"Строки с примененным фильтром";

[ FunctionQueryBinding = "{""exemplarFormulaName"":""Agen_API""}" ]