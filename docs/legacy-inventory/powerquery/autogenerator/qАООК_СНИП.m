let
    Источник = qАООК_idАОСР,
    #"Объединенные запросы" = Table.NestedJoin(Источник, {"id АОСР"}, т_База_актов, {"id"}, "т_База_актов", JoinKind.LeftOuter),
    #"Развернутый элемент т_База_актов" = Table.ExpandTableColumn(#"Объединенные запросы", "т_База_актов", {"Выполнено в соответствии с"}, {"Выполнено в соответствии с"}),
    #"Разделить столбец по разделителю" = Table.ExpandListColumn(Table.TransformColumns(#"Развернутый элемент т_База_актов", {{"Выполнено в соответствии с", Splitter.SplitTextByDelimiter(";", QuoteStyle.None), let itemType = (type nullable text) meta [Serialized.Text = true] in type {itemType}}}), "Выполнено в соответствии с"),
    #"Обрезанный текст" = Table.TransformColumns(#"Разделить столбец по разделителю",{{"Выполнено в соответствии с", Text.Trim, type text}}),
    #"Сгруппированные строки" = Table.Group(#"Обрезанный текст", {"id АООК"}, {{"СНИП", each concatAJ(_, "Выполнено в соответствии с", "; ", true)}})
in
    #"Сгруппированные строки"