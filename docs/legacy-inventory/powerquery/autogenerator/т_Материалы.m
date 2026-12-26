let
    Источник = Excel.CurrentWorkbook(){[Name="т_Материалы"]}[Content],
    #"Измененный тип" = Table.TransformColumnTypes(Источник,{{"id материала", type text}, {"Дата документа", type text}, {"Номер документа", type text}, {"Тип документа", type text}, {"Название материала", type text}}),
    #"Замененное значение" = Table.ReplaceValue(#"Измененный тип"," 0:00:00","",Replacer.ReplaceText,{"Дата документа"}),
    #"Замененное значение1" = Table.Buffer(Table.ReplaceValue(#"Замененное значение",null,1,Replacer.ReplaceValue,{"Число листов"})),
    #"Добавлен индекс" = if НАСТР{[Name="НАСТР_АВК_в_АОСР"]}[1]="да" then Table.AddIndexColumn(#"Замененное значение1", "ИндексДляАВК", 1, 1) & т_МатериалыАВК else  Table.AddIndexColumn(#"Замененное значение1", "ИндексДляАВК", 1, 1),
    #"Сортированные строки" = Table.Sort(#"Добавлен индекс",{{"id материала", Order.Ascending}, {"ИндексДляАВК", Order.Ascending}}),
    #"Добавлен индекс1" = Table.AddIndexColumn(#"Сортированные строки", "ИндексДляРеестра", 1, 1)
in
    #"Добавлен индекс1"