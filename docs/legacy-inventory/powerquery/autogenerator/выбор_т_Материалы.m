let
    Источник = Table.Distinct( Table.ReplaceValue(т_Материалы,null,"<Без категории>",Replacer.ReplaceValue,{"Категория"}), 
{"id материала", "Категория", "Название материала"}),
    #"Измененный тип" = Table.TransformColumnTypes(Источник,{{"Дата поступления", type date}}),
    #"Сортированные строки" = Table.Buffer(Table.Sort(#"Измененный тип",{{"Категория", Order.Ascending}, {"Название материала", Order.Ascending}, {"id материала", Order.Ascending}}))
in
    #"Сортированные строки"