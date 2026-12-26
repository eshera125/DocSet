let
    #"Группировка" = Table.Group(т_Материалы, {"Номер АВК"}, {
{"Дата АВК", each List.Max([Дата поступления]), type date},
{"РД", each Text.Combine( List.Distinct(_[Шифр РД]) , "; ")},
{"Название материала", each _[Название материала]{0}, type text}

}),
    #"Измененный тип1" = Table.TransformColumnTypes(#"Группировка",{{"Дата АВК", type date}, {"РД", type text}})
in
    #"Измененный тип1"