let
    Источник = (пТаблицаГрафика) => let
    График_Table = пТаблицаГрафика,
    
    // Заменяем null на 2 в столбце "Уровень"
    зам = Table.ReplaceValue(График_Table, null, 2, Replacer.ReplaceValue, {"Уровень"}),
    
    // Выполняем Pivot
    pivot = Table.Pivot(
        Table.TransformColumnTypes(зам, {{"Уровень", type text}}, "ru-RU"), 
        List.Distinct(Table.TransformColumnTypes(зам, {{"Уровень", type text}}, "ru-RU")[Уровень]), 
        "Уровень", 
        "Наименование работ"
    ),
    
    // Заполняем пропущенные значения в столбце "1"
    fill = Table.FillDown(pivot, {"1"}),
        фильтр = Table.SelectRows(fill, each [2] <> null),
    
    // Определяем заголовки, которые не нужно изменять
    заголовки = List.Select(Table.ColumnNames(фильтр), (x) => not(Text.Contains(x, "#"))),
    
    // Заменяем null на 0 во всех столбцах, кроме заголовков
    replaceNullsExceptHeaders = Table.TransformColumns(
        фильтр,
        List.Transform(
            List.RemoveItems(Table.ColumnNames(фильтр), заголовки),
            each {_, (value) => if value = null then 0 else value}
        )
    ),
    
    // Выполняем Unpivot
    отм_сверт = Table.UnpivotOtherColumns(replaceNullsExceptHeaders, заголовки, "Дата", "Объём факт"),
    
    // Преобразуем дату
    дата = Table.TransformColumns(отм_сверт, {{"Дата", each Date.From(DateTimeZone.From(Text.Replace(_, "#", ""))), type date}}),
    
    // Группируем данные
    групп = Table.Group(дата, {"id", "1", "2", "Ед. изм.", "Статус"}, {
        {"Начало", each List.Min(_[Дата])},
        {"Окончание", each if List.Contains(_[Статус], "Завершена") then List.Max(_[Дата]) else ""},
        {"Объем", each if List.Contains(_[Статус], "Завершена") then List.Max(_[Выполнено всего]) else List.Max(_[План])}
    })
in
    групп
in
    Источник