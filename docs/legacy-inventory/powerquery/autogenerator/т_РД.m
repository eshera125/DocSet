let
    Источник = Excel.CurrentWorkbook(){[Name="т_РД"]}[Content],
    #"Измененный тип" = Table.TransformColumnTypes(Источник,{{"id", type text}})
in
    #"Измененный тип"