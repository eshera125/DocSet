let
    Источник = Table.SelectRows(Table.SelectColumns(т_База_актов,{"id", "Тип", "АООК"}), each [Тип] = "АООК" or [Тип] = "АОУСИТО"),
    #"Замененное значение" = Table.ReplaceValue(Источник,null,"",Replacer.ReplaceValue,{"АООК"}),
    #"Добавлен пользовательский объект" = Table.AddColumn(#"Замененное значение", "Пользовательский", each Text.From([АООК]) &","& Text.From([id])),
    #"Удаленные столбцы" = Table.RemoveColumns(#"Добавлен пользовательский объект",{"АООК"}),
    #"Переименованные столбцы" = Table.RenameColumns(#"Удаленные столбцы",{{"Пользовательский", "id АОСР"}, {"id", "id АООК"}}),
    #"Разделить столбец по разделителю" = Table.ExpandListColumn(Table.TransformColumns(#"Переименованные столбцы", {{"id АОСР",  Splitter.SplitTextByDelimiter(",", QuoteStyle.None) }}), "id АОСР"),
    #"Обрезанный текст" = Table.TransformColumns(#"Разделить столбец по разделителю",{{"id АОСР", Text.Trim, Int64.Type}}),
    #"Измененный тип" = Table.Buffer(Table.TransformColumnTypes(#"Обрезанный текст",{{"id АОСР", Int64.Type}})),
    #"Строки с примененным фильтром" = Table.SelectRows(#"Измененный тип", each [id АОСР] <> null)
in
    #"Строки с примененным фильтром"