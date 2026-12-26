let
    #"Измененный тип" = Table.TransformColumnTypes(Table.Group(т_Материалы, {"id материала"}, {
{"Номер АВК", each List.Min([Номер АВК]), Int64.Type},
{"Дата АВК", each List.Max([Дата поступления]), type date},
{"Название материала", each _[Название материала]{0}, type text}
}),
{{"id материала", type text},{"Дата АВК", type date},
{"Название материала", type text}})
in
    #"Измененный тип"