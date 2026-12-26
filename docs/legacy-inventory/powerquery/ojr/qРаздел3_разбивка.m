let
    #"Вызвана настраиваемая функция" = Table.AddColumn(qДляОбработки, "fРаздел3", each fРаздел3([Content])),
    табл = Table.RemoveColumns(#"Вызвана настраиваемая функция",{"Content"}),
    #"Развернутый элемент fРаздел3" = Table.ExpandTableColumn(табл, "fРаздел3", Table.ColumnNames(табл{0}[fРаздел3])),
    #"Измененный тип" = Table.TransformColumnTypes(#"Развернутый элемент fРаздел3",{{"Даты работ", type date}})
in
    #"Измененный тип"