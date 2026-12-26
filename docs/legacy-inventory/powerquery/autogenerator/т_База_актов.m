let
    Источник = Excel.CurrentWorkbook(){[Name="т_База_актов"]}[Content],
    #"Замененное значение" = Table.ReplaceValue(Источник,"_старый","",Replacer.ReplaceText,{"Тип"})
in
    #"Замененное значение"