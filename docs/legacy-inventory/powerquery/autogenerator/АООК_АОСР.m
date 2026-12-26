let
    Источник = Table.SelectRows(Table.SelectColumns(т_База_актов,{"id", "АООК", "ИД"}), each [АООК] <> null),
    #"Обрезанный текст" = Table.TransformColumns(Источник,{
{"АООК", (y)=> List.Transform( Splitter.SplitTextByDelimiter(",")(Text.From(y)) , (x)=>  Text.Trim(x))}
}),
    #"Развернутый элемент АООК1" = Table.ExpandListColumn(#"Обрезанный текст", "АООК"),
    #"Измененный тип" = Table.TransformColumnTypes(#"Развернутый элемент АООК1",{{"АООК", Int64.Type}}),
    #"Переименованные столбцы" = Table.Buffer(  Table.RenameColumns(#"Измененный тип",{{"АООК", "АОСР"}, {"id", "АООК"}}) )
in
    #"Переименованные столбцы"