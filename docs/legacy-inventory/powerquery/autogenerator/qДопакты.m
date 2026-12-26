let
    Источник = Table.SelectRows(Excel.CurrentWorkbook(), each Text.Contains([Name], "допакт")),
    #"Развернутый элемент Content" = Table.ExpandTableColumn(Источник, "Content", {"id", "Название_работ"}, {"id", "Название_работ"}),
    #"Замененное значение" = Table.ReplaceValue(#"Развернутый элемент Content","допакт_","",Replacer.ReplaceText,{"Name"})
in
    #"Замененное значение"