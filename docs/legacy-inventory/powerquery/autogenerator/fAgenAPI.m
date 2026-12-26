let
    Источник = (token as any) => let
        src = Json.Document(Web.Contents("https://journal.agenerator.ru/api/report?token=" & token)),
        Источник1 = src[journals],
        #"Преобразовано в таблицу" = Table.FromList(Источник1, Splitter.SplitByNothing(), null, null, ExtraValues.Error),
        #"Развернутый элемент Column1" = Table.ExpandRecordColumn(#"Преобразовано в таблицу", "Column1", {"id", "name", "created_by", "entries"}, {"id", "name", "created_by", "entries"}),
        #"Развернутый элемент entries" = Table.ExpandListColumn(#"Развернутый элемент Column1", "entries"),
        #"Развернутый элемент entries1" = Table.ExpandRecordColumn(#"Развернутый элемент entries", "entries", {"id", "description", "date", "end_date", "excluded_dates", "locations"}, {"entry_id", "description", "date", "end_date", "excluded_dates",  "locations"}),
        
        // Создаем промежуточную таблицу с локациями и осями
        #"Развернутый элемент locations" = Table.ExpandListColumn(#"Развернутый элемент entries1", "locations"),
        #"Развернутый элемент locations1" = Table.ExpandRecordColumn(#"Развернутый элемент locations", "locations", {"path", "axes"}, {"path", "axes"}),
        
        // Форматируем оси и отметки
        #"Добавлен столбец с форматированными осями" = Table.AddColumn(#"Развернутый элемент locations1", "Форматированные оси", each 
            Text.Combine(
                List.Transform(
                    [axes],
                    each [name] & " " & 
                    Text.Combine(
                        List.Transform(
                            [marks],
                            each [prefix] & " " & [value]
                        ),
                        ", "
                    )
                ),
                ", "
            )
        ),
        
        // Форматируем локации с осями
        #"Добавлен столбец с форматированными локациями" = Table.AddColumn(#"Добавлен столбец с форматированными осями", "Форматированная локация", each 
           (if [path] = "Весь объект"  then "" else [path] & " ")  & [Форматированные оси]
        ),
        #"Измененный тип" = Table.TransformColumnTypes(#"Добавлен столбец с форматированными локациями",{{"date", type date}, {"end_date", type date}}),
        
        // Группируем по записи и собираем локации
        #"Сгруппировано" = Table.Group(#"Измененный тип", {"id", "entry_id", "description","date","end_date", "excluded_dates"}, {
            {"Форматированные оси", each Text.Combine([Форматированные оси], ", "), type text},
            {"Автор", (x)=>Text.Combine({x[created_by]{0}[first_name], x[created_by]{0}[last_name]}," ")}
        }),
        #"Условный столбец добавлен" = Table.AddColumn(Сгруппировано, "Статус", each if [end_date] <> null then "Завершена" else null),
        #"Объединенные столбцы" = Table.CombineColumns(Table.TransformColumnTypes(#"Условный столбец добавлен", {{"id", type text}, {"entry_id", type text}}, "ru-RU"),{"id", "entry_id"},Combiner.CombineTextByDelimiter("_", QuoteStyle.None),"id"),
        #"Переименованные столбцы" = Table.RenameColumns(#"Объединенные столбцы",{{"description", "2"}, {"Форматированные оси", "1"}, {"date", "Начало"}, {"end_date", "Окончание"}}),
        #"Удаленные столбцы" = Table.RemoveColumns(#"Переименованные столбцы",{"excluded_dates", "Автор"})
    in
        #"Удаленные столбцы"
in
    Источник