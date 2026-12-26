let
    Источник = (pWorkBook as binary) => let
        Источник = Excel.Workbook(pWorkBook){[Item="т_База_актов",Kind="Table"]}[Data],
        #"Другие удаленные столбцы" = Table.SelectColumns(Источник,{"id", "Номер акта", "Тип", "Суффикс акта", "Уровень1", "Уровень2", "Уровень3"}),
        #"Добавлен пользовательский объект" = Table.AddColumn(#"Другие удаленные столбцы", "Связь", each 1),
    
    
    
        #"Пониженные заголовки" = Table.DemoteHeaders(Excel.Workbook(pWorkBook){[Item="qМаска",Kind="Table"]}[Data]),
        #"Транспонированная таблица" = Table.Transpose(#"Пониженные заголовки"),
        #"Замененное значение" = Table.ReplaceValue(#"Транспонированная таблица","Столбец","",Replacer.ReplaceText,{"Column1"}),
        #"Измененный тип" = Table.TransformColumnTypes(#"Замененное значение",{{"Column1", Int64.Type}}),
        #"Отмечено как четное" = Table.TransformColumns(#"Измененный тип",{{"Column1", Number.IsEven, type logical}}),
        #"Строки с примененным фильтром" = Table.SelectRows(#"Отмечено как четное", each [Column2] <> null and [Column2] <> ""),
        #"Добавлен пользовательский объект2" = Table.AddColumn(#"Строки с примененным фильтром", "Связь", each 1),
    
    
    
    
        #"Объединенные запросы" = Table.NestedJoin(#"Добавлен пользовательский объект", {"Связь"}, #"Добавлен пользовательский объект2", {"Связь"}, "qМаска", JoinKind.LeftOuter),
        #"Развернутый элемент qМаска" = Table.ExpandTableColumn(#"Объединенные запросы", "qМаска", {"Column1", "Column2"}, {"qМаска.Column1", "qМаска.Column2"}),
        #"Добавлен пользовательский объект1" = Table.AddColumn(#"Развернутый элемент qМаска", "Номер_акта", each if([qМаска.Column1]= true) then
        Record.Field(_, [qМаска.Column2])
        else [qМаска.Column2]),
        #"Сгруппированные строки" = Table.Group(#"Добавлен пользовательский объект1", {"id", "Тип"}, {{"Все", each _, type table [id=nullable number, Номер акта=any, Тип=nullable text, Суффикс акта=any, Уровень1=any, Уровень2=any, Уровень3=any, Связь=number, qМаска.Column1=nullable logical, qМаска.Column2=text, Номер_акта=any]}}),
        #"Вызвана настраиваемая функция" = Table.AddColumn(#"Сгруппированные строки", "Номер_акта", each concatAJ([Все], "Номер_акта", null, null)),
        #"Удаленные столбцы" = Table.RemoveColumns(#"Вызвана настраиваемая функция",{"Все"}),
        #"Объединенные запросы1" = Table.NestedJoin(#"Удаленные столбцы", {"Тип"}, Excel.Workbook(pWorkBook){[Item="т_ШаблоныАктов",Kind="Table"]}[Data], {"Шифр"}, "Удаленные столбцы", JoinKind.LeftOuter),
        #"Развернутый элемент Удаленные столбцы" = Table.ExpandTableColumn(#"Объединенные запросы1", "Удаленные столбцы", {"Название акта"}, {"Название акта"})
    in
        #"Развернутый элемент Удаленные столбцы"
in
    Источник